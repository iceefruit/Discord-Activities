namespace Presence.Core;

public enum ActivityKind
{
    Playing = 0,
    Listening = 2,
    Watching = 3,
    Competing = 5
}

public enum AppCategory
{
    Desktop,
    Cli,
    Custom
}

public enum ParserMode
{
    Generic,
    VsCodeLike,
    Blender,
    Figma,
    ClaudeDesktop,
    CodexDesktop,
    JetBrains,
    VisualStudio,
    CliCwd,
    Template,
    Spotify
}

public enum DiscordConnectionState
{
    NoClientId,
    Disconnected,
    Connected,
    Error
}

public class AppRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = string.Empty;
    public AppCategory Category { get; set; } = AppCategory.Custom;
    public bool Enabled { get; set; } = true;
    public List<string> ProcessNames { get; set; } = [];
    public List<string> CommandKeywords { get; set; } = [];
    public ParserMode Parser { get; set; } = ParserMode.Generic;
    public ActivityKind ActivityType { get; set; } = ActivityKind.Playing;
    public string DetailsTemplate { get; set; } = string.Empty;
    public string StateTemplate { get; set; } = string.Empty;
    public string ImageUrl { get; set; } = string.Empty;
    public string SmallImageUrl { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public bool ShowFileName { get; set; } = true;

    public AppRule Clone() => new()
    {
        Id = Id,
        Name = Name,
        Category = Category,
        Enabled = Enabled,
        ProcessNames = new List<string>(ProcessNames),
        CommandKeywords = new List<string>(CommandKeywords),
        Parser = Parser,
        ActivityType = ActivityType,
        DetailsTemplate = DetailsTemplate,
        StateTemplate = StateTemplate,
        ImageUrl = ImageUrl,
        SmallImageUrl = SmallImageUrl,
        ClientId = ClientId,
        ShowFileName = ShowFileName
    };
}

public class BrowserSettings
{
    public bool Enabled { get; set; }
    public bool ShowVideoTitles { get; set; } = true;
    public bool ShowPageTitles { get; set; } = true;
    public bool ShowSearchQueries { get; set; } = true;
    public bool EnableBrowserBridge { get; set; } = true;
    public string ClientId { get; set; } = string.Empty;
}

public class SteamSettings
{
    public bool Enabled { get; set; } = true;
    public bool ShowGameArtwork { get; set; } = true;
    public bool ShowSteamBrowsing { get; set; } = true;
    public bool ShowLibraryCount { get; set; } = true;
    public bool IncludeLuaTools { get; set; } = true;
    public string CustomSteamPath { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public List<uint> HiddenAppIds { get; set; } = [];
}

public class AppConfig
{
    public int ConfigVersion { get; set; } = 1;
    public string DefaultClientId { get; set; } = string.Empty;
    public int PollIntervalMs { get; set; } = 2000;
    public bool StartWithWindows { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool KeepLastWhenIdleOrDiscord { get; set; } = true;
    public bool DarkTheme { get; set; } = true;
    public double WindowOpacity { get; set; } = 1.0;
    public bool AutoUpdate { get; set; } = true;
    public string SkippedUpdateVersion { get; set; } = string.Empty;
    public string LastInstalledVersion { get; set; } = string.Empty;
    public DateTimeOffset? LastUpdateCheckUtc { get; set; }
    public BrowserSettings Browser { get; set; } = new();
    public SteamSettings Steam { get; set; } = new();
    public List<AppRule> Apps { get; set; } = [];
}

public record DetectedActivity(
    string RuleId,
    string AppName,
    ActivityKind Kind,
    string Details,
    string State,
    string LargeImage,
    string LargeText,
    string SmallImage,
    string SmallText,
    string ClientId,
    int SourcePid,
    string SessionKey,
    int StatusDisplayType = 2,
    long? StartUnixOverride = null,
    long? EndUnixSeconds = null,
    bool SuppressTimestamps = false,
    bool IsMediaPaused = false,
    TimeSpan? MediaPosition = null,
    TimeSpan? MediaDuration = null);

public record BrowserMediaInfo(
    string Title,
    string Artist,
    bool IsPlaying,
    TimeSpan Position,
    TimeSpan Duration,
    string Subtitle = "",
    string Description = "",
    string ShowTitle = "",
    string EpisodeLabel = "",
    bool IsLive = false,
    double PlaybackRate = 1.0,
    int SeekSequence = 0,
    string Source = "smtc");

public record BrowserTabContext(
    string BrowserProcess,
    string Url,
    string Title,
    string FavIconUrl,
    bool IsIncognito,
    DateTimeOffset UpdatedUtc,
    BrowserMediaInfo? Media = null,
    string Source = "uia");

public record ForegroundWindowInfo(
    nint Hwnd,
    int Pid,
    string ProcessName,
    string ExecutablePath,
    string Title);

public record RunningAppItem(string ProcessName, string WindowTitle);

public sealed record SwitchableApp(
    string Key,
    string DisplayName,
    string AppName,
    nint Hwnd,
    int WindowPid,
    string RuleId,
    bool IsBrowser,
    bool IsCli,
    int CliPid = 0,
    bool IsSteam = false,
    uint SteamAppId = 0);
