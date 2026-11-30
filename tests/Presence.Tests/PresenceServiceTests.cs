using Presence.Core;
using Xunit;

namespace Presence.Tests;

public class PresenceServiceTests
{
    private sealed class FakeDiscordIpcClient : IDiscordIpcClient
    {
        public bool IsConnected { get; set; } = true;
        public bool ServerAlive { get; set; } = true;
        public int RefreshCount { get; private set; }
        public List<(DetectedActivity Activity, long StartUnix)> SentActivities { get; } = new();
        public int ClearCount { get; private set; }

        public Task<bool> RefreshConnectionStateAsync(CancellationToken ct)
        {
            RefreshCount++;
            if (!ServerAlive)
            {
                IsConnected = false;
            }

            return Task.FromResult(IsConnected);
        }

        public Task<(bool Ok, string StatusMessage)> SetActivityAsync(DetectedActivity activity, long startUnixSeconds, CancellationToken ct)
        {
            if (!ServerAlive)
            {
                IsConnected = false;
                return Task.FromResult((false, "Waiting for Discord"));
            }

            IsConnected = true;
            SentActivities.Add((activity, startUnixSeconds));
            return Task.FromResult((true, "Connected"));
        }

        public Task ClearActivityAsync(CancellationToken ct)
        {
            ClearCount++;
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeWindowEnvironment : IWindowEnvironment
    {
        public ForegroundWindowInfo? Foreground { get; set; }
        public List<ForegroundWindowInfo> VisibleWindows { get; } = new();
        public HashSet<nint> IncognitoHwnds { get; } = new();
        public Dictionary<int, ProcessInspector.CliMatch> CliMatchesByTerminalPid { get; } = new();
        public BrowserMediaInfo? BrowserMedia { get; set; }

        public ForegroundWindowInfo? GetForegroundWindowInfo() => Foreground;

        public IReadOnlyList<ForegroundWindowInfo> GetVisibleTopLevelWindows() => VisibleWindows;

        public bool IsBrowserProcess(string processName) => IncognitoDetector.IsBrowserProcess(processName);

        public bool IsIncognito(ForegroundWindowInfo window) =>
            IncognitoHwnds.Contains(window.Hwnd) || IncognitoDetector.IsPrivateTitle(window.Title);

        public Task<BrowserMediaInfo?> TryGetBrowserMediaAsync(string processName) =>
            Task.FromResult(BrowserMedia);

        public bool IsTerminalProcess(string processName) => ProcessInspector.IsTerminalProcess(processName);

        public ProcessInspector.CliMatch? FindActiveCliTool(
            int terminalPid,
            string terminalTitle,
            IReadOnlyList<AppRule> enabledCliRules)
        {
            if (!CliMatchesByTerminalPid.TryGetValue(terminalPid, out var match))
            {
                return null;
            }

            return enabledCliRules.Any(r => string.Equals(r.Id, match.Rule.Id, StringComparison.OrdinalIgnoreCase))
                ? match
                : null;
        }
    }

    private static ForegroundWindowInfo Win(nint hwnd, int pid, string proc, string title) =>
        new(hwnd, pid, proc, string.Empty, title);

    private static AppConfig CreateTestConfig() => ConfigStore.CreateDefaultConfig();

    [Fact]
    public async Task SwitchingToDiscord_ContinuesShowingLastUsedEnabledApp()
    {
        var cfg = CreateTestConfig();
        var ipc = new FakeDiscordIpcClient();
        var env = new FakeWindowEnvironment();
        var service = new PresenceService(cfg, ipc, env);

        var vscode = Win(101, 1001, "Code", "App.cs - RepoA - Visual Studio Code");
        var blender = Win(102, 1002, "blender", "Blender* [C:\\art\\scene.blend]");
        var discord = Win(103, 1003, "Discord", "Discord");

        env.VisibleWindows.AddRange([discord, blender, vscode]);
        env.Foreground = vscode;
        await service.TickOnceAsync();
        Assert.Equal("vscode", service.CurrentSnapshot.Activity?.RuleId);

        env.Foreground = blender;
        await service.TickOnceAsync();
        Assert.Equal("blender", service.CurrentSnapshot.Activity?.RuleId);

        env.Foreground = discord;
        await service.TickOnceAsync();
        Assert.Equal("blender", service.CurrentSnapshot.Activity?.RuleId);
        Assert.Equal(DiscordConnectionState.Connected, service.CurrentSnapshot.ConnectionState);
    }

    [Fact]
    public async Task DisabledApp_IsExcludedBeforeComparingRecency()
    {
        var cfg = CreateTestConfig();
        cfg.Apps.First(r => r.Id == "blender").Enabled = false;

        var ipc = new FakeDiscordIpcClient();
        var env = new FakeWindowEnvironment();
        var service = new PresenceService(cfg, ipc, env);

        var vscode = Win(101, 1001, "Code", "App.cs - RepoA - Visual Studio Code");
        var blender = Win(102, 1002, "blender", "Blender* [C:\\art\\scene.blend]");
        var discord = Win(103, 1003, "Discord", "Discord");

        env.VisibleWindows.AddRange([discord, blender, vscode]);

        env.Foreground = vscode;
        await service.TickOnceAsync();
        Assert.Equal("vscode", service.CurrentSnapshot.Activity?.RuleId);

        env.Foreground = blender;
        await service.TickOnceAsync();
        Assert.Equal("vscode", service.CurrentSnapshot.Activity?.RuleId);

        env.Foreground = discord;
        await service.TickOnceAsync();
        Assert.Equal("vscode", service.CurrentSnapshot.Activity?.RuleId);
    }

    [Fact]
    public async Task DisabledBrowser_IsExcludedBeforeComparing_EnabledBrowserWinsWhenMostRecent()
    {
        var cfg = CreateTestConfig();
        cfg.Browser.Enabled = false;

        var ipc = new FakeDiscordIpcClient();
        var env = new FakeWindowEnvironment();
        var service = new PresenceService(cfg, ipc, env);

        var vscode = Win(101, 1001, "Code", "App.cs - RepoA - Visual Studio Code");
        var chrome = Win(102, 1002, "chrome", "Synth Tutorial - YouTube - Google Chrome");
        var discord = Win(103, 1003, "Discord", "Discord");

        env.VisibleWindows.AddRange([discord, chrome, vscode]);

        env.Foreground = vscode;
        await service.TickOnceAsync();

        env.Foreground = chrome;
        await service.TickOnceAsync();
        Assert.Equal("vscode", service.CurrentSnapshot.Activity?.RuleId);

        cfg.Browser.Enabled = true;
        service.ReloadConfig(cfg);
        env.Foreground = chrome;
        await service.TickOnceAsync();
        Assert.Equal("browser", service.CurrentSnapshot.Activity?.RuleId);
        Assert.Equal("YouTube", service.CurrentSnapshot.Activity?.AppName);

        env.Foreground = discord;
        await service.TickOnceAsync();
        Assert.Equal("browser", service.CurrentSnapshot.Activity?.RuleId);
        Assert.Equal("YouTube", service.CurrentSnapshot.Activity?.AppName);
    }

    [Fact]
    public async Task ClosingLastUsedApp_FallsBackToPreviousEnabledApp()
    {
        var cfg = CreateTestConfig();
        var ipc = new FakeDiscordIpcClient();
        var env = new FakeWindowEnvironment();
        var service = new PresenceService(cfg, ipc, env);

        var vscode = Win(101, 1001, "Code", "App.cs - RepoA - Visual Studio Code");
        var figma = Win(102, 1002, "Figma", "Wireframe – Figma");
        var discord = Win(103, 1003, "Discord", "Discord");

        env.VisibleWindows.AddRange([discord, figma, vscode]);

        env.Foreground = vscode;
        await service.TickOnceAsync();

        env.Foreground = figma;
        await service.TickOnceAsync();
        Assert.Equal("figma", service.CurrentSnapshot.Activity?.RuleId);

        env.Foreground = discord;
        await service.TickOnceAsync();
        Assert.Equal("figma", service.CurrentSnapshot.Activity?.RuleId);

        env.VisibleWindows.Remove(figma);
        await service.TickOnceAsync();
        Assert.Equal("vscode", service.CurrentSnapshot.Activity?.RuleId);
    }

    [Fact]
    public async Task RapidFocusSwitchBetweenTicks_UsesRecordedFocusHistory()
    {
        var cfg = CreateTestConfig();
        var ipc = new FakeDiscordIpcClient();
        var env = new FakeWindowEnvironment();
        var service = new PresenceService(cfg, ipc, env);

        var vscode = Win(101, 1001, "Code", "App.cs - RepoA - Visual Studio Code");
        var blender = Win(102, 1002, "blender", "Blender* [C:\\art\\scene.blend]");
        var discord = Win(103, 1003, "Discord", "Discord");

        env.VisibleWindows.AddRange([discord, vscode, blender]);

        env.Foreground = vscode;
        await service.TickOnceAsync();

        service.RecordForegroundFocus(blender.Hwnd);
        service.RecordForegroundFocus(discord.Hwnd);
        env.Foreground = discord;

        await service.TickOnceAsync();
        Assert.Equal("blender", service.CurrentSnapshot.Activity?.RuleId);
    }

    [Fact]
    public async Task ColdStartOnDiscord_SelectsTopZOrderEnabledBackgroundApp()
    {
        var cfg = CreateTestConfig();
        cfg.Apps.First(r => r.Id == "blender").Enabled = false;

        var ipc = new FakeDiscordIpcClient();
        var env = new FakeWindowEnvironment();
        var service = new PresenceService(cfg, ipc, env);

        var discord = Win(100, 1000, "Discord", "Discord");
        var disabledBlender = Win(101, 1001, "blender", "Blender* [C:\\art\\scene.blend]");
        var figma = Win(102, 1002, "Figma", "Landing – Figma");
        var vscode = Win(103, 1003, "Code", "Program.cs - Repo - Visual Studio Code");

        env.VisibleWindows.AddRange([discord, disabledBlender, figma, vscode]);
        env.Foreground = discord;

        await service.TickOnceAsync();
        Assert.Equal("figma", service.CurrentSnapshot.Activity?.RuleId);
    }

    [Fact]
    public async Task ReopeningDiscordWhileAppInBackground_ReconnectsAndResendsActivityAndPostConnectConfirmation()
    {
        var now = new DateTimeOffset(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);
        var cfg = CreateTestConfig();
        var ipc = new FakeDiscordIpcClient { IsConnected = false, ServerAlive = false };
        var env = new FakeWindowEnvironment();
        var service = new PresenceService(cfg, ipc, env, () => now);

        var vscode = Win(101, 1001, "Code", "App.cs - RepoA - Visual Studio Code");
        var discord = Win(102, 1002, "Discord", "Discord");
        env.VisibleWindows.AddRange([discord, vscode]);
        env.Foreground = vscode;

        await service.TickOnceAsync();
        Assert.Equal(DiscordConnectionState.Disconnected, service.CurrentSnapshot.ConnectionState);
        Assert.Empty(ipc.SentActivities);

        now = now.AddSeconds(2);
        env.Foreground = discord;
        ipc.ServerAlive = true;

        await service.TickOnceAsync();
        Assert.Equal(DiscordConnectionState.Connected, service.CurrentSnapshot.ConnectionState);
        Assert.Single(ipc.SentActivities);
        Assert.Equal("vscode", ipc.SentActivities[0].Activity.RuleId);

        now = now.AddSeconds(2);
        ipc.ServerAlive = false;
        await service.TickOnceAsync();
        Assert.Equal(DiscordConnectionState.Disconnected, service.CurrentSnapshot.ConnectionState);
        Assert.False(ipc.IsConnected);

        now = now.AddSeconds(3);
        ipc.ServerAlive = true;
        await service.TickOnceAsync();
        Assert.Equal(DiscordConnectionState.Connected, service.CurrentSnapshot.ConnectionState);
        Assert.Equal(2, ipc.SentActivities.Count);
        Assert.Equal(ipc.SentActivities[0].StartUnix, ipc.SentActivities[1].StartUnix);

        now = now.AddSeconds(4);
        await service.TickOnceAsync();
        Assert.Equal(2, ipc.SentActivities.Count);

        now = now.AddSeconds(5);
        await service.TickOnceAsync();
        Assert.Equal(3, ipc.SentActivities.Count);
    }

    [Fact]
    public async Task DisablingActiveApp_FallsBackAndClearsDiscordWhenNoEnabledAppsRemain()
    {
        var cfg = CreateTestConfig();
        var ipc = new FakeDiscordIpcClient();
        var env = new FakeWindowEnvironment();
        var service = new PresenceService(cfg, ipc, env);

        var vscode = Win(101, 1001, "Code", "App.cs - RepoA - Visual Studio Code");
        var figma = Win(102, 1002, "Figma", "Mockup – Figma");
        var discord = Win(103, 1003, "Discord", "Discord");

        env.VisibleWindows.AddRange([discord, figma, vscode]);
        env.Foreground = vscode;
        await service.TickOnceAsync();
        env.Foreground = figma;
        await service.TickOnceAsync();
        env.Foreground = discord;
        await service.TickOnceAsync();
        Assert.Equal("figma", service.CurrentSnapshot.Activity?.RuleId);

        cfg.Apps.First(r => r.Id == "figma").Enabled = false;
        service.ReloadConfig(cfg);
        await service.TickOnceAsync();
        Assert.Equal("vscode", service.CurrentSnapshot.Activity?.RuleId);
        Assert.Equal(0, ipc.ClearCount);

        cfg.Apps.First(r => r.Id == "vscode").Enabled = false;
        service.ReloadConfig(cfg);
        await service.TickOnceAsync();
        Assert.Null(service.CurrentSnapshot.Activity);
        Assert.Equal(1, ipc.ClearCount);
    }

    [Fact]
    public async Task IncognitoForegroundHidesPresence_WhileBackgroundIncognitoIsSkipped()
    {
        var cfg = CreateTestConfig();
        cfg.Browser.Enabled = true;

        var ipc = new FakeDiscordIpcClient();
        var env = new FakeWindowEnvironment();
        var service = new PresenceService(cfg, ipc, env);

        var vscode = Win(101, 1001, "Code", "App.cs - RepoA - Visual Studio Code");
        var incognitoChrome = Win(102, 1002, "chrome", "New Tab - Google Chrome (Incognito)");
        var discord = Win(103, 1003, "Discord", "Discord");

        env.IncognitoHwnds.Add(incognitoChrome.Hwnd);
        env.VisibleWindows.AddRange([discord, incognitoChrome, vscode]);

        env.Foreground = vscode;
        await service.TickOnceAsync();
        Assert.Equal("vscode", service.CurrentSnapshot.Activity?.RuleId);

        env.Foreground = incognitoChrome;
        await service.TickOnceAsync();
        Assert.True(service.CurrentSnapshot.IsIncognitoHidden);
        Assert.Null(service.CurrentSnapshot.Activity);
        Assert.Equal(1, ipc.ClearCount);

        env.Foreground = discord;
        await service.TickOnceAsync();
        Assert.False(service.CurrentSnapshot.IsIncognitoHidden);
        Assert.Equal("vscode", service.CurrentSnapshot.Activity?.RuleId);

        cfg.Browser.Enabled = false;
        service.ReloadConfig(cfg);
        env.Foreground = incognitoChrome;
        await service.TickOnceAsync();
        Assert.False(service.CurrentSnapshot.IsIncognitoHidden);
        Assert.Equal("vscode", service.CurrentSnapshot.Activity?.RuleId);
    }

    [Fact]
    public async Task KeepLastDisabled_ClearsStatusWhenSwitchingToDiscord()
    {
        var cfg = CreateTestConfig();
        cfg.KeepLastWhenIdleOrDiscord = false;

        var ipc = new FakeDiscordIpcClient();
        var env = new FakeWindowEnvironment();
        var service = new PresenceService(cfg, ipc, env);

        var vscode = Win(101, 1001, "Code", "App.cs - RepoA - Visual Studio Code");
        var discord = Win(102, 1002, "Discord", "Discord");
        env.VisibleWindows.AddRange([discord, vscode]);

        env.Foreground = vscode;
        await service.TickOnceAsync();
        Assert.Equal("vscode", service.CurrentSnapshot.Activity?.RuleId);

        env.Foreground = discord;
        await service.TickOnceAsync();
        Assert.Null(service.CurrentSnapshot.Activity);
        Assert.Equal(1, ipc.ClearCount);
    }

    [Fact]
    public async Task EnabledCliInBackgroundTerminal_ContinuesShowingOnDiscord_AndFallsBackWhenDisabled()
    {
        var cfg = CreateTestConfig();
        var claudeCodeRule = cfg.Apps.First(r => r.Id == "claude-code");

        var ipc = new FakeDiscordIpcClient();
        var env = new FakeWindowEnvironment();
        var service = new PresenceService(cfg, ipc, env);

        var vscode = Win(101, 1001, "Code", "App.cs - RepoA - Visual Studio Code");
        var terminal = Win(102, 2002, "WindowsTerminal", "Claude Code");
        var discord = Win(103, 1003, "Discord", "Discord");

        env.CliMatchesByTerminalPid[terminal.Pid] = new ProcessInspector.CliMatch(claudeCodeRule, 9001, "my-repo", "claude");
        env.VisibleWindows.AddRange([discord, terminal, vscode]);

        env.Foreground = vscode;
        await service.TickOnceAsync();
        env.Foreground = terminal;
        await service.TickOnceAsync();
        Assert.Equal("claude-code", service.CurrentSnapshot.Activity?.RuleId);

        env.Foreground = discord;
        await service.TickOnceAsync();
        Assert.Equal("claude-code", service.CurrentSnapshot.Activity?.RuleId);

        claudeCodeRule.Enabled = false;
        service.ReloadConfig(cfg);
        await service.TickOnceAsync();
        Assert.Equal("vscode", service.CurrentSnapshot.Activity?.RuleId);
    }
}
