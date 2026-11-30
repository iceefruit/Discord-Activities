using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Presence.Core;

namespace Presence.UI;

public sealed record RunningAppOption(string Display, string ProcessName, string WindowTitle, bool IsPlaceholder);
public sealed record PresetLogoOption(string Label, string Url);

public sealed class EditAppViewModel : ObservableObject
{
    private static readonly HttpClient ImageHttp = new() { Timeout = TimeSpan.FromSeconds(5) };

    private readonly AppRule _workingRule;
    private CancellationTokenSource? _previewCts;

    private string _name;
    private string _processNamesText;
    private string _commandKeywordsText;
    private AppCategory _category;
    private ActivityKind _activityType;
    private ParserMode _parser;
    private bool _showFileName;
    private string _detailsTemplate;
    private string _stateTemplate;
    private string _imageUrl;
    private string _clientId;
    private string _validationError = string.Empty;

    private RunningAppOption? _selectedRunningApp;
    private PresetLogoOption? _selectedPresetLogo;
    private ImageSource? _logoPreview;
    private string _previewFallback = "?";

    public EditAppViewModel(AppRule? existing, Func<List<RunningAppItem>>? getRunningApps = null)
    {
        _workingRule = existing?.Clone() ?? new AppRule
        {
            Category = AppCategory.Custom,
            Parser = ParserMode.Generic,
            ActivityType = ActivityKind.Playing,
            Enabled = true
        };

        DialogTitle = existing is null ? "Add App" : $"Edit {existing.Name}";

        _name = _workingRule.Name;
        _processNamesText = string.Join(", ", _workingRule.ProcessNames);
        _commandKeywordsText = string.Join(", ", _workingRule.CommandKeywords);
        _category = _workingRule.Category;
        _activityType = _workingRule.ActivityType;
        _parser = _workingRule.Parser;
        _showFileName = _workingRule.ShowFileName;
        _detailsTemplate = _workingRule.DetailsTemplate;
        _stateTemplate = _workingRule.StateTemplate;
        _imageUrl = _workingRule.ImageUrl;
        _clientId = _workingRule.ClientId;

        RunningApps = new ObservableCollection<RunningAppOption>();
        ParserModes = Enum.GetValues<ParserMode>();

        var presets = new List<PresetLogoOption> { new("Choose preset logo...", string.Empty) };
        foreach (var kv in ConfigStore.PresetIcons)
        {
            presets.Add(new PresetLogoOption(kv.Key, kv.Value));
        }
        PresetLogos = presets;
        _selectedPresetLogo = presets[0];

        RefreshRunningAppsCommand = new RelayCommand(() => LoadRunningApps(getRunningApps));

        LoadRunningApps(getRunningApps);
        UpdatePreviewFallback();
        _ = UpdateLogoPreviewAsync(_imageUrl);
    }

    public string DialogTitle { get; }
    public ObservableCollection<RunningAppOption> RunningApps { get; }
    public IReadOnlyList<ParserMode> ParserModes { get; }
    public IReadOnlyList<PresetLogoOption> PresetLogos { get; }
    public ICommand RefreshRunningAppsCommand { get; }

    public RunningAppOption? SelectedRunningApp
    {
        get => _selectedRunningApp;
        set
        {
            if (!SetProperty(ref _selectedRunningApp, value) || value is null || value.IsPlaceholder)
            {
                return;
            }

            ProcessNamesText = value.ProcessName;
            if (string.IsNullOrWhiteSpace(Name))
            {
                Name = value.ProcessName;
            }
        }
    }

    public PresetLogoOption? SelectedPresetLogo
    {
        get => _selectedPresetLogo;
        set
        {
            if (!SetProperty(ref _selectedPresetLogo, value) || value is null || string.IsNullOrEmpty(value.Url))
            {
                return;
            }

            ImageUrl = value.Url;
        }
    }

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value))
            {
                ValidationError = string.Empty;
                UpdatePreviewFallback();
                RaiseLivePreviewChanged();
            }
        }
    }

    public string ProcessNamesText
    {
        get => _processNamesText;
        set
        {
            if (SetProperty(ref _processNamesText, value))
            {
                ValidationError = string.Empty;
            }
        }
    }

    public string CommandKeywordsText
    {
        get => _commandKeywordsText;
        set
        {
            if (SetProperty(ref _commandKeywordsText, value))
            {
                ValidationError = string.Empty;
            }
        }
    }

    public AppCategory Category
    {
        get => _category;
        set
        {
            if (SetProperty(ref _category, value))
            {
                OnPropertyChanged(nameof(IsCliCategory));
            }
        }
    }

    public bool IsCliCategory => Category == AppCategory.Cli;

    public ActivityKind ActivityType
    {
        get => _activityType;
        set
        {
            if (SetProperty(ref _activityType, value))
            {
                RaiseLivePreviewChanged();
            }
        }
    }

    public ParserMode Parser
    {
        get => _parser;
        set
        {
            if (SetProperty(ref _parser, value))
            {
                RaiseLivePreviewChanged();
            }
        }
    }

    public bool ShowFileName
    {
        get => _showFileName;
        set
        {
            if (SetProperty(ref _showFileName, value))
            {
                RaiseLivePreviewChanged();
            }
        }
    }

    public string DetailsTemplate
    {
        get => _detailsTemplate;
        set
        {
            if (SetProperty(ref _detailsTemplate, value))
            {
                RaiseLivePreviewChanged();
            }
        }
    }

    public string StateTemplate
    {
        get => _stateTemplate;
        set
        {
            if (SetProperty(ref _stateTemplate, value))
            {
                RaiseLivePreviewChanged();
            }
        }
    }

    public string ImageUrl
    {
        get => _imageUrl;
        set
        {
            if (SetProperty(ref _imageUrl, value))
            {
                _ = UpdateLogoPreviewAsync(value);
            }
        }
    }

    public string ClientId
    {
        get => _clientId;
        set
        {
            if (SetProperty(ref _clientId, value))
            {
                RaiseLivePreviewChanged();
            }
        }
    }

    public string ValidationError
    {
        get => _validationError;
        private set
        {
            if (SetProperty(ref _validationError, value))
            {
                OnPropertyChanged(nameof(HasValidationError));
            }
        }
    }

    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationError);

    public ImageSource? LogoPreview
    {
        get => _logoPreview;
        private set
        {
            if (SetProperty(ref _logoPreview, value))
            {
                OnPropertyChanged(nameof(HasLogoPreview));
            }
        }
    }

    public bool HasLogoPreview => LogoPreview is not null;

    public string PreviewFallback
    {
        get => _previewFallback;
        private set => SetProperty(ref _previewFallback, value);
    }

    public string LivePreviewHeader
    {
        get
        {
            var verb = ActivityType switch
            {
                ActivityKind.Watching => "Watching",
                ActivityKind.Listening => "Listening to",
                ActivityKind.Competing => "Competing in",
                _ => "Playing"
            };
            var displayName = string.IsNullOrWhiteSpace(Name) ? "App" : Name.Trim();
            return $"{verb} {displayName}";
        }
    }

    public string LivePreviewDetails
    {
        get
        {
            var displayName = string.IsNullOrWhiteSpace(Name) ? "App" : Name.Trim();
            var hasCustomClientId = !string.IsNullOrWhiteSpace(ClientId);

            if (!string.IsNullOrWhiteSpace(DetailsTemplate))
            {
                var resolved = ResolvePreviewTokens(DetailsTemplate);
                return string.IsNullOrWhiteSpace(resolved)
                    ? (hasCustomClientId ? $"Using {displayName}" : displayName)
                    : resolved;
            }

            if (!hasCustomClientId)
            {
                return displayName;
            }

            return Parser switch
            {
                ParserMode.VsCodeLike or ParserMode.JetBrains or ParserMode.CliCwd => "In project-alpha",
                ParserMode.VisualStudio => ShowFileName ? "In project-alpha" : "In Visual Studio",
                _ => ShowFileName ? "In project-alpha" : $"In {displayName}"
            };
        }
    }

    public string LivePreviewState
    {
        get
        {
            var displayName = string.IsNullOrWhiteSpace(Name) ? "App" : Name.Trim();
            var hasCustomClientId = !string.IsNullOrWhiteSpace(ClientId);

            if (!string.IsNullOrWhiteSpace(StateTemplate))
            {
                return ResolvePreviewTokens(StateTemplate);
            }

            if (hasCustomClientId)
            {
                return ShowFileName ? "Editing main.cs" : displayName;
            }

            return Parser switch
            {
                ParserMode.VsCodeLike or ParserMode.JetBrains => ShowFileName
                    ? "In project-alpha - main.cs"
                    : "In project-alpha",
                ParserMode.Blender => ShowFileName ? "Working on scene.blend" : "Working in Blender",
                ParserMode.Figma => ShowFileName ? "Designing Landing Page" : "Designing in Figma",
                ParserMode.VisualStudio => ShowFileName ? "In project-alpha" : "Working in Visual Studio",
                ParserMode.ClaudeDesktop or ParserMode.CodexDesktop => ShowFileName ? "In project-alpha" : "Active",
                ParserMode.CliCwd => "In project-alpha",
                _ => ShowFileName ? "project-alpha — main.cs" : "Active"
            };
        }
    }

    public bool TryBuildResult(out AppRule? result)
    {
        var trimmedName = Name.Trim();
        if (string.IsNullOrWhiteSpace(trimmedName))
        {
            ValidationError = "Enter a display name for this app.";
            result = null;
            return false;
        }

        var procs = SplitCsv(ProcessNamesText);
        var keywords = SplitCsv(CommandKeywordsText);

        if (procs.Count == 0 && keywords.Count == 0)
        {
            ValidationError = "Enter at least one process name or CLI keyword.";
            result = null;
            return false;
        }

        _workingRule.Name = trimmedName;
        _workingRule.ProcessNames = procs;
        _workingRule.CommandKeywords = keywords;
        _workingRule.Category = Category;
        _workingRule.ActivityType = ActivityType;
        _workingRule.Parser = Parser;
        _workingRule.ShowFileName = ShowFileName;
        _workingRule.DetailsTemplate = DetailsTemplate.Trim();
        _workingRule.StateTemplate = StateTemplate.Trim();
        _workingRule.ImageUrl = ImageUrl.Trim();
        _workingRule.ClientId = ClientId.Trim();

        ValidationError = string.Empty;
        result = _workingRule;
        return true;
    }

    private void LoadRunningApps(Func<List<RunningAppItem>>? getRunningApps)
    {
        var apps = (getRunningApps ?? WindowWatcher.GetRunningDesktopApps).Invoke();

        RunningApps.Clear();
        var placeholder = new RunningAppOption("Select a currently open app...", string.Empty, string.Empty, true);
        RunningApps.Add(placeholder);

        foreach (var app in apps)
        {
            var shortTitle = app.WindowTitle.Length > 34
                ? app.WindowTitle[..31] + "..."
                : app.WindowTitle;
            RunningApps.Add(new RunningAppOption(
                $"{app.ProcessName}  ({shortTitle})",
                app.ProcessName,
                app.WindowTitle,
                false));
        }

        _selectedRunningApp = placeholder;
        OnPropertyChanged(nameof(SelectedRunningApp));
    }

    private string ResolvePreviewTokens(string template)
    {
        var appName = string.IsNullOrWhiteSpace(Name) ? "App" : Name.Trim();
        return template
            .Replace("{app}", appName, StringComparison.OrdinalIgnoreCase)
            .Replace("{folder}", "project-alpha", StringComparison.OrdinalIgnoreCase)
            .Replace("{file}", ShowFileName ? "main.cs" : string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{title}", ShowFileName ? "project-alpha — main.cs" : string.Empty, StringComparison.OrdinalIgnoreCase)
            .Trim();
    }

    private void RaiseLivePreviewChanged()
    {
        OnPropertyChanged(nameof(LivePreviewHeader));
        OnPropertyChanged(nameof(LivePreviewDetails));
        OnPropertyChanged(nameof(LivePreviewState));
    }

    private void UpdatePreviewFallback()
    {
        if (LogoPreview is null)
        {
            PreviewFallback = string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim()[..1].ToUpperInvariant();
        }
    }

    private async Task UpdateLogoPreviewAsync(string url)
    {
        _previewCts?.Cancel();
        _previewCts = new CancellationTokenSource();
        var ct = _previewCts.Token;

        LogoPreview = null;
        UpdatePreviewFallback();

        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }

        try
        {
            var bytes = await ImageHttp.GetByteArrayAsync(uri, ct);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            LogoPreview = bmp;
            PreviewFallback = string.Empty;
        }
        catch
        {
            // Keep clean fallback letter if image fails to load.
        }
    }

    private static List<string> SplitCsv(string raw) =>
        raw.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Select(s => s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s)
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}
