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
    Template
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
    public bool ShowPageTitles { get; set; }
    public string ClientId { get; set; } = string.Empty;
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
    public BrowserSettings Browser { get; set; } = new();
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
    long? EndUnixSeconds = null);

public record BrowserMediaInfo(
    string Title,
    string Artist,
    bool IsPlaying,
    TimeSpan Position,
    TimeSpan Duration);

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
    int CliPid = 0);
