using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Presence.Core;

public class ConfigStore
{
    public const int CurrentConfigVersion = 2;
    public const string BuiltInDefaultClientId = "1576874609507049613";
    public const string IconBaseUrl = "https://cdn.jsdelivr.net/gh/homarr-labs/dashboard-icons/png/";

    public const string YouTubeSquareIconUrl = "https://img.icons8.com/color/512/youtube-play.png";
    private const string AntigravityIconUrl = "https://antigravity.google/apple-touch-icon.png";
    private const string CursorIconUrl = "https://avatars.githubusercontent.com/u/126759922?v=4";
    private const string WindsurfIconUrl = "https://avatars.githubusercontent.com/u/105672753?v=4";
    private const string BlenderIconUrl = "https://img.icons8.com/color/512/blender-3d.png";
    private const string FigmaIconUrl = "https://avatars.githubusercontent.com/u/5155369?v=4";
    private const string VisualStudioIconUrl = "https://img.icons8.com/color/512/visual-studio--v2.png";
    private const string JetBrainsIconUrl = "https://avatars.githubusercontent.com/u/878437?v=4";
    private const string UnityIconUrl = "https://img.icons8.com/ios-filled/512/ffffff/unity.png";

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
        ["Obsidian"] = Icon("obsidian.png"),
        ["Notion"] = Icon("notion.png"),
        ["FL Studio"] = Icon("fl-studio.png"),
        ["GitHub"] = Icon("github.png"),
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
            config.Apps ??= new List<AppRule>();
            config.PollIntervalMs = Math.Clamp(config.PollIntervalMs, 1000, 15000);
            config.WindowOpacity = config.WindowOpacity <= 0 ? 1.0 : Math.Clamp(config.WindowOpacity, 0.70, 1.0);

            var modified = false;
            if (string.IsNullOrWhiteSpace(config.DefaultClientId))
            {
                config.DefaultClientId = BuiltInDefaultClientId;
                modified = true;
            }

            if (config.ConfigVersion < CurrentConfigVersion)
            {
                MigrateToV2(config);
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
        StartWithWindows = false,
        MinimizeToTray = true,
        KeepLastWhenIdleOrDiscord = true,
        DarkTheme = true,
        WindowOpacity = 1.0,
        Browser = new BrowserSettings
        {
            Enabled = false,
            ShowVideoTitles = true,
            ShowPageTitles = false,
            ClientId = string.Empty
        },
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

        config.ConfigVersion = CurrentConfigVersion;
    }

    public static List<AppRule> CreateDefaultRules() =>
    [
        new AppRule
        {
            Id = "vscode",
            Name = "Visual Studio Code",
            Category = AppCategory.Desktop,
            Enabled = true,
            ProcessNames = ["Code", "Code - Insiders", "VSCodium"],
            Parser = ParserMode.VsCodeLike,
            ActivityType = ActivityKind.Watching,
            ImageUrl = Icon("visual-studio-code.png"),
            ShowFileName = true
        },
        new AppRule
        {
            Id = "antigravity",
            Name = "Antigravity",
            Category = AppCategory.Desktop,
            Enabled = true,
            ProcessNames = ["Antigravity"],
            Parser = ParserMode.VsCodeLike,
            ActivityType = ActivityKind.Watching,
            ImageUrl = AntigravityIconUrl,
            ShowFileName = true
        },
        new AppRule
        {
            Id = "cursor",
            Name = "Cursor",
            Category = AppCategory.Desktop,
            Enabled = true,
            ProcessNames = ["Cursor"],
            Parser = ParserMode.VsCodeLike,
            ActivityType = ActivityKind.Watching,
            ImageUrl = CursorIconUrl,
            ShowFileName = true
        },
        new AppRule
        {
            Id = "windsurf",
            Name = "Windsurf",
            Category = AppCategory.Desktop,
            Enabled = true,
            ProcessNames = ["Windsurf"],
            Parser = ParserMode.VsCodeLike,
            ActivityType = ActivityKind.Watching,
            ImageUrl = WindsurfIconUrl,
            ShowFileName = true
        },
        new AppRule
        {
            Id = "claude-desktop",
            Name = "Claude",
            Category = AppCategory.Desktop,
            Enabled = true,
            ProcessNames = ["Claude"],
            Parser = ParserMode.ClaudeDesktop,
            ActivityType = ActivityKind.Watching,
            ImageUrl = Icon("claude-ai.png")
        },
        new AppRule
        {
            Id = "codex-desktop",
            Name = "Codex",
            Category = AppCategory.Desktop,
            Enabled = true,
            ProcessNames = ["Codex"],
            Parser = ParserMode.CodexDesktop,
            ActivityType = ActivityKind.Watching,
            ImageUrl = Icon("openai.png")
        },
        new AppRule
        {
            Id = "blender",
            Name = "Blender",
            Category = AppCategory.Desktop,
            Enabled = true,
            ProcessNames = ["blender"],
            Parser = ParserMode.Blender,
            ActivityType = ActivityKind.Watching,
            ImageUrl = BlenderIconUrl
        },
        new AppRule
        {
            Id = "figma",
            Name = "Figma",
            Category = AppCategory.Desktop,
            Enabled = true,
            ProcessNames = ["Figma"],
            Parser = ParserMode.Figma,
            ActivityType = ActivityKind.Watching,
            ImageUrl = FigmaIconUrl
        },
        new AppRule
        {
            Id = "visualstudio",
            Name = "Visual Studio",
            Category = AppCategory.Desktop,
            Enabled = true,
            ProcessNames = ["devenv"],
            Parser = ParserMode.VisualStudio,
            ActivityType = ActivityKind.Watching,
            ImageUrl = VisualStudioIconUrl
        },
        new AppRule
        {
            Id = "jetbrains",
            Name = "JetBrains IDE",
            Category = AppCategory.Desktop,
            Enabled = true,
            ProcessNames = ["idea64", "pycharm64", "webstorm64", "rider64", "clion64", "goland64"],
            Parser = ParserMode.JetBrains,
            ActivityType = ActivityKind.Watching,
            ImageUrl = JetBrainsIconUrl,
            ShowFileName = true
        },
        new AppRule
        {
            Id = "unity",
            Name = "Unity",
            Category = AppCategory.Desktop,
            Enabled = true,
            ProcessNames = ["Unity"],
            Parser = ParserMode.Generic,
            ActivityType = ActivityKind.Watching,
            DetailsTemplate = "{title}",
            StateTemplate = "Unity Editor",
            ImageUrl = UnityIconUrl
        },
        new AppRule
        {
            Id = "godot",
            Name = "Godot",
            Category = AppCategory.Desktop,
            Enabled = true,
            ProcessNames = ["Godot", "Godot_v4"],
            Parser = ParserMode.Generic,
            ActivityType = ActivityKind.Watching,
            DetailsTemplate = "{title}",
            StateTemplate = "Godot Engine",
            ImageUrl = Icon("godot.png")
        },
        new AppRule
        {
            Id = "obsidian",
            Name = "Obsidian",
            Category = AppCategory.Desktop,
            Enabled = true,
            ProcessNames = ["Obsidian"],
            Parser = ParserMode.Generic,
            ActivityType = ActivityKind.Watching,
            DetailsTemplate = "{title}",
            StateTemplate = "Obsidian",
            ImageUrl = Icon("obsidian.png")
        },
        new AppRule
        {
            Id = "notion",
            Name = "Notion",
            Category = AppCategory.Desktop,
            Enabled = true,
            ProcessNames = ["Notion"],
            Parser = ParserMode.Generic,
            ActivityType = ActivityKind.Watching,
            DetailsTemplate = "{title}",
            StateTemplate = "Notion",
            ImageUrl = Icon("notion.png")
        },
        new AppRule
        {
            Id = "fl-studio",
            Name = "FL Studio",
            Category = AppCategory.Desktop,
            Enabled = true,
            ProcessNames = ["FL64", "FL"],
            Parser = ParserMode.Generic,
            ActivityType = ActivityKind.Watching,
            DetailsTemplate = "Making music",
            StateTemplate = "FL Studio",
            ImageUrl = Icon("fl-studio.png")
        },
        new AppRule
        {
            Id = "claude-code",
            Name = "Claude Code",
            Category = AppCategory.Cli,
            Enabled = true,
            ProcessNames = ["claude"],
            CommandKeywords = ["claude", "@anthropic-ai/claude-code"],
            Parser = ParserMode.CliCwd,
            ActivityType = ActivityKind.Watching,
            ImageUrl = Icon("claude-ai.png")
        },
        new AppRule
        {
            Id = "codex-cli",
            Name = "Codex CLI",
            Category = AppCategory.Cli,
            Enabled = true,
            ProcessNames = ["codex"],
            CommandKeywords = ["codex", "@openai/codex"],
            Parser = ParserMode.CliCwd,
            ActivityType = ActivityKind.Watching,
            ImageUrl = Icon("openai.png")
        },
        new AppRule
        {
            Id = "neovim",
            Name = "Neovim",
            Category = AppCategory.Cli,
            Enabled = true,
            ProcessNames = ["nvim"],
            CommandKeywords = ["nvim"],
            Parser = ParserMode.CliCwd,
            ActivityType = ActivityKind.Watching,
            ImageUrl = Icon("neovim.png")
        }
    ];
}
