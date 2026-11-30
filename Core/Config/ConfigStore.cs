using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Presence.Core;

public class ConfigStore
{
    public const int CurrentConfigVersion = 5;
    public const string BuiltInDefaultClientId = "1576874609507049613";
    public const string IconBaseUrl = "https://cdn.jsdelivr.net/gh/homarr-labs/dashboard-icons/png/";

    public const string SteamIconUrl = IconBaseUrl + "steam.png";
    public const string YouTubeSquareIconUrl = "https://img.icons8.com/color/512/youtube-play.png";
    public const string GoogleIconUrl = IconBaseUrl + "google.png";
    public const string CanvaIconUrl = IconBaseUrl + "canva.png";
    public const string PlayBadgeIconUrl = "https://img.icons8.com/ios-filled/512/ffffff/play--v1.png";
    public const string PauseBadgeIconUrl = "https://img.icons8.com/ios-filled/512/ffffff/pause--v1.png";
    private const string AntigravityIconUrl = "https://antigravity.google/apple-touch-icon.png";
    private const string CursorIconUrl = "https://avatars.githubusercontent.com/u/126759922?v=4";
    private const string WindsurfIconUrl = "https://avatars.githubusercontent.com/u/105672753?v=4";
    private const string BlenderIconUrl = "https://img.icons8.com/color/512/blender-3d.png";
    private const string FigmaIconUrl = "https://avatars.githubusercontent.com/u/5155369?v=4";
    private const string VisualStudioIconUrl = "https://img.icons8.com/color/512/visual-studio--v2.png";
    private const string JetBrainsIconUrl = "https://avatars.githubusercontent.com/u/878437?v=4";
    private const string UnityIconUrl = "https://img.icons8.com/ios-filled/512/ffffff/unity.png";
    private const string RobloxIconUrl = IconBaseUrl + "roblox.png";
    private const string MinecraftIconUrl = IconBaseUrl + "minecraft.png";
    private const string EpicGamesIconUrl = IconBaseUrl + "epic-games.png";
    private const string UnrealEngineIconUrl = IconBaseUrl + "unreal-engine.png";
    private const string ObsStudioIconUrl = "https://img.icons8.com/color/512/obs-studio.png";
    private const string VlcIconUrl = "https://img.icons8.com/color/512/vlc.png";
    private const string DaVinciResolveIconUrl = "https://img.icons8.com/color/512/davinci-resolve.png";
    private const string PhotoshopIconUrl = "https://img.icons8.com/color/512/adobe-photoshop--v1.png";
    private const string PremiereProIconUrl = "https://img.icons8.com/color/512/adobe-premiere-pro--v1.png";
    private const string AfterEffectsIconUrl = "https://img.icons8.com/color/512/adobe-after-effects--v1.png";
    private const string ValorantIconUrl = "https://img.icons8.com/color/512/valorant.png";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public static readonly IReadOnlyDictionary<string, string> PresetIcons = new Dictionary<string, string>
    {
        ["VS Code"] = Icon("visual-studio-code.png"),
        ["Antigravity"] = AntigravityIconUrl,
        ["Cursor"] = CursorIconUrl,
        ["Windsurf"] = WindsurfIconUrl,
        ["Visual Studio"] = VisualStudioIconUrl,
        ["JetBrains"] = JetBrainsIconUrl,
        ["Code / Editor"] = Icon("code.png"),
        ["Claude"] = Icon("claude-ai.png"),
        ["OpenAI / Codex"] = Icon("openai.png"),
        ["Blender"] = BlenderIconUrl,
        ["Figma"] = FigmaIconUrl,
        ["Terminal"] = Icon("terminal.png"),
        ["Neovim"] = Icon("neovim.png"),
        ["Unity"] = UnityIconUrl,
        ["Godot"] = Icon("godot.png"),
        ["Unreal Engine"] = UnrealEngineIconUrl,
        ["Steam"] = SteamIconUrl,
        ["Roblox"] = RobloxIconUrl,
        ["Minecraft"] = MinecraftIconUrl,
        ["Valorant"] = ValorantIconUrl,
        ["Epic Games"] = EpicGamesIconUrl,
        ["OBS Studio"] = ObsStudioIconUrl,
        ["VLC"] = VlcIconUrl,
        ["DaVinci Resolve"] = DaVinciResolveIconUrl,
        ["Adobe Photoshop"] = PhotoshopIconUrl,
        ["Adobe Premiere Pro"] = PremiereProIconUrl,
        ["Adobe After Effects"] = AfterEffectsIconUrl,
        ["Obsidian"] = Icon("obsidian.png"),
        ["Notion"] = Icon("notion.png"),
        ["FL Studio"] = Icon("fl-studio.png"),
        ["GitHub"] = Icon("github.png"),
        ["Google"] = GoogleIconUrl,
        ["Canva"] = CanvaIconUrl,
        ["ChatGPT"] = Icon("chatgpt.png"),
        ["Reddit"] = Icon("reddit.png"),
        ["Instagram"] = Icon("instagram.png"),
        ["Pinterest"] = Icon("pinterest.png"),
        ["WhatsApp"] = Icon("whatsapp.png"),
        ["Telegram"] = Icon("telegram.png"),
        ["TikTok"] = Icon("tiktok.png"),
        ["Amazon"] = Icon("amazon.png"),
        ["YouTube"] = YouTubeSquareIconUrl,
        ["YouTube Music"] = Icon("youtube-music.png"),
        ["Twitch"] = Icon("twitch.png"),
        ["Spotify"] = Icon("spotify.png"),
        ["SoundCloud"] = Icon("soundcloud.png"),
        ["Netflix"] = Icon("netflix.png"),
        ["Prime Video"] = Icon("prime-video.png"),
        ["Disney+"] = Icon("disney-plus.png"),
        ["Crunchyroll"] = Icon("crunchyroll.png"),
        ["Google Chrome"] = Icon("google-chrome.png"),
        ["Firefox"] = Icon("firefox.png"),
        ["Brave"] = Icon("brave.png"),
        ["Microsoft Edge"] = Icon("microsoft-edge.png"),
        ["Opera"] = Icon("opera.png"),
        ["Vivaldi"] = Icon("vivaldi.png"),
        ["Zen Browser"] = Icon("zen-browser.png")
    };

    public string ConfigPath { get; }
    public string ConfigDirectory => Path.GetDirectoryName(ConfigPath) ?? string.Empty;

    public ConfigStore(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            ConfigPath = customPath;
        }
        else
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            ConfigPath = Path.Combine(appData, "Presence", "config.json");
        }
    }

    public static string Icon(string fileName) => IconBaseUrl + fileName;

    public AppConfig Load()
    {
        if (!File.Exists(ConfigPath))
        {
            var defaults = CreateDefaultConfig();
            Save(defaults);
            return defaults;
        }

        try
        {
            var json = File.ReadAllText(ConfigPath);
            var config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            if (config is null)
            {
                return CreateDefaultConfig();
            }

            config.Browser ??= new BrowserSettings();
            config.Steam ??= new SteamSettings();
            config.Steam.HiddenAppIds ??= new List<uint>();
            config.Steam.CustomSteamPath ??= string.Empty;
            config.Steam.ClientId ??= string.Empty;
            config.Apps ??= new List<AppRule>();
            config.SkippedUpdateVersion ??= string.Empty;
            config.LastInstalledVersion ??= string.Empty;
            config.PollIntervalMs = Math.Clamp(config.PollIntervalMs, 1000, 15000);
            config.WindowOpacity = config.WindowOpacity <= 0 ? 1.0 : Math.Clamp(config.WindowOpacity, 0.70, 1.0);

            var modified = false;
            if (string.IsNullOrWhiteSpace(config.DefaultClientId))
            {
                config.DefaultClientId = BuiltInDefaultClientId;
                modified = true;
            }

            if (config.ConfigVersion < 2)
            {
                MigrateToV2(config);
                modified = true;
            }

            if (config.ConfigVersion < 3)
            {
                MigrateToV3(config);
                modified = true;
            }

            if (config.ConfigVersion < 4)
            {
                MigrateToV4(config);
                modified = true;
            }

            if (config.ConfigVersion < CurrentConfigVersion)
            {
                MigrateToV5(config);
                modified = true;
            }

            if (modified)
            {
                Save(config);
            }
            return config;
        }
        catch
        {
            return CreateDefaultConfig();
        }
    }

    public void Save(AppConfig config)
    {
        var dir = Path.GetDirectoryName(ConfigPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(ConfigPath, json);
    }

    public static AppConfig CreateDefaultConfig() => new()
    {
        ConfigVersion = CurrentConfigVersion,
        DefaultClientId = BuiltInDefaultClientId,
        PollIntervalMs = 2000,
        StartWithWindows = true,
        MinimizeToTray = true,
        KeepLastWhenIdleOrDiscord = true,
        DarkTheme = true,
        WindowOpacity = 1.0,
        Browser = new BrowserSettings
        {
            Enabled = false,
            ShowVideoTitles = true,
            ShowPageTitles = true,
            ShowSearchQueries = true,
            EnableBrowserBridge = true,
            ClientId = string.Empty
        },
        Steam = new SteamSettings(),
        Apps = CreateDefaultRules()
    };

    private static void MigrateToV2(AppConfig config)
    {
        var defaultsById = CreateDefaultRules().ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var rule in config.Apps)
        {
            if (!defaultsById.TryGetValue(rule.Id, out var def))
            {
                continue;
            }

            var isOldOrGenericIcon =
                string.IsNullOrWhiteSpace(rule.ImageUrl) ||
                string.Equals(rule.ImageUrl, Icon("code.png"), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rule.ImageUrl, Icon("blender.png"), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rule.ImageUrl, Icon("figma.png"), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rule.ImageUrl, Icon("unity.png"), StringComparison.OrdinalIgnoreCase);

            if (isOldOrGenericIcon)
            {
                rule.ImageUrl = def.ImageUrl;
            }

            if (rule.ActivityType == ActivityKind.Playing && string.IsNullOrWhiteSpace(rule.ClientId))
            {
                rule.ActivityType = ActivityKind.Watching;
            }
        }

        config.ConfigVersion = 2;
    }

    private static void MigrateToV3(AppConfig config)
    {
        config.StartWithWindows = true;
        config.MinimizeToTray = true;
        config.ConfigVersion = 3;
    }

    private static void MigrateToV4(AppConfig config)
    {
        config.Browser ??= new BrowserSettings();
        config.Browser.ShowPageTitles = true;
        config.Browser.ShowSearchQueries = true;
        config.Browser.EnableBrowserBridge = true;
        config.ConfigVersion = 4;
    }

    private static void MigrateToV5(AppConfig config)
    {
        config.Steam ??= new SteamSettings();
        config.Steam.HiddenAppIds ??= new List<uint>();

        var existingIds = config.Apps
            .Select(r => r.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var def in CreateDefaultRules())
        {
            if (existingIds.Add(def.Id))
            {
                config.Apps.Add(def);
            }
        }

        config.ConfigVersion = CurrentConfigVersion;
    }

    public static List<AppRule> CreateDefaultRules()
    {
        static AppRule Desktop(string id, string name, string[] processNames, ParserMode parser, string imageUrl, ActivityKind activity = ActivityKind.Watching) => new()
        {
            Id = id,
            Name = name,
            Category = AppCategory.Desktop,
            Enabled = true,
            ProcessNames = [.. processNames],
            Parser = parser,
            ActivityType = activity,
            ImageUrl = imageUrl,
            ShowFileName = true
        };

        static AppRule Generic(string id, string name, string[] processNames, string details, string state, string imageUrl, ActivityKind activity = ActivityKind.Watching) => new()
        {
            Id = id,
            Name = name,
            Category = AppCategory.Desktop,
            Enabled = true,
            ProcessNames = [.. processNames],
            Parser = ParserMode.Generic,
            ActivityType = activity,
            DetailsTemplate = details,
            StateTemplate = state,
            ImageUrl = imageUrl
        };

        static AppRule Cli(string id, string name, string[] processNames, string[] keywords, string imageUrl) => new()
        {
            Id = id,
            Name = name,
            Category = AppCategory.Cli,
            Enabled = true,
            ProcessNames = [.. processNames],
            CommandKeywords = [.. keywords],
            Parser = ParserMode.CliCwd,
            ActivityType = ActivityKind.Watching,
            ImageUrl = imageUrl
        };

        return
        [
            Desktop("vscode", "Visual Studio Code", ["Code", "Code - Insiders", "VSCodium"], ParserMode.VsCodeLike, Icon("visual-studio-code.png")),
            Desktop("antigravity", "Antigravity", ["Antigravity"], ParserMode.VsCodeLike, AntigravityIconUrl),
            Desktop("cursor", "Cursor", ["Cursor"], ParserMode.VsCodeLike, CursorIconUrl),
            Desktop("windsurf", "Windsurf", ["Windsurf"], ParserMode.VsCodeLike, WindsurfIconUrl),
            Desktop("claude-desktop", "Claude", ["Claude"], ParserMode.ClaudeDesktop, Icon("claude-ai.png")),
            Desktop("codex-desktop", "Codex", ["Codex"], ParserMode.CodexDesktop, Icon("openai.png")),
            Desktop("blender", "Blender", ["blender"], ParserMode.Blender, BlenderIconUrl),
            Desktop("figma", "Figma", ["Figma"], ParserMode.Figma, FigmaIconUrl),
            Desktop("visualstudio", "Visual Studio", ["devenv"], ParserMode.VisualStudio, VisualStudioIconUrl),
            Desktop("jetbrains", "JetBrains IDE", ["idea64", "pycharm64", "webstorm64", "rider64", "clion64", "goland64"], ParserMode.JetBrains, JetBrainsIconUrl),
            Generic("unity", "Unity", ["Unity"], "{title}", "Unity Editor", UnityIconUrl),
            Generic("godot", "Godot", ["Godot", "Godot_v4"], "{title}", "Godot Engine", Icon("godot.png")),
            Generic("unreal-engine", "Unreal Engine", ["UnrealEditor", "UE4Editor"], "Unreal Engine", "{title}", UnrealEngineIconUrl),
            Generic("roblox", "Roblox", ["RobloxPlayerBeta", "RobloxStudioBeta"], "{app}", "Playing Roblox", RobloxIconUrl, ActivityKind.Playing),
            Generic("minecraft", "Minecraft", ["Minecraft", "Minecraft.Windows", "PrismLauncher", "ModrinthApp"], "{app}", "Playing Minecraft", MinecraftIconUrl, ActivityKind.Playing),
            Generic("valorant", "Valorant", ["VALORANT-Win64-Shipping", "VALORANT"], "{app}", "In a match", ValorantIconUrl, ActivityKind.Playing),
            Generic("epic-games", "Epic Games", ["EpicGamesLauncher"], "Epic Games", "Browsing Epic Games", EpicGamesIconUrl),
            Desktop("spotify-desktop", "Spotify", ["Spotify"], ParserMode.Spotify, Icon("spotify.png"), ActivityKind.Listening),
            Generic("obs-studio", "OBS Studio", ["obs64", "obs32"], "OBS Studio", "{title}", ObsStudioIconUrl),
            Generic("davinci-resolve", "DaVinci Resolve", ["Resolve"], "DaVinci Resolve", "{title}", DaVinciResolveIconUrl),
            Generic("photoshop", "Adobe Photoshop", ["Photoshop"], "Adobe Photoshop", "{title}", PhotoshopIconUrl),
            Generic("premiere-pro", "Adobe Premiere Pro", ["Adobe Premiere Pro"], "Adobe Premiere Pro", "{title}", PremiereProIconUrl),
            Generic("after-effects", "Adobe After Effects", ["AfterFX"], "Adobe After Effects", "{title}", AfterEffectsIconUrl),
            Generic("vlc", "VLC Media Player", ["vlc"], "VLC Media Player", "{title}", VlcIconUrl),
            Generic("obsidian", "Obsidian", ["Obsidian"], "{title}", "Obsidian", Icon("obsidian.png")),
            Generic("notion", "Notion", ["Notion"], "{title}", "Notion", Icon("notion.png")),
            Generic("fl-studio", "FL Studio", ["FL64", "FL"], "Making music", "FL Studio", Icon("fl-studio.png")),
            Cli("claude-code", "Claude Code", ["claude"], ["claude", "@anthropic-ai/claude-code"], Icon("claude-ai.png")),
            Cli("codex-cli", "Codex CLI", ["codex"], ["codex", "@openai/codex"], Icon("openai.png")),
            Cli("neovim", "Neovim", ["nvim"], ["nvim"], Icon("neovim.png"))
        ];
    }
}
