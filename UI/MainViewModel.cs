using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using Presence.Core;

namespace Presence.UI;

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly ConfigStore _configStore;
    private readonly AppConfig _config;
    private readonly Action<AppConfig> _onConfigSaved;
    private readonly Action _onTogglePause;
    private readonly Func<AppRule?, AppRule?>? _openEditDialog;
    private readonly Func<string, string, string, bool>? _confirmAction;
    private readonly Action<string>? _openUrl;
    private readonly Action<string>? _openFolder;
    private readonly bool _useDebounce;

    private readonly List<AppRuleViewModel> _allRules = new();
    private CancellationTokenSource? _saveDebounceCts;
    private bool _hasPendingSave;

    private PresenceSnapshot _latestSnapshot;
    private string _loadedPreviewIconUrl = string.Empty;

    private string _selectedTab = "Apps";
    private string _searchQuery = string.Empty;
    private string _categoryFilter = "All";

    private string _statusText = "Starting";
    private bool _isConnected;
    private bool _isPaused;
    private string _previewBadgeText = "IDLE";
    private string _previewHeader = "No active app";
    private string _previewDetails = "Switch to VS Code, Claude, Codex, Blender, or Figma to detect activity.";
    private string _previewState = string.Empty;
    private string _previewElapsed = string.Empty;
    private ImageSource? _previewIcon;
    private string _previewFallback = "-";
    private string _defaultClientId;
    private double _pollIntervalSeconds;
    private double _windowOpacityPercent;

    public MainViewModel(
        ConfigStore configStore,
        AppConfig config,
        PresenceSnapshot initialSnapshot,
        Action<AppConfig> onConfigSaved,
        Action onTogglePause,
        Func<AppRule?, AppRule?>? openEditDialog = null,
        Func<string, string, string, bool>? confirmAction = null,
        Action<string>? openUrl = null,
        Action<string>? openFolder = null,
        bool useDebounce = true)
    {
        _configStore = configStore;
        _config = config;
        _latestSnapshot = initialSnapshot;
        _onConfigSaved = onConfigSaved;
        _onTogglePause = onTogglePause;
        _openEditDialog = openEditDialog;
        _confirmAction = confirmAction;
        _openUrl = openUrl;
        _openFolder = openFolder;
        _useDebounce = useDebounce;

        _defaultClientId = _config.DefaultClientId;
        _pollIntervalSeconds = Math.Clamp(_config.PollIntervalMs / 1000.0, 1.0, 10.0);
        var normalizedOpacity = _config.WindowOpacity <= 0 ? 1.0 : Math.Clamp(_config.WindowOpacity, 0.75, 1.0);
        _config.WindowOpacity = normalizedOpacity;
        _windowOpacityPercent = Math.Round(normalizedOpacity * 100.0);

        FilteredApps = new ObservableCollection<AppRuleViewModel>();

        TogglePauseCommand = new RelayCommand(_onTogglePause);
        ToggleThemeCommand = new RelayCommand(() => IsDarkTheme = !IsDarkTheme);
        OpenSettingsCommand = new RelayCommand(() => SelectedTab = "Settings");
        AddAppCommand = new RelayCommand(AddApp);
        EditAppCommand = new RelayCommand<AppRuleViewModel>(EditApp);
        RemoveAppCommand = new RelayCommand<AppRuleViewModel>(RemoveApp);
        EnableBrowserCommand = new RelayCommand(() => BrowserEnabled = true);
        SaveClientIdCommand = new RelayCommand(SaveClientId);
        OpenDevPortalCommand = new RelayCommand(OpenDevPortal);
        OpenConfigFolderCommand = new RelayCommand(OpenConfigFolder);
        OpenExtensionFolderCommand = new RelayCommand(OpenExtensionFolder);
        ResetDefaultsCommand = new RelayCommand(ResetDefaults);

        RebuildRuleViewModels();
        UpdateSnapshot(initialSnapshot);
    }

    public ObservableCollection<AppRuleViewModel> FilteredApps { get; }

    public ICommand TogglePauseCommand { get; }
    public ICommand ToggleThemeCommand { get; }
    public ICommand OpenSettingsCommand { get; }
    public ICommand AddAppCommand { get; }
    public ICommand EditAppCommand { get; }
    public ICommand RemoveAppCommand { get; }
    public ICommand EnableBrowserCommand { get; }
    public ICommand SaveClientIdCommand { get; }
    public ICommand OpenDevPortalCommand { get; }
    public ICommand OpenConfigFolderCommand { get; }
    public ICommand OpenExtensionFolderCommand { get; }
    public ICommand ResetDefaultsCommand { get; }

    public string SelectedTab
    {
        get => _selectedTab;
        set => SetProperty(ref _selectedTab, value);
    }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value))
            {
                RefreshFilteredApps();
            }
        }
    }

    public string CategoryFilter
    {
        get => _categoryFilter;
        set
        {
            if (SetProperty(ref _categoryFilter, value))
            {
                RefreshFilteredApps();
            }
        }
    }

    public int TotalAppsCount => _allRules.Count;
    public bool HasFilteredApps => FilteredApps.Count > 0;
    public string AppsTabLabel => $"Apps ({TotalAppsCount})";

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public bool IsConnected
    {
        get => _isConnected;
        private set => SetProperty(ref _isConnected, value);
    }

    public bool IsPaused
    {
        get => _isPaused;
        private set
        {
            if (SetProperty(ref _isPaused, value))
            {
                OnPropertyChanged(nameof(PauseButtonLabel));
            }
        }
    }

    public string PauseButtonLabel => IsPaused ? "Resume" : "Pause";

    public string PreviewBadgeText
    {
        get => _previewBadgeText;
        private set => SetProperty(ref _previewBadgeText, value);
    }

    public string PreviewHeader
    {
        get => _previewHeader;
        private set => SetProperty(ref _previewHeader, value);
    }

    public string PreviewDetails
    {
        get => _previewDetails;
        private set => SetProperty(ref _previewDetails, value);
    }

    public string PreviewState
    {
        get => _previewState;
        private set => SetProperty(ref _previewState, value);
    }

    public string PreviewElapsed
    {
        get => _previewElapsed;
        private set => SetProperty(ref _previewElapsed, value);
    }

    public ImageSource? PreviewIcon
    {
        get => _previewIcon;
        private set
        {
            if (SetProperty(ref _previewIcon, value))
            {
                OnPropertyChanged(nameof(HasPreviewIcon));
            }
        }
    }

    public bool HasPreviewIcon => PreviewIcon is not null;

    public string PreviewFallback
    {
        get => _previewFallback;
        private set => SetProperty(ref _previewFallback, value);
    }

    public bool ShowClientIdBanner => string.IsNullOrWhiteSpace(_config.DefaultClientId);

    public bool BrowserEnabled
    {
        get => _config.Browser.Enabled;
        set
        {
            if (_config.Browser.Enabled == value)
            {
                return;
            }

            _config.Browser.Enabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BrowserTabLabel));
            OnPropertyChanged(nameof(ShowBrowserOffBar));
            SaveImmediate();
        }
    }

    public string BrowserTabLabel => BrowserEnabled ? "Browser · On" : "Browser · Off";
    public bool ShowBrowserOffBar => !BrowserEnabled;

    public bool ShowVideoTitles
    {
        get => _config.Browser.ShowVideoTitles;
        set
        {
            if (_config.Browser.ShowVideoTitles == value)
            {
                return;
            }

            _config.Browser.ShowVideoTitles = value;
            OnPropertyChanged();
            SaveImmediate();
        }
    }

    public bool ShowPageTitles
    {
        get => _config.Browser.ShowPageTitles;
        set
        {
            if (_config.Browser.ShowPageTitles == value)
            {
                return;
            }

            _config.Browser.ShowPageTitles = value;
            OnPropertyChanged();
            SaveImmediate();
        }
    }

    public bool ShowSearchQueries
    {
        get => _config.Browser.ShowSearchQueries;
        set
        {
            if (_config.Browser.ShowSearchQueries == value)
            {
                return;
            }

            _config.Browser.ShowSearchQueries = value;
            OnPropertyChanged();
            SaveImmediate();
        }
    }

    public bool IsBrowserExtensionConnected => _latestSnapshot.IsBrowserExtensionConnected;

    public string BrowserExtensionStatusText => IsBrowserExtensionConnected
        ? "Companion extension connected (instant video, Google search & Netflix episode sync)"
        : "Optional companion extension not connected (using window title & Windows media fallback)";

    public string BrowserClientId
    {
        get => _config.Browser.ClientId;
        set
        {
            var trimmed = value?.Trim() ?? string.Empty;
            if (string.Equals(_config.Browser.ClientId, trimmed, StringComparison.Ordinal))
            {
                return;
            }

            _config.Browser.ClientId = trimmed;
            OnPropertyChanged();
            ScheduleSave();
        }
    }

    public string DefaultClientId
    {
        get => _defaultClientId;
        set => SetProperty(ref _defaultClientId, value ?? string.Empty);
    }

    public bool KeepLastWhenIdleOrDiscord
    {
        get => _config.KeepLastWhenIdleOrDiscord;
        set
        {
            if (_config.KeepLastWhenIdleOrDiscord == value)
            {
                return;
            }

            _config.KeepLastWhenIdleOrDiscord = value;
            OnPropertyChanged();
            SaveImmediate();
        }
    }

    public bool MinimizeToTray
    {
        get => _config.MinimizeToTray;
        set
        {
            if (_config.MinimizeToTray == value)
            {
                return;
            }

            _config.MinimizeToTray = value;
            OnPropertyChanged();
            SaveImmediate();
        }
    }

    public bool StartWithWindows
    {
        get => _config.StartWithWindows;
        set
        {
            if (_config.StartWithWindows == value)
            {
                return;
            }

            _config.StartWithWindows = value;
            StartupManager.SetEnabled(value);
            OnPropertyChanged();
            SaveImmediate();
        }
    }

    public double PollIntervalSeconds
    {
        get => _pollIntervalSeconds;
        set
        {
            var clamped = Math.Clamp(Math.Round(value * 2.0) / 2.0, 1.0, 10.0);
            if (!SetProperty(ref _pollIntervalSeconds, clamped))
            {
                return;
            }

            _config.PollIntervalMs = (int)Math.Round(clamped * 1000.0);
            OnPropertyChanged(nameof(PollIntervalLabel));
            ScheduleSave();
        }
    }

    public string PollIntervalLabel => $"{PollIntervalSeconds:0.0} s";

    public double WindowOpacityPercent
    {
        get => _windowOpacityPercent;
        set
        {
            var clamped = Math.Clamp(Math.Round(value), 75.0, 100.0);
            if (!SetProperty(ref _windowOpacityPercent, clamped))
            {
                return;
            }

            _config.WindowOpacity = Math.Clamp(clamped / 100.0, 0.75, 1.0);
            OnPropertyChanged(nameof(WindowOpacityValue));
            OnPropertyChanged(nameof(WindowOpacityLabel));
            ScheduleSave();
        }
    }

    public double WindowOpacityValue => Math.Clamp(_config.WindowOpacity, 0.75, 1.0);
    public string WindowOpacityLabel => $"{(int)Math.Round(WindowOpacityPercent)}%";

    public bool IsDarkTheme
    {
        get => _config.DarkTheme;
        set
        {
            if (_config.DarkTheme == value)
            {
                return;
            }

            _config.DarkTheme = value;
            ThemeManager.ApplyTheme(value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(ThemeToggleToolTip));
            SaveImmediate();
        }
    }

    public string ThemeToggleToolTip => IsDarkTheme ? "Switch to light mode" : "Switch to dark mode";

    public void SetPaused(bool isPaused)
    {
        IsPaused = isPaused;
    }

    public void UpdateSnapshot(PresenceSnapshot snapshot)
    {
        _latestSnapshot = snapshot;
        IsPaused = snapshot.IsPaused;
        StatusText = snapshot.StatusText;
        IsConnected = snapshot.ConnectionState == DiscordConnectionState.Connected;
        OnPropertyChanged(nameof(ShowClientIdBanner));
        OnPropertyChanged(nameof(IsBrowserExtensionConnected));
        OnPropertyChanged(nameof(BrowserExtensionStatusText));

        var activeRuleId = !snapshot.IsPaused && !snapshot.IsIncognitoHidden
            ? snapshot.Activity?.RuleId
            : null;

        foreach (var ruleVm in _allRules)
        {
            ruleVm.IsActiveRule = activeRuleId is not null &&
                                  string.Equals(ruleVm.Id, activeRuleId, StringComparison.OrdinalIgnoreCase);
        }

        if (snapshot.IsIncognitoHidden)
        {
            PreviewBadgeText = "PRIVATE";
            PreviewHeader = "Private browsing window";
            PreviewDetails = "Browser activity is hidden while an Incognito or Private window is focused.";
            PreviewState = string.Empty;
            PreviewElapsed = string.Empty;
            SetPreviewIcon(string.Empty, "P");
            return;
        }

        if (snapshot.Activity is null)
        {
            PreviewBadgeText = snapshot.IsPaused ? "PAUSED" : "IDLE";
            PreviewHeader = snapshot.IsPaused ? "Presence paused" : "No active app";
            PreviewDetails = snapshot.IsPaused
                ? "Discord status updates are paused."
                : "Switch to VS Code, Claude, Codex, Blender, or Figma to detect activity.";
            PreviewState = string.Empty;
            PreviewElapsed = string.Empty;
            SetPreviewIcon(string.Empty, "-");
            return;
        }

        var act = snapshot.Activity;
        var verb = UiHelpers.ActivityVerb(act.Kind);

        var statusTarget = act.StatusDisplayType switch
        {
            1 => string.IsNullOrWhiteSpace(act.State) ? act.AppName : act.State,
            2 => string.IsNullOrWhiteSpace(act.Details) ? act.AppName : act.Details,
            _ => act.AppName
        };

        PreviewBadgeText = act.IsMediaPaused ? "PAUSED" : "LIVE";
        PreviewHeader = $"{verb} {statusTarget}";
        PreviewDetails = act.Details;
        PreviewState = act.State;
        RefreshElapsed();

        var fallback = string.IsNullOrWhiteSpace(act.AppName) ? "?" : act.AppName[..1].ToUpperInvariant();
        SetPreviewIcon(act.LargeImage, fallback);
    }

    public void RefreshElapsed()
    {
        if (_latestSnapshot.Activity is null || _latestSnapshot.IsPaused || _latestSnapshot.IsIncognitoHidden)
        {
            PreviewElapsed = string.Empty;
            return;
        }

        var act = _latestSnapshot.Activity;
        if (act.IsMediaPaused)
        {
            var pos = act.MediaPosition ?? TimeSpan.Zero;
            var dur = act.MediaDuration ?? TimeSpan.Zero;
            var progress = TitleParser.FormatProgress(pos, dur);
            PreviewElapsed = string.IsNullOrEmpty(progress) ? "Paused" : progress;
            return;
        }

        if (act.StartUnixOverride.HasValue && act.EndUnixSeconds.HasValue && act.EndUnixSeconds.Value > act.StartUnixOverride.Value)
        {
            var start = DateTimeOffset.FromUnixTimeSeconds(act.StartUnixOverride.Value);
            var end = DateTimeOffset.FromUnixTimeSeconds(act.EndUnixSeconds.Value);
            var dur = end - start;
            var pos = DateTimeOffset.UtcNow - start;
            if (pos < TimeSpan.Zero) pos = TimeSpan.Zero;
            if (pos > dur) pos = dur;

            PreviewElapsed = $"{TitleParser.FormatTime(pos)} / {TitleParser.FormatTime(dur)}";
            return;
        }

        var elapsed = DateTimeOffset.UtcNow - _latestSnapshot.SessionStartUtc;
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        PreviewElapsed = elapsed.TotalHours >= 1
            ? $"{(int)elapsed.TotalHours:D2}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}"
            : $"{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
    }

    public void FlushPendingSave()
    {
        if (!_hasPendingSave)
        {
            return;
        }

        _saveDebounceCts?.Cancel();
        _hasPendingSave = false;
        _onConfigSaved(_config);
    }

    private void RebuildRuleViewModels()
    {
        _allRules.Clear();
        foreach (var rule in _config.Apps)
        {
            _allRules.Add(new AppRuleViewModel(rule, OnRuleToggled));
        }

        RefreshFilteredApps();
    }

    private void OnRuleToggled()
    {
        SaveImmediate();
    }

    private void RefreshFilteredApps()
    {
        var query = _searchQuery.Trim();
        var activeRuleId = !_latestSnapshot.IsPaused && !_latestSnapshot.IsIncognitoHidden
            ? _latestSnapshot.Activity?.RuleId
            : null;

        FilteredApps.Clear();
        foreach (var vm in _allRules)
        {
            if (!MatchesCategory(vm.Category, _categoryFilter))
            {
                continue;
            }

            if (!string.IsNullOrEmpty(query) &&
                !vm.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !vm.Rule.ProcessNames.Any(p => p.Contains(query, StringComparison.OrdinalIgnoreCase)) &&
                !vm.Rule.CommandKeywords.Any(k => k.Contains(query, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            vm.IsActiveRule = activeRuleId is not null &&
                              string.Equals(vm.Id, activeRuleId, StringComparison.OrdinalIgnoreCase);
            FilteredApps.Add(vm);
        }

        OnPropertyChanged(nameof(TotalAppsCount));
        OnPropertyChanged(nameof(HasFilteredApps));
        OnPropertyChanged(nameof(AppsTabLabel));
    }

    private static bool MatchesCategory(AppCategory category, string filter) =>
        filter switch
        {
            "Desktop" => category == AppCategory.Desktop,
            "CLI" => category == AppCategory.Cli,
            "Custom" => category == AppCategory.Custom,
            _ => true
        };

    private void AddApp()
    {
        var created = _openEditDialog?.Invoke(null);
        if (created is null)
        {
            return;
        }

        _config.Apps.Insert(0, created);
        SaveImmediate();
        RebuildRuleViewModels();
    }

    private void EditApp(AppRuleViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        var updated = _openEditDialog?.Invoke(item.Rule);
        if (updated is null)
        {
            return;
        }

        var idx = _config.Apps.IndexOf(item.Rule);
        if (idx >= 0)
        {
            _config.Apps[idx] = updated;
            SaveImmediate();
            RebuildRuleViewModels();
        }
    }

    private void RemoveApp(AppRuleViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        var confirmed = _confirmAction?.Invoke(
            "Remove app",
            $"Remove '{item.Name}' from your app list?",
            "Remove") ?? true;

        if (!confirmed)
        {
            return;
        }

        _config.Apps.Remove(item.Rule);
        SaveImmediate();
        RebuildRuleViewModels();
    }

    private void SaveClientId()
    {
        var trimmed = _defaultClientId.Trim();
        _defaultClientId = trimmed;
        _config.DefaultClientId = trimmed;
        OnPropertyChanged(nameof(DefaultClientId));
        OnPropertyChanged(nameof(ShowClientIdBanner));
        SaveImmediate();
    }

    private void OpenDevPortal()
    {
        const string url = "https://discord.com/developers/applications";
        if (_openUrl is not null)
        {
            _openUrl(url);
            return;
        }

        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private void OpenConfigFolder()
    {
        var dir = _configStore.ConfigDirectory;
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if (_openFolder is not null)
        {
            _openFolder(dir);
            return;
        }

        Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
    }

    private void OpenExtensionFolder()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Extension"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Extension")),
            Path.Combine(Environment.CurrentDirectory, "Extension")
        };

        var dir = candidates.FirstOrDefault(Directory.Exists) ?? AppContext.BaseDirectory;
        if (_openFolder is not null)
        {
            _openFolder(dir);
            return;
        }

        Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
    }

    private void ResetDefaults()
    {
        var confirmed = _confirmAction?.Invoke(
            "Reset default apps",
            "Reset the app list back to built-in defaults? Your Client ID and general settings will be kept.",
            "Reset") ?? true;

        if (!confirmed)
        {
            return;
        }

        _config.Apps = ConfigStore.CreateDefaultRules();
        SaveImmediate();
        RebuildRuleViewModels();
    }

    private void SaveImmediate()
    {
        _saveDebounceCts?.Cancel();
        _hasPendingSave = false;
        _onConfigSaved(_config);
    }

    private void ScheduleSave()
    {
        if (!_useDebounce)
        {
            SaveImmediate();
            return;
        }

        _saveDebounceCts?.Cancel();
        _hasPendingSave = true;
        var cts = new CancellationTokenSource();
        _saveDebounceCts = cts;
        _ = DebounceSaveAsync(cts.Token);
    }

    private async Task DebounceSaveAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(180, ct);
            if (!ct.IsCancellationRequested)
            {
                _hasPendingSave = false;
                _onConfigSaved(_config);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void SetPreviewIcon(string url, string fallbackChar)
    {
        if (string.Equals(_loadedPreviewIconUrl, url, StringComparison.Ordinal))
        {
            if (PreviewIcon is null)
            {
                PreviewFallback = fallbackChar;
            }
            return;
        }

        _loadedPreviewIconUrl = url;
        PreviewIcon = null;
        PreviewFallback = fallbackChar;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }

        _ = LoadPreviewIconAsync(uri, url);
    }

    private async Task LoadPreviewIconAsync(Uri uri, string requestedUrl)
    {
        var bmp = await UiHelpers.TryLoadImageAsync(uri);
        if (bmp is not null && string.Equals(_loadedPreviewIconUrl, requestedUrl, StringComparison.Ordinal))
        {
            PreviewIcon = bmp;
            PreviewFallback = string.Empty;
        }
    }

    public void Dispose()
    {
        _saveDebounceCts?.Cancel();
        _saveDebounceCts?.Dispose();
        _saveDebounceCts = null;
        PreviewIcon = null;
    }
}
