using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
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
    private readonly UpdateService? _updateService;
    private readonly SteamLibraryService? _steamLibrary;
    private readonly bool _useDebounce;

    private readonly List<AppRuleViewModel> _allRules = new();
    private readonly List<SteamGameViewModel> _allSteamGames = new();
    private readonly Dictionary<uint, SteamGameViewModel> _steamGamesById = new();
    private HashSet<uint> _hiddenSteamAppIds = new();
    private CancellationTokenSource? _saveDebounceCts;
    private CancellationTokenSource? _steamSearchDebounceCts;
    private bool _hasPendingSave;

    private PresenceSnapshot _latestSnapshot;
    private string _loadedPreviewIconUrl = string.Empty;

    private string _selectedTab = "Apps";
    private string _searchQuery = string.Empty;
    private string _categoryFilter = "All";

    private string _steamSearchQuery = string.Empty;
    private string _steamSourceFilter = "All";
    private SteamLibrarySnapshot _steamSnapshot = SteamLibrarySnapshot.Empty;
    private IReadOnlyList<SteamGameViewModel> _filteredSteamGames = Array.Empty<SteamGameViewModel>();
    private bool _isSteamScanning;
    private uint? _activeSteamAppId;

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

    private UpdateState _updateState;
    private bool _updateBannerDismissed;
    private bool _showJustUpdatedBanner;
    private bool _isRepairing;
    private string _repairStatusText = string.Empty;
    private string _repairDetailText = string.Empty;
    private double _repairProgressPercent;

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
        bool useDebounce = true,
        UpdateService? updateService = null,
        bool showJustUpdatedBanner = false,
        SteamLibraryService? steamLibrary = null)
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
        _updateService = updateService;
        _showJustUpdatedBanner = showJustUpdatedBanner;
        _steamLibrary = steamLibrary;
        _hiddenSteamAppIds = new HashSet<uint>(_config.Steam.HiddenAppIds);

        _updateState = _updateService?.CurrentState ?? new UpdateState(
            UpdateStatus.Idle,
            InstallManager.CurrentVersion,
            null,
            $"Presence {InstallManager.CurrentVersionTag}",
            string.Empty,
            0,
            false,
            _config.LastUpdateCheckUtc,
            false);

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
        CheckForUpdatesCommand = new RelayCommand(CheckForUpdates);
        InstallUpdateCommand = new RelayCommand(InstallUpdate);
        CancelUpdateCommand = new RelayCommand(CancelUpdate);
        DismissUpdateBannerCommand = new RelayCommand(DismissUpdateBanner);
        DismissJustUpdatedBannerCommand = new RelayCommand(() => ShowJustUpdatedBanner = false);
        OpenReleaseNotesCommand = new RelayCommand(OpenReleaseNotes);
        RepairInstallationCommand = new RelayCommand(RepairInstallation);
        RefreshSteamLibraryCommand = new RelayCommand(RefreshSteamLibrary);
        OpenSteamFolderCommand = new RelayCommand(OpenSteamFolder);

        if (_updateService is not null)
        {
            _updateService.StateChanged += OnUpdateServiceStateChanged;
        }

        if (_steamLibrary is not null)
        {
            _steamLibrary.LibraryUpdated += OnSteamLibraryUpdated;
            var currentSteam = _steamLibrary.CurrentSnapshot;
            if (currentSteam.ScannedUtc > DateTimeOffset.MinValue)
            {
                ApplySteamSnapshot(currentSteam);
            }
            else
            {
                RefreshSteamLibrary();
            }
        }

        RebuildRuleViewModels();
        UpdateSnapshot(initialSnapshot);
    }

    public ObservableCollection<AppRuleViewModel> FilteredApps { get; }
    public IReadOnlyList<SteamGameViewModel> FilteredSteamGames => _filteredSteamGames;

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
    public ICommand CheckForUpdatesCommand { get; }
    public ICommand InstallUpdateCommand { get; }
    public ICommand CancelUpdateCommand { get; }
    public ICommand DismissUpdateBannerCommand { get; }
    public ICommand DismissJustUpdatedBannerCommand { get; }
    public ICommand OpenReleaseNotesCommand { get; }
    public ICommand RepairInstallationCommand { get; }
    public ICommand RefreshSteamLibraryCommand { get; }
    public ICommand OpenSteamFolderCommand { get; }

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

    public bool SteamEnabled
    {
        get => _config.Steam.Enabled;
        set
        {
            if (_config.Steam.Enabled == value)
            {
                return;
            }

            _config.Steam.Enabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SteamTabLabel));
            SaveImmediate();
        }
    }

    public string SteamTabLabel => !SteamEnabled
        ? "Steam · Off"
        : SteamTotalGamesCount > 0
            ? $"Steam · {SteamTotalGamesCount:N0}"
            : "Steam · On";

    public bool SteamShowArtwork
    {
        get => _config.Steam.ShowGameArtwork;
        set
        {
            if (_config.Steam.ShowGameArtwork == value)
            {
                return;
            }

            _config.Steam.ShowGameArtwork = value;
            OnPropertyChanged();
            SaveImmediate();
        }
    }

    public bool SteamShowBrowsing
    {
        get => _config.Steam.ShowSteamBrowsing;
        set
        {
            if (_config.Steam.ShowSteamBrowsing == value)
            {
                return;
            }

            _config.Steam.ShowSteamBrowsing = value;
            OnPropertyChanged();
            SaveImmediate();
        }
    }

    public bool SteamShowLibraryCount
    {
        get => _config.Steam.ShowLibraryCount;
        set
        {
            if (_config.Steam.ShowLibraryCount == value)
            {
                return;
            }

            _config.Steam.ShowLibraryCount = value;
            OnPropertyChanged();
            SaveImmediate();
        }
    }

    public bool SteamIncludeLuaTools
    {
        get => _config.Steam.IncludeLuaTools;
        set
        {
            if (_config.Steam.IncludeLuaTools == value)
            {
                return;
            }

            _config.Steam.IncludeLuaTools = value;
            OnPropertyChanged();
            SaveImmediate();
            RefreshSteamLibrary();
        }
    }

    public string SteamClientId
    {
        get => _config.Steam.ClientId;
        set
        {
            var trimmed = value?.Trim() ?? string.Empty;
            if (string.Equals(_config.Steam.ClientId, trimmed, StringComparison.Ordinal))
            {
                return;
            }

            _config.Steam.ClientId = trimmed;
            OnPropertyChanged();
            ScheduleSave();
        }
    }

    public string SteamSearchQuery
    {
        get => _steamSearchQuery;
        set
        {
            if (!SetProperty(ref _steamSearchQuery, value))
            {
                return;
            }

            if (!_useDebounce)
            {
                ApplySteamFilter();
                return;
            }

            _steamSearchDebounceCts?.Cancel();
            var cts = new CancellationTokenSource();
            _steamSearchDebounceCts = cts;
            _ = DebounceSteamFilterAsync(cts.Token);
        }
    }

    public string SteamSourceFilter
    {
        get => _steamSourceFilter;
        set
        {
            if (SetProperty(ref _steamSourceFilter, value))
            {
                ApplySteamFilter();
            }
        }
    }

    public bool IsSteamScanning
    {
        get => _isSteamScanning;
        private set => SetProperty(ref _isSteamScanning, value);
    }

    public int SteamTotalGamesCount => _steamSnapshot.TotalCount;
    public string SteamTotalGamesFormatted => $"{_steamSnapshot.TotalCount:N0}";
    public int SteamInstalledGamesCount => _steamSnapshot.InstalledCount;
    public string SteamInstalledGamesFormatted => $"{_steamSnapshot.InstalledCount:N0}";
    public int SteamLuaToolsGamesCount => _steamSnapshot.LuaToolsCount;
    public string SteamLuaToolsGamesFormatted => $"{_steamSnapshot.LuaToolsCount:N0}";
    public bool IsSteamFound => _steamSnapshot.IsSteamFound;
    public bool HasFilteredSteamGames => _filteredSteamGames.Count > 0;
    public string SteamSearchPlaceholder => SteamTotalGamesCount > 0
        ? $"Search {SteamTotalGamesCount:N0} games by title or AppID..."
        : "Search Steam games by title or AppID...";
    public string SteamFilteredSummary => SteamTotalGamesCount > 0
        ? $"Showing {_filteredSteamGames.Count:N0} of {SteamTotalGamesCount:N0} games"
        : "No local Steam games loaded";
    public string SteamPathSummary => _steamSnapshot.IsSteamFound
        ? $"Steam: {_steamSnapshot.SteamPath}"
        : "Steam installation not found";
    public string SteamEmptyTitle => !IsSteamFound
        ? "Steam installation not found"
        : SteamTotalGamesCount == 0
            ? "No local Steam games found"
            : "No matching Steam games";
    public string SteamEmptySubtitle => !IsSteamFound
        ? "Install Steam or launch it once so Presence can locate your library."
        : SteamTotalGamesCount == 0
            ? "Click Refresh after installing games or adding LuaTools manifests."
            : "Adjust your search query or source filter.";

    public bool IsSteamGamePlaying =>
        !_latestSnapshot.IsPaused &&
        !_latestSnapshot.IsIncognitoHidden &&
        _latestSnapshot.Activity?.RuleId is { } id &&
        id.StartsWith("steam:", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(id, "steam:client", StringComparison.OrdinalIgnoreCase);

    public string SteamNowPlayingText => IsSteamGamePlaying && _latestSnapshot.Activity is { } act
        ? act.AppName
        : "Idle";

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

    public bool AutoUpdate
    {
        get => _config.AutoUpdate;
        set
        {
            if (_config.AutoUpdate == value)
            {
                return;
            }

            _config.AutoUpdate = value;
            if (value)
            {
                _config.SkippedUpdateVersion = string.Empty;
            }
            OnPropertyChanged();
            SaveImmediate();
            _updateService?.SetAutoUpdate(value);
        }
    }

    public string CurrentVersionLabel => InstallManager.CurrentVersionTag;

    public string UpdateStatusText => _isRepairing
        ? _repairStatusText
        : string.IsNullOrEmpty(_repairStatusText)
            ? _updateState.StatusMessage
            : _repairStatusText;

    public string UpdateDetailText => _isRepairing
        ? _repairDetailText
        : string.IsNullOrEmpty(_repairDetailText)
            ? _updateState.DetailMessage
            : _repairDetailText;

    public double UpdateProgressPercent => _isRepairing ? _repairProgressPercent : _updateState.ProgressPercent;

    public bool IsUpdateProgressVisible =>
        _isRepairing ||
        _updateState.Status is UpdateStatus.Checking or UpdateStatus.Downloading or UpdateStatus.Installing;

    public bool IsUpdateIndeterminate => !_isRepairing && _updateState.IsIndeterminate;

    public bool IsDownloadingUpdate =>
        _updateState.Status is UpdateStatus.Downloading or UpdateStatus.Installing;

    public bool HasUpdateAvailable =>
        !_isRepairing &&
        _updateState.Status == UpdateStatus.UpdateAvailable &&
        _updateState.AvailableRelease is not null;

    public bool CanCheckUpdates =>
        !_isRepairing &&
        _updateState.Status is not (UpdateStatus.Checking or UpdateStatus.Downloading or UpdateStatus.Installing);

    public bool CanCancelUpdate => _updateState.CanCancel;

    public string AvailableUpdateVersion => _updateState.AvailableRelease?.TagName ?? string.Empty;

    public string AvailableUpdateNotes => _updateState.AvailableRelease?.ReleaseNotes ?? string.Empty;

    public bool HasAvailableUpdateNotes =>
        _updateState.AvailableRelease is not null &&
        !string.IsNullOrWhiteSpace(_updateState.AvailableRelease.ReleaseNotes);

    public bool ShowUpdateBanner
    {
        get
        {
            if (_updateState.Status is UpdateStatus.Downloading or UpdateStatus.Installing)
            {
                return true;
            }

            if (_updateState.Status == UpdateStatus.UpdateAvailable &&
                _updateState.AvailableRelease is { } release &&
                !_updateBannerDismissed &&
                !string.Equals(_config.SkippedUpdateVersion, release.TagName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }
    }

    public string UpdateBannerText => _updateState.Status switch
    {
        UpdateStatus.Downloading => $"Downloading Presence {AvailableUpdateVersion} — {_updateState.DetailMessage}",
        UpdateStatus.Installing => $"Installing Presence {AvailableUpdateVersion}...",
        UpdateStatus.UpdateAvailable => $"Presence {AvailableUpdateVersion} is available to install.",
        _ => string.Empty
    };

    public bool ShowJustUpdatedBanner
    {
        get => _showJustUpdatedBanner;
        private set => SetProperty(ref _showJustUpdatedBanner, value);
    }

    public string JustUpdatedBannerText => $"Updated to Presence {InstallManager.CurrentVersionTag}.";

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

        UpdateActiveSteamGameHighlight(activeRuleId);
        OnPropertyChanged(nameof(IsSteamGamePlaying));
        OnPropertyChanged(nameof(SteamNowPlayingText));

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
                : "Switch to VS Code, Steam, Blender, or Figma to detect activity.";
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

    private void CheckForUpdates()
    {
        if (_updateService is null)
        {
            return;
        }

        _repairStatusText = string.Empty;
        _repairDetailText = string.Empty;
        _updateBannerDismissed = false;
        _ = _updateService.CheckForUpdatesAsync(userInitiated: true);
    }

    private void InstallUpdate()
    {
        if (_updateService is null)
        {
            return;
        }

        _repairStatusText = string.Empty;
        _repairDetailText = string.Empty;
        _updateBannerDismissed = false;
        _ = _updateService.DownloadAndPrepareUpdateAsync();
    }

    private void CancelUpdate() => _updateService?.CancelDownload();

    private void DismissUpdateBanner()
    {
        _updateBannerDismissed = true;
        if (_updateState.AvailableRelease is { } release && !AutoUpdate)
        {
            _config.SkippedUpdateVersion = release.TagName;
            SaveImmediate();
        }
        OnPropertyChanged(nameof(ShowUpdateBanner));
    }

    private void OpenReleaseNotes()
    {
        var url = _updateState.AvailableRelease?.HtmlUrl ?? UpdateService.ReleasesPageUrl;
        if (_openUrl is not null)
        {
            _openUrl(url);
            return;
        }

        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private async void RepairInstallation()
    {
        if (_isRepairing)
        {
            return;
        }

        _isRepairing = true;
        _repairStatusText = "Repairing installation...";
        _repairDetailText = "Checking application files...";
        _repairProgressPercent = 15;
        NotifyUpdateProperties();

        try
        {
            var progress = new Progress<InstallProgress>(p =>
            {
                _repairStatusText = p.Stage;
                _repairDetailText = p.Detail;
                _repairProgressPercent = p.Percent;
                NotifyUpdateProperties();
            });

            var sha = await Task.Run(() => InstallManager.RepairInPlaceAsync(_config, progress));
            _repairStatusText = "Installation verified and repaired";
            _repairDetailText = $"{InstallManager.CurrentVersionTag} · SHA-256 {sha[..12]}";
            _repairProgressPercent = 100;
        }
        catch (Exception ex)
        {
            _repairStatusText = "Repair failed";
            _repairDetailText = ex.Message;
        }
        finally
        {
            _isRepairing = false;
            NotifyUpdateProperties();
        }
    }

    private void OnUpdateServiceStateChanged(UpdateState state)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => ApplyUpdateState(state));
            return;
        }

        ApplyUpdateState(state);
    }

    private void ApplyUpdateState(UpdateState state)
    {
        _repairStatusText = string.Empty;
        _repairDetailText = string.Empty;
        if (state.Status == UpdateStatus.UpdateAvailable &&
            !string.Equals(state.AvailableRelease?.TagName, _updateState.AvailableRelease?.TagName, StringComparison.OrdinalIgnoreCase))
        {
            _updateBannerDismissed = false;
        }

        _updateState = state;
        NotifyUpdateProperties();
    }

    private void NotifyUpdateProperties()
    {
        OnPropertyChanged(nameof(UpdateStatusText));
        OnPropertyChanged(nameof(UpdateDetailText));
        OnPropertyChanged(nameof(UpdateProgressPercent));
        OnPropertyChanged(nameof(IsUpdateProgressVisible));
        OnPropertyChanged(nameof(IsUpdateIndeterminate));
        OnPropertyChanged(nameof(IsDownloadingUpdate));
        OnPropertyChanged(nameof(HasUpdateAvailable));
        OnPropertyChanged(nameof(CanCheckUpdates));
        OnPropertyChanged(nameof(CanCancelUpdate));
        OnPropertyChanged(nameof(AvailableUpdateVersion));
        OnPropertyChanged(nameof(AvailableUpdateNotes));
        OnPropertyChanged(nameof(HasAvailableUpdateNotes));
        OnPropertyChanged(nameof(ShowUpdateBanner));
        OnPropertyChanged(nameof(UpdateBannerText));
    }

    private async void RefreshSteamLibrary()
    {
        if (_steamLibrary is null || IsSteamScanning)
        {
            return;
        }

        IsSteamScanning = true;
        try
        {
            await _steamLibrary.RefreshAsync(_config.Steam);
        }
        catch
        {
        }
        finally
        {
            IsSteamScanning = false;
        }
    }

    private void OpenSteamFolder()
    {
        var dir = !string.IsNullOrWhiteSpace(_steamSnapshot.SteamPath) && Directory.Exists(_steamSnapshot.SteamPath)
            ? _steamSnapshot.SteamPath
            : SteamLibraryService.ResolveSteamPath(_config.Steam.CustomSteamPath);

        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            return;
        }

        if (_openFolder is not null)
        {
            _openFolder(dir);
            return;
        }

        Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
    }

    private void OnSteamLibraryUpdated(SteamLibrarySnapshot snapshot)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => ApplySteamSnapshot(snapshot));
            return;
        }

        ApplySteamSnapshot(snapshot);
    }

    private void ApplySteamSnapshot(SteamLibrarySnapshot snapshot)
    {
        _steamSnapshot = snapshot;
        _allSteamGames.Clear();
        _steamGamesById.Clear();
        _allSteamGames.EnsureCapacity(snapshot.Games.Count);

        var activeId = ParseSteamAppId(_latestSnapshot.IsPaused || _latestSnapshot.IsIncognitoHidden
            ? null
            : _latestSnapshot.Activity?.RuleId);
        _activeSteamAppId = activeId;

        foreach (var game in snapshot.Games)
        {
            var isEnabled = !_hiddenSteamAppIds.Contains(game.AppId);
            var vm = new SteamGameViewModel(game, isEnabled, OnSteamGameRpcToggled)
            {
                IsPlaying = activeId.HasValue && activeId.Value == game.AppId
            };
            _allSteamGames.Add(vm);
            _steamGamesById.TryAdd(game.AppId, vm);
        }

        ApplySteamFilter();

        OnPropertyChanged(nameof(SteamTotalGamesCount));
        OnPropertyChanged(nameof(SteamTotalGamesFormatted));
        OnPropertyChanged(nameof(SteamInstalledGamesCount));
        OnPropertyChanged(nameof(SteamInstalledGamesFormatted));
        OnPropertyChanged(nameof(SteamLuaToolsGamesCount));
        OnPropertyChanged(nameof(SteamLuaToolsGamesFormatted));
        OnPropertyChanged(nameof(IsSteamFound));
        OnPropertyChanged(nameof(SteamTabLabel));
        OnPropertyChanged(nameof(SteamSearchPlaceholder));
        OnPropertyChanged(nameof(SteamPathSummary));
        OnPropertyChanged(nameof(SteamEmptyTitle));
        OnPropertyChanged(nameof(SteamEmptySubtitle));
    }

    private void OnSteamGameRpcToggled(uint appId, bool enabled)
    {
        if (enabled)
        {
            _hiddenSteamAppIds.Remove(appId);
            _config.Steam.HiddenAppIds.RemoveAll(id => id == appId);
        }
        else if (_hiddenSteamAppIds.Add(appId))
        {
            _config.Steam.HiddenAppIds.Add(appId);
        }

        SaveImmediate();
    }

    private async Task DebounceSteamFilterAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(100, ct);
            if (!ct.IsCancellationRequested)
            {
                ApplySteamFilter();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ApplySteamFilter()
    {
        var query = _steamSearchQuery.Trim();
        var filter = _steamSourceFilter;

        var list = new List<SteamGameViewModel>(string.IsNullOrEmpty(query) && filter == "All"
            ? _allSteamGames.Count
            : Math.Min(256, _allSteamGames.Count));

        foreach (var vm in _allSteamGames)
        {
            var matchesSource = filter switch
            {
                "Installed" => vm.IsInstalled,
                "LuaTools" => vm.IsLuaTools,
                "Owned" => vm.IsOwned,
                _ => true
            };

            if (!matchesSource)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(query) &&
                !vm.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !vm.AppIdText.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            list.Add(vm);
        }

        _filteredSteamGames = list;
        OnPropertyChanged(nameof(FilteredSteamGames));
        OnPropertyChanged(nameof(HasFilteredSteamGames));
        OnPropertyChanged(nameof(SteamFilteredSummary));
        OnPropertyChanged(nameof(SteamEmptyTitle));
        OnPropertyChanged(nameof(SteamEmptySubtitle));
    }

    private void UpdateActiveSteamGameHighlight(string? activeRuleId)
    {
        var nextId = ParseSteamAppId(activeRuleId);
        if (_activeSteamAppId == nextId)
        {
            return;
        }

        if (_activeSteamAppId.HasValue &&
            _steamGamesById.TryGetValue(_activeSteamAppId.Value, out var prevVm))
        {
            prevVm.IsPlaying = false;
        }

        _activeSteamAppId = nextId;
        if (nextId.HasValue &&
            _steamGamesById.TryGetValue(nextId.Value, out var nextVm))
        {
            nextVm.IsPlaying = true;
        }
    }

    private static uint? ParseSteamAppId(string? ruleId)
    {
        if (string.IsNullOrWhiteSpace(ruleId) ||
            !ruleId.StartsWith("steam:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var suffix = ruleId.AsSpan("steam:".Length);
        return uint.TryParse(suffix, out var id) && id > 0 ? id : null;
    }

    public void Dispose()
    {
        if (_updateService is not null)
        {
            _updateService.StateChanged -= OnUpdateServiceStateChanged;
        }

        if (_steamLibrary is not null)
        {
            _steamLibrary.LibraryUpdated -= OnSteamLibraryUpdated;
        }

        _steamSearchDebounceCts?.Cancel();
        _steamSearchDebounceCts?.Dispose();
        _steamSearchDebounceCts = null;

        _saveDebounceCts?.Cancel();
        _saveDebounceCts?.Dispose();
        _saveDebounceCts = null;

        _allSteamGames.Clear();
        _steamGamesById.Clear();
        _filteredSteamGames = Array.Empty<SteamGameViewModel>();
        PreviewIcon = null;
    }
}
