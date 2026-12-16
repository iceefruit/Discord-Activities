using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Text.Json;

namespace Presence.Core;

internal interface IWindowEnvironment
{
    ForegroundWindowInfo? GetForegroundWindowInfo();
    ForegroundWindowInfo? TryGetVisibleWindowInfo(nint hwnd, int expectedPid = 0);
    IReadOnlyList<ForegroundWindowInfo> GetVisibleTopLevelWindows();
    bool IsBrowserProcess(string processName);
    bool IsIncognito(ForegroundWindowInfo window);
    string? TryGetBrowserUrl(ForegroundWindowInfo window);
    Task<BrowserMediaInfo?> TryGetBrowserMediaAsync(string processName, string? windowTitleHint = null);
    bool IsTerminalProcess(string processName);
    ProcessInspector.CliMatch? FindActiveCliTool(int terminalPid, string terminalTitle, IReadOnlyList<AppRule> enabledCliRules);
    uint GetSteamRunningAppId();
}

internal sealed class SystemWindowEnvironment : IWindowEnvironment
{
    public ForegroundWindowInfo? GetForegroundWindowInfo() =>
        WindowWatcher.GetForegroundWindowInfo();

    public ForegroundWindowInfo? TryGetVisibleWindowInfo(nint hwnd, int expectedPid = 0) =>
        WindowWatcher.TryGetVisibleWindowInfo(hwnd, expectedPid);

    public IReadOnlyList<ForegroundWindowInfo> GetVisibleTopLevelWindows() =>
        WindowWatcher.GetVisibleTopLevelWindows();

    public bool IsBrowserProcess(string processName) =>
        IncognitoDetector.IsBrowserProcess(processName);

    public bool IsIncognito(ForegroundWindowInfo window) =>
        IncognitoDetector.IsIncognito(window.Hwnd, window.ProcessName, window.Title);

    public string? TryGetBrowserUrl(ForegroundWindowInfo window) =>
        BrowserUrlReader.TryGetActiveTabUrl(window.Hwnd, window.ProcessName, window.Title);

    public Task<BrowserMediaInfo?> TryGetBrowserMediaAsync(string processName, string? windowTitleHint = null) =>
        MediaSessionReader.TryGetBrowserMediaAsync(processName, windowTitleHint);

    public bool IsTerminalProcess(string processName) =>
        ProcessInspector.IsTerminalProcess(processName);

    public ProcessInspector.CliMatch? FindActiveCliTool(
        int terminalPid,
        string terminalTitle,
        IReadOnlyList<AppRule> enabledCliRules) =>
        ProcessInspector.FindActiveCliTool(terminalPid, terminalTitle, enabledCliRules);

    public uint GetSteamRunningAppId() =>
        SteamLibraryService.ReadRunningAppIdFromRegistry();
}

public sealed record PresenceSnapshot(
    DetectedActivity? Activity,
    DiscordConnectionState ConnectionState,
    string StatusText,
    bool IsPaused,
    bool IsIncognitoHidden,
    DateTimeOffset SessionStartUtc,
    bool IsBrowserExtensionConnected = false);

public sealed class PresenceService : IAsyncDisposable
{
    private static readonly TimeSpan PostConnectRefreshDelay = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan PeriodicRefreshInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LiveStateWriteInterval = TimeSpan.FromSeconds(2);
    private static readonly JsonSerializerOptions LiveStateJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly string[] SearchHostMarkers =
    [
        "google.",
        "bing.",
        "duckduckgo.",
        "youtube.",
        "github.",
        "perplexity.",
        "reddit."
    ];

    private static readonly string[] SearchQueryParamNames =
    [
        "q",
        "search_query",
        "query",
        "p"
    ];

    private static readonly HashSet<string> IgnoredProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Discord",
        "DiscordPTB",
        "DiscordCanary",
        "DiscordDevelopment",
        "Vesktop",
        "Equibop",
        "ArmCord",
        "Legcord",
        "Presence",
        "ShellExperienceHost",
        "SearchHost",
        "StartMenuExperienceHost",
        "LockApp",
        "ScreenClippingHost",
        "SystemSettings",
        "Taskmgr"
    };

    private readonly IDiscordIpcClient _ipc;
    private readonly IWindowEnvironment _env;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly object _configLock = new();
    private readonly object _overrideLock = new();
    private readonly object _liveStateFileLock = new();
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private readonly ConcurrentDictionary<nint, long> _focusOrderByHwnd = new();
    private readonly BrowserBridgeServer? _bridge;
    private readonly bool _ownsRuntimeHooks;

    private AppConfig _config;
    private SwitchableApp? _pinnedTarget;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    private long _focusSequence;
    private nint _lastRecordedForegroundHwnd;
    private DetectedActivity? _lastActivity;
    private string _sessionKey = string.Empty;
    private DateTimeOffset _sessionStartUtc;
    private string _lastSentFingerprint = string.Empty;
    private long _lastSentStartUnix;
    private long? _lastSentEndUnix;
    private bool _hasActiveDiscordPresence;
    private DateTimeOffset _lastSentUtc = DateTimeOffset.MinValue;
    private DateTimeOffset? _pendingPostConnectRefreshUtc;
    private bool _paused;
    private DateTimeOffset _lastLiveStateWriteUtc = DateTimeOffset.MinValue;
    private string _lastLiveStateStatusKey = string.Empty;

    public event Action<PresenceSnapshot>? SnapshotChanged;

    public SteamLibraryService SteamLibrary { get; }

    public PresenceSnapshot CurrentSnapshot { get; private set; }

    public SwitchableApp? PinnedTarget
    {
        get
        {
            lock (_overrideLock)
            {
                return _pinnedTarget;
            }
        }
    }

    public PresenceService(AppConfig initialConfig)
        : this(initialConfig, new DiscordIpcClient(), new SystemWindowEnvironment(), null, enableRuntimeHooks: true)
    {
    }

    internal PresenceService(
        AppConfig initialConfig,
        IDiscordIpcClient ipc,
        IWindowEnvironment env,
        Func<DateTimeOffset>? utcNow = null,
        BrowserBridgeServer? bridge = null,
        bool enableRuntimeHooks = false)
    {
        _config = CloneConfig(initialConfig);
        _ipc = ipc ?? throw new ArgumentNullException(nameof(ipc));
        _env = env ?? throw new ArgumentNullException(nameof(env));
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _ownsRuntimeHooks = enableRuntimeHooks;
        _bridge = bridge ?? (enableRuntimeHooks ? new BrowserBridgeServer() : null);
        if (_bridge is not null)
        {
            _bridge.StateProvider = BuildLocalStatePayload;
        }
        SteamLibrary = new SteamLibraryService();
        _sessionStartUtc = _utcNow();

        CurrentSnapshot = new PresenceSnapshot(
            null,
            DiscordConnectionState.NoClientId,
            "Starting",
            false,
            false,
            _sessionStartUtc,
            IsExtensionConnected());
    }

    public void Start()
    {
        if (_loopTask is not null)
        {
            return;
        }

        if (_bridge is not null)
        {
            _bridge.StateUpdated += WakeLoop;
            _bridge.Start();
        }

        if (_ownsRuntimeHooks)
        {
            MediaSessionReader.MediaStateChanged += WakeLoop;
            MediaSessionReader.StartMonitoring();
            _ = SteamLibrary.RefreshAsync(GetConfigSnapshot().Steam);
        }

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    private bool IsExtensionConnected() => _bridge?.IsExtensionConnected ?? false;

    public void RecordForegroundFocus(nint hwnd)
    {
        if (hwnd == 0)
        {
            return;
        }

        var seq = Interlocked.Increment(ref _focusSequence);
        _focusOrderByHwnd[hwnd] = seq;
        _lastRecordedForegroundHwnd = hwnd;

        if (_focusOrderByHwnd.Count > 256)
        {
            var excess = _focusOrderByHwnd.Count - 128;
            foreach (var stale in _focusOrderByHwnd.OrderBy(kv => kv.Value).Take(excess))
            {
                _focusOrderByHwnd.TryRemove(stale.Key, out _);
            }
        }

        WakeLoop();
    }

    public void ReloadConfig(AppConfig config)
    {
        bool shouldRescanSteam;
        SteamSettings nextSteam;
        lock (_configLock)
        {
            var prevSteam = _config.Steam;
            _config = CloneConfig(config);
            nextSteam = _config.Steam;
            shouldRescanSteam = prevSteam.IncludeLuaTools != nextSteam.IncludeLuaTools ||
                                !string.Equals(prevSteam.CustomSteamPath, nextSteam.CustomSteamPath, StringComparison.OrdinalIgnoreCase);
        }

        if (shouldRescanSteam && _ownsRuntimeHooks)
        {
            _ = SteamLibrary.RefreshAsync(nextSteam);
        }

        _lastSentFingerprint = string.Empty;
        WakeLoop();
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        if (paused)
        {
            _lastSentFingerprint = string.Empty;
            _lastActivity = null;
            _pendingPostConnectRefreshUtc = null;
        }

        WakeLoop();
    }

    public void SetPinnedTarget(SwitchableApp? target)
    {
        lock (_overrideLock)
        {
            _pinnedTarget = target;
        }

        _lastSentFingerprint = string.Empty;
        WakeLoop();
    }

    public IReadOnlyList<SwitchableApp> GetOpenSwitchableApps()
    {
        var cfg = GetConfigSnapshot();
        var visibleWindows = _env.GetVisibleTopLevelWindows();
        if (visibleWindows.Count == 0)
        {
            return Array.Empty<SwitchableApp>();
        }

        var enabledCliRules = cfg.Apps
            .Where(a => a.Enabled && a.Category == AppCategory.Cli)
            .ToList();

        var rawCandidates = new List<(SwitchableApp Item, string SuffixHint)>();
        var addedSteamAppIds = new HashSet<uint>();

        if (cfg.Steam.Enabled)
        {
            var runningSteam = TryDetectRunningSteamGame(cfg, visibleWindows);
            if (runningSteam is { } activeGame && addedSteamAppIds.Add(activeGame.Game.AppId))
            {
                var steamItem = new SwitchableApp(
                    Key: $"steam:{activeGame.Game.AppId}",
                    DisplayName: activeGame.Game.Name,
                    AppName: activeGame.Game.Name,
                    Hwnd: activeGame.Hwnd,
                    WindowPid: activeGame.Pid,
                    RuleId: $"steam:{activeGame.Game.AppId}",
                    IsBrowser: false,
                    IsCli: false,
                    CliPid: 0,
                    IsSteam: true,
                    SteamAppId: activeGame.Game.AppId);
                rawCandidates.Add((steamItem, "Steam"));
            }
        }

        foreach (var win in visibleWindows)
        {
            if (string.IsNullOrWhiteSpace(win.ProcessName) || IsSwitchExcludedWindow(win))
            {
                continue;
            }

            if (cfg.Steam.Enabled)
            {
                var steamMatch = SteamLibrary.TryMatchWindowToSteamGame(win);
                if (steamMatch is not null && !IsSteamAppHidden(steamMatch.AppId, cfg.Steam))
                {
                    if (steamMatch.AppId == 0 || addedSteamAppIds.Add(steamMatch.AppId))
                    {
                        var steamItem = new SwitchableApp(
                            Key: $"steam:{steamMatch.AppId}:{win.Hwnd}",
                            DisplayName: steamMatch.Name,
                            AppName: steamMatch.Name,
                            Hwnd: win.Hwnd,
                            WindowPid: win.Pid,
                            RuleId: $"steam:{steamMatch.AppId}",
                            IsBrowser: false,
                            IsCli: false,
                            CliPid: 0,
                            IsSteam: true,
                            SteamAppId: steamMatch.AppId);
                        rawCandidates.Add((steamItem, "Steam"));
                    }

                    continue;
                }
            }

            if (_env.IsBrowserProcess(win.ProcessName))
            {
                if (!cfg.Browser.Enabled || _env.IsIncognito(win))
                {
                    continue;
                }

                var tabContext = ResolveBrowserTabContext(win, cfg);
                if (tabContext is { IsIncognito: true })
                {
                    continue;
                }

                var browserAct = TitleParser.ParseBrowserActivity(win, cfg.Browser, cfg.DefaultClientId, tabContext?.Media, tabContext);
                var item = new SwitchableApp(
                    Key: $"browser:{win.Hwnd}",
                    DisplayName: browserAct.AppName,
                    AppName: browserAct.AppName,
                    Hwnd: win.Hwnd,
                    WindowPid: win.Pid,
                    RuleId: "browser",
                    IsBrowser: true,
                    IsCli: false);
                rawCandidates.Add((item, browserAct.Details));
                continue;
            }

            if (_env.IsTerminalProcess(win.ProcessName) && enabledCliRules.Count > 0)
            {
                var cliMatch = _env.FindActiveCliTool(win.Pid, win.Title, enabledCliRules);
                if (cliMatch is not null)
                {
                    var item = new SwitchableApp(
                        Key: $"cli:{win.Hwnd}:{cliMatch.Rule.Id}:{cliMatch.Pid}",
                        DisplayName: cliMatch.Rule.Name,
                        AppName: cliMatch.Rule.Name,
                        Hwnd: win.Hwnd,
                        WindowPid: win.Pid,
                        RuleId: cliMatch.Rule.Id,
                        IsBrowser: false,
                        IsCli: true,
                        CliPid: cliMatch.Pid);
                    var hint = !string.IsNullOrWhiteSpace(cliMatch.FolderName) ? cliMatch.FolderName : win.Title;
                    rawCandidates.Add((item, hint));
                    continue;
                }
            }

            var matchedRule = cfg.Apps.FirstOrDefault(r =>
                r.Enabled &&
                r.Category != AppCategory.Cli &&
                r.ProcessNames.Any(p => string.Equals(p, win.ProcessName, StringComparison.OrdinalIgnoreCase)));

            if (matchedRule is not null)
            {
                var ruleAct = TitleParser.ParseRuleActivity(matchedRule, win, cfg.DefaultClientId);
                var hint = !string.IsNullOrWhiteSpace(ruleAct.State) &&
                           !string.Equals(ruleAct.State, matchedRule.Name, StringComparison.OrdinalIgnoreCase) &&
                           !string.Equals(ruleAct.State, "Active", StringComparison.OrdinalIgnoreCase) &&
                           !string.Equals(ruleAct.State, "Idle", StringComparison.OrdinalIgnoreCase)
                    ? ruleAct.State
                    : !string.IsNullOrWhiteSpace(ruleAct.Details) &&
                      !string.Equals(ruleAct.Details, matchedRule.Name, StringComparison.OrdinalIgnoreCase)
                        ? ruleAct.Details
                        : win.Title;

                var item = new SwitchableApp(
                    Key: $"app:{win.Hwnd}:{matchedRule.Id}",
                    DisplayName: matchedRule.Name,
                    AppName: matchedRule.Name,
                    Hwnd: win.Hwnd,
                    WindowPid: win.Pid,
                    RuleId: matchedRule.Id,
                    IsBrowser: false,
                    IsCli: false);
                rawCandidates.Add((item, hint));
            }
        }

        if (rawCandidates.Count == 0)
        {
            return Array.Empty<SwitchableApp>();
        }

        var countsByName = rawCandidates
            .GroupBy(c => c.Item.AppName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var result = new List<SwitchableApp>(rawCandidates.Count);
        foreach (var (item, suffixHint) in rawCandidates)
        {
            var count = countsByName.GetValueOrDefault(item.AppName, 1);
            if (count <= 1)
            {
                result.Add(item);
                continue;
            }

            var shortHint = ShortenMenuSuffix(suffixHint);
            var display = string.IsNullOrEmpty(shortHint)
                ? $"{item.AppName} ({item.WindowPid})"
                : $"{item.AppName} - {shortHint}";

            result.Add(item with { DisplayName = display });
        }

        return result
            .OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.WindowPid)
            .ToList();
    }

    private void WakeLoop()
    {
        try
        {
            if (_wakeSignal.CurrentCount == 0)
            {
                _wakeSignal.Release();
            }
        }
        catch
        {
        }
    }

    internal async Task TickOnceAsync(CancellationToken ct = default)
    {
        await TickAsync(GetConfigSnapshot(), ct).ConfigureAwait(false);
    }

    private AppConfig GetConfigSnapshot()
    {
        lock (_configLock)
        {
            return _config;
        }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var cfg = GetConfigSnapshot();

            try
            {
                await TickAsync(cfg, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                PublishSnapshot(new PresenceSnapshot(
                    _lastActivity,
                    DiscordConnectionState.Error,
                    ex.Message,
                    _paused,
                    false,
                    _sessionStartUtc,
                    IsExtensionConnected()));
            }

            var delayMs = Math.Clamp(cfg.PollIntervalMs, 1000, 15000);
            try
            {
                var woken = await _wakeSignal.WaitAsync(delayMs, ct).ConfigureAwait(false);
                if (woken)
                {
                    await Task.Delay(180, ct).ConfigureAwait(false);
                    while (_wakeSignal.CurrentCount > 0)
                    {
                        _wakeSignal.Wait(0);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task TickAsync(AppConfig cfg, CancellationToken ct)
    {
        var now = _utcNow();

        if (_paused)
        {
            if (await _ipc.RefreshConnectionStateAsync(ct).ConfigureAwait(false))
            {
                await _ipc.ClearActivityAsync(ct).ConfigureAwait(false);
            }

            _hasActiveDiscordPresence = false;
            _lastSentFingerprint = string.Empty;
            _pendingPostConnectRefreshUtc = null;

            PublishSnapshot(new PresenceSnapshot(
                null,
                string.IsNullOrWhiteSpace(cfg.DefaultClientId) ? DiscordConnectionState.NoClientId : DiscordConnectionState.Disconnected,
                "Paused",
                true,
                false,
                now,
                IsExtensionConnected()));
            return;
        }

        var (activity, incognitoHidden) = await DetectCurrentActivityAsync(cfg).ConfigureAwait(false);

        if (incognitoHidden)
        {
            var hiddenState = await ClearPresenceAsync(cfg, ct).ConfigureAwait(false);
            PublishSnapshot(new PresenceSnapshot(null, hiddenState, "Hidden (Private browsing)", false, true, now, IsExtensionConnected()));
            return;
        }

        if (activity is null)
        {
            var idleState = await ClearPresenceAsync(cfg, ct).ConfigureAwait(false);
            var idleText = string.IsNullOrWhiteSpace(cfg.DefaultClientId)
                ? "Set Client ID in Settings"
                : "No supported app active";

            PublishSnapshot(new PresenceSnapshot(null, idleState, idleText, false, false, now, IsExtensionConnected()));
            return;
        }

        if (!string.Equals(_sessionKey, activity.SessionKey, StringComparison.Ordinal))
        {
            _sessionKey = activity.SessionKey;
            _sessionStartUtc = now;
        }

        _lastActivity = activity;

        if (string.IsNullOrWhiteSpace(activity.ClientId))
        {
            _lastSentFingerprint = string.Empty;
            _pendingPostConnectRefreshUtc = null;
            PublishSnapshot(new PresenceSnapshot(
                activity,
                DiscordConnectionState.NoClientId,
                "Set Client ID in Settings",
                false,
                false,
                _sessionStartUtc,
                IsExtensionConnected()));
            return;
        }

        var wasConnected = await _ipc.RefreshConnectionStateAsync(ct).ConfigureAwait(false);
        if (!wasConnected)
        {
            _hasActiveDiscordPresence = false;
            _lastSentFingerprint = string.Empty;
        }

        var hasTimestamps = !activity.SuppressTimestamps;
        var effectiveStartUnix = hasTimestamps
            ? activity.StartUnixOverride ?? _sessionStartUtc.ToUnixTimeSeconds()
            : 0;
        var effectiveEndUnix = hasTimestamps ? activity.EndUnixSeconds : null;
        var hasMediaRange = hasTimestamps && activity.StartUnixOverride.HasValue && activity.EndUnixSeconds.HasValue;
        var fingerprint = $"{activity.ClientId}|{(int)activity.Kind}|{activity.StatusDisplayType}|{activity.Details}|{activity.State}|{activity.LargeImage}|{activity.LargeText}|{activity.SmallImage}|{activity.SmallText}|{hasTimestamps}|{hasMediaRange}";

        var timestampDrifted = !hasTimestamps
            ? _lastSentStartUnix != 0 || _lastSentEndUnix.HasValue
            : !hasMediaRange
                ? effectiveStartUnix != _lastSentStartUnix || _lastSentEndUnix.HasValue
                : Math.Abs(effectiveStartUnix - _lastSentStartUnix) >= 2 ||
                  !_lastSentEndUnix.HasValue ||
                  Math.Abs((effectiveEndUnix ?? 0) - _lastSentEndUnix.Value) >= 2;

        var postConnectDue = _pendingPostConnectRefreshUtc.HasValue && now >= _pendingPostConnectRefreshUtc.Value;
        var periodicRefreshDue = now - _lastSentUtc >= PeriodicRefreshInterval;

        if (!string.Equals(fingerprint, _lastSentFingerprint, StringComparison.Ordinal) ||
            timestampDrifted ||
            !wasConnected ||
            postConnectDue ||
            periodicRefreshDue)
        {
            var (ok, statusMsg) = await _ipc.SetActivityAsync(activity, effectiveStartUnix, ct).ConfigureAwait(false);
            if (ok)
            {
                _lastSentFingerprint = fingerprint;
                _lastSentStartUnix = effectiveStartUnix;
                _lastSentEndUnix = effectiveEndUnix;
                _lastSentUtc = now;
                _hasActiveDiscordPresence = true;

                if (!wasConnected)
                {
                    _pendingPostConnectRefreshUtc = now + PostConnectRefreshDelay;
                }
                else if (postConnectDue)
                {
                    _pendingPostConnectRefreshUtc = null;
                }

                PublishSnapshot(new PresenceSnapshot(
                    activity,
                    DiscordConnectionState.Connected,
                    "Connected",
                    false,
                    false,
                    _sessionStartUtc,
                    IsExtensionConnected()));
            }
            else
            {
                _lastSentFingerprint = string.Empty;
                _hasActiveDiscordPresence = false;
                _pendingPostConnectRefreshUtc = null;

                var state = statusMsg.Contains("rejected", StringComparison.OrdinalIgnoreCase)
                    ? DiscordConnectionState.Error
                    : DiscordConnectionState.Disconnected;
                PublishSnapshot(new PresenceSnapshot(
                    activity,
                    state,
                    statusMsg,
                    false,
                    false,
                    _sessionStartUtc,
                    IsExtensionConnected()));
            }
        }
        else
        {
            PublishSnapshot(new PresenceSnapshot(
                activity,
                DiscordConnectionState.Connected,
                "Connected",
                false,
                false,
                _sessionStartUtc,
                IsExtensionConnected()));
        }
    }

    private async Task<(DetectedActivity? Activity, bool IncognitoHidden)> DetectCurrentActivityAsync(AppConfig cfg)
    {
        var pinned = PinnedTarget;
        if (pinned is not null)
        {
            var pinnedResult = await TryEvaluatePinnedTargetAsync(pinned, cfg).ConfigureAwait(false);
            if (pinnedResult.IsValid)
            {
                return (pinnedResult.Activity, pinnedResult.IncognitoHidden);
            }

            ClearPinnedTargetIfSame(pinned);
        }

        var fg = _env.GetForegroundWindowInfo();
        if (fg is not null && fg.Hwnd != 0 &&
            (fg.Hwnd != _lastRecordedForegroundHwnd || !_focusOrderByHwnd.ContainsKey(fg.Hwnd)))
        {
            RecordForegroundFocus(fg.Hwnd);
        }

        if (fg is not null && cfg.Steam.Enabled && !IsIgnoredForeground(fg))
        {
            var fgSteamGame = SteamLibrary.TryMatchWindowToSteamGame(fg);
            if (fgSteamGame is not null && !IsSteamAppHidden(fgSteamGame.AppId, cfg.Steam))
            {
                var libTotal = SteamLibrary.CurrentSnapshot.TotalCount;
                return (TitleParser.BuildSteamGameActivity(fgSteamGame, cfg.Steam, libTotal, cfg.DefaultClientId, fg.Pid), false);
            }

            if (SteamLibraryService.IsSteamClientProcess(fg.ProcessName))
            {
                var runningSteam = TryDetectRunningSteamGame(cfg, visibleWindows: null);
                if (runningSteam is { } active)
                {
                    var libTotal = SteamLibrary.CurrentSnapshot.TotalCount;
                    return (TitleParser.BuildSteamGameActivity(active.Game, cfg.Steam, libTotal, cfg.DefaultClientId, active.Pid), false);
                }

                if (cfg.Steam.ShowSteamBrowsing)
                {
                    var libTotal = SteamLibrary.CurrentSnapshot.TotalCount;
                    return (TitleParser.BuildSteamBrowsingActivity(fg, cfg.Steam, libTotal, cfg.DefaultClientId), false);
                }
            }
        }

        if (fg is not null && IsCandidateEnabled(fg, cfg))
        {
            var (activity, incognitoHidden) = await EvaluateWindowAsync(fg, cfg).ConfigureAwait(false);
            if (incognitoHidden)
            {
                return (null, true);
            }

            if (activity is not null)
            {
                return (activity, false);
            }
        }

        if (cfg.Steam.Enabled && (cfg.KeepLastWhenIdleOrDiscord || fg is null || !IsIgnoredForeground(fg)))
        {
            var runningSteam = TryDetectRunningSteamGame(cfg, visibleWindows: null);
            if (runningSteam is { } active)
            {
                var libTotal = SteamLibrary.CurrentSnapshot.TotalCount;
                return (TitleParser.BuildSteamGameActivity(active.Game, cfg.Steam, libTotal, cfg.DefaultClientId, active.Pid), false);
            }
        }

        if (!cfg.KeepLastWhenIdleOrDiscord)
        {
            return (null, false);
        }

        return (await FindLastUsedBackgroundActivityAsync(cfg, fg?.Hwnd).ConfigureAwait(false), false);
    }

    private bool IsCandidateEnabled(ForegroundWindowInfo win, AppConfig cfg)
    {
        if (string.IsNullOrWhiteSpace(win.ProcessName) || IsIgnoredForeground(win))
        {
            return false;
        }

        if (_env.IsBrowserProcess(win.ProcessName))
        {
            return cfg.Browser.Enabled;
        }

        if (_env.IsTerminalProcess(win.ProcessName))
        {
            return cfg.Apps.Any(r => r.Enabled && r.Category == AppCategory.Cli) ||
                   HasEnabledNonCliRule(win.ProcessName, cfg);
        }

        return HasEnabledNonCliRule(win.ProcessName, cfg);
    }

    private static bool HasEnabledNonCliRule(string processName, AppConfig cfg) =>
        cfg.Apps.Any(r =>
            r.Enabled &&
            r.Category != AppCategory.Cli &&
            r.ProcessNames.Any(p => string.Equals(p, processName, StringComparison.OrdinalIgnoreCase)));

    private async Task<DetectedActivity?> FindLastUsedBackgroundActivityAsync(AppConfig cfg, nint? excludeHwnd)
    {
        var visibleWindows = _env.GetVisibleTopLevelWindows();

        if (_focusOrderByHwnd.Count > 64)
        {
            var liveHwnds = visibleWindows.Select(w => w.Hwnd).ToHashSet();
            if (excludeHwnd.HasValue && excludeHwnd.Value != 0)
            {
                liveHwnds.Add(excludeHwnd.Value);
            }

            foreach (var key in _focusOrderByHwnd.Keys)
            {
                if (!liveHwnds.Contains(key))
                {
                    _focusOrderByHwnd.TryRemove(key, out _);
                }
            }
        }

        var enabledCandidates = new List<(ForegroundWindowInfo Win, bool HasFocus, long FocusSeq, int ZOrder)>();
        for (var z = 0; z < visibleWindows.Count; z++)
        {
            var win = visibleWindows[z];
            if (excludeHwnd.HasValue && excludeHwnd.Value != 0 && win.Hwnd == excludeHwnd.Value)
            {
                continue;
            }

            if (!IsCandidateEnabled(win, cfg))
            {
                continue;
            }

            var hasFocus = _focusOrderByHwnd.TryGetValue(win.Hwnd, out var focusSeq);
            enabledCandidates.Add((win, hasFocus, focusSeq, z));
        }

        foreach (var candidate in enabledCandidates
            .OrderByDescending(c => c.HasFocus)
            .ThenByDescending(c => c.FocusSeq)
            .ThenBy(c => c.ZOrder))
        {
            var (activity, incognitoHidden) = await EvaluateWindowAsync(candidate.Win, cfg).ConfigureAwait(false);
            if (incognitoHidden)
            {
                continue;
            }

            if (activity is not null)
            {
                return activity;
            }
        }

        if (cfg.Steam.Enabled)
        {
            var runningSteam = TryDetectRunningSteamGame(cfg, visibleWindows);
            if (runningSteam is { } active)
            {
                var libTotal = SteamLibrary.CurrentSnapshot.TotalCount;
                return TitleParser.BuildSteamGameActivity(active.Game, cfg.Steam, libTotal, cfg.DefaultClientId, active.Pid);
            }
        }

        return null;
    }

    private BrowserTabContext? ResolveBrowserTabContext(ForegroundWindowInfo win, AppConfig cfg)
    {
        var tabContext = cfg.Browser.EnableBrowserBridge
            ? _bridge?.TryGetTabContext(win.ProcessName, win.Title)
            : null;

        if (tabContext is not null)
        {
            return tabContext;
        }

        var uiaUrl = _env.TryGetBrowserUrl(win);
        if (!string.IsNullOrWhiteSpace(uiaUrl))
        {
            return new BrowserTabContext(
                BrowserProcess: win.ProcessName,
                Url: uiaUrl,
                Title: win.Title,
                FavIconUrl: string.Empty,
                IsIncognito: false,
                UpdatedUtc: _utcNow(),
                Media: null,
                Source: "uia");
        }

        return null;
    }

    private async Task<(DetectedActivity? Activity, bool IncognitoHidden)> EvaluateBrowserWindowAsync(
        ForegroundWindowInfo win,
        AppConfig cfg)
    {
        if (!cfg.Browser.Enabled)
        {
            return (null, false);
        }

        if (_env.IsIncognito(win))
        {
            return (null, true);
        }

        var tabContext = ResolveBrowserTabContext(win, cfg);
        if (tabContext is { IsIncognito: true })
        {
            return (null, true);
        }

        var media = tabContext?.Media ??
                    await _env.TryGetBrowserMediaAsync(win.ProcessName, win.Title).ConfigureAwait(false);
        return (TitleParser.ParseBrowserActivity(win, cfg.Browser, cfg.DefaultClientId, media, tabContext), false);
    }

    private async Task<(DetectedActivity? Activity, bool IncognitoHidden)> EvaluateWindowAsync(ForegroundWindowInfo win, AppConfig cfg)
    {
        if (_env.IsBrowserProcess(win.ProcessName))
        {
            return await EvaluateBrowserWindowAsync(win, cfg).ConfigureAwait(false);
        }

        if (_env.IsTerminalProcess(win.ProcessName))
        {
            var cliRules = cfg.Apps
                .Where(a => a.Enabled && a.Category == AppCategory.Cli)
                .ToList();

            var cliMatch = _env.FindActiveCliTool(win.Pid, win.Title, cliRules);
            if (cliMatch is not null)
            {
                return (TitleParser.BuildCliActivity(cliMatch.Rule, cliMatch.Pid, cliMatch.FolderName, cfg.DefaultClientId), false);
            }
        }

        var matchedRule = cfg.Apps.FirstOrDefault(r =>
            r.Enabled &&
            r.Category != AppCategory.Cli &&
            r.ProcessNames.Any(p => string.Equals(p, win.ProcessName, StringComparison.OrdinalIgnoreCase)));

        if (matchedRule is not null)
        {
            return (TitleParser.ParseRuleActivity(matchedRule, win, cfg.DefaultClientId), false);
        }

        return (null, false);
    }

    private async Task<(bool IsValid, DetectedActivity? Activity, bool IncognitoHidden)> TryEvaluatePinnedTargetAsync(
        SwitchableApp pinned,
        AppConfig cfg)
    {
        if (pinned.IsSteam)
        {
            if (!cfg.Steam.Enabled || IsSteamAppHidden(pinned.SteamAppId, cfg.Steam))
            {
                return (false, null, false);
            }

            if (pinned.Hwnd != 0)
            {
                var pinnedWin = _env.TryGetVisibleWindowInfo(pinned.Hwnd, pinned.WindowPid);
                if (pinnedWin is not null)
                {
                    var matched = SteamLibrary.TryMatchWindowToSteamGame(pinnedWin);
                    if (matched is not null && (pinned.SteamAppId == 0 || matched.AppId == pinned.SteamAppId))
                    {
                        var libTotal = SteamLibrary.CurrentSnapshot.TotalCount;
                        return (true, TitleParser.BuildSteamGameActivity(matched, cfg.Steam, libTotal, cfg.DefaultClientId, pinnedWin.Pid), false);
                    }
                }
            }

            if (pinned.SteamAppId > 0)
            {
                var running = TryDetectRunningSteamGame(cfg, visibleWindows: null);
                if (running is { } active && active.Game.AppId == pinned.SteamAppId)
                {
                    var libTotal = SteamLibrary.CurrentSnapshot.TotalCount;
                    return (true, TitleParser.BuildSteamGameActivity(active.Game, cfg.Steam, libTotal, cfg.DefaultClientId, active.Pid), false);
                }
            }

            return (false, null, false);
        }

        var win = _env.TryGetVisibleWindowInfo(pinned.Hwnd, pinned.WindowPid);
        if (win is null)
        {
            return (false, null, false);
        }

        if (pinned.IsBrowser)
        {
            if (!cfg.Browser.Enabled)
            {
                return (false, null, false);
            }

            var (browserAct, incognitoHidden) = await EvaluateBrowserWindowAsync(win, cfg).ConfigureAwait(false);
            return (true, browserAct, incognitoHidden);
        }

        if (pinned.IsCli)
        {
            var cliRule = cfg.Apps.FirstOrDefault(r =>
                r.Enabled &&
                r.Category == AppCategory.Cli &&
                string.Equals(r.Id, pinned.RuleId, StringComparison.OrdinalIgnoreCase));

            if (cliRule is null)
            {
                return (false, null, false);
            }

            var cliMatch = _env.FindActiveCliTool(win.Pid, win.Title, [cliRule]);
            if (cliMatch is null)
            {
                return (false, null, false);
            }

            return (true, TitleParser.BuildCliActivity(cliMatch.Rule, cliMatch.Pid, cliMatch.FolderName, cfg.DefaultClientId), false);
        }

        var appRule = cfg.Apps.FirstOrDefault(r =>
            r.Enabled &&
            r.Category != AppCategory.Cli &&
            string.Equals(r.Id, pinned.RuleId, StringComparison.OrdinalIgnoreCase));

        if (appRule is null)
        {
            return (false, null, false);
        }

        return (true, TitleParser.ParseRuleActivity(appRule, win, cfg.DefaultClientId), false);
    }

    private void ClearPinnedTargetIfSame(SwitchableApp target)
    {
        lock (_overrideLock)
        {
            if (_pinnedTarget is not null && string.Equals(_pinnedTarget.Key, target.Key, StringComparison.Ordinal))
            {
                _pinnedTarget = null;
            }
        }
    }

    private static bool IsSwitchExcludedWindow(ForegroundWindowInfo win)
    {
        if (string.Equals(win.ProcessName, "Presence", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(win.ProcessName, "ShellExperienceHost", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(win.ProcessName, "SearchHost", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(win.ProcessName, "StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(win.ProcessName, "LockApp", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(win.ProcessName, "ScreenClippingHost", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(win.ProcessName, "TextInputHost", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(win.ProcessName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(win.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase))
        {
            return string.IsNullOrWhiteSpace(win.Title) ||
                   win.Title.Equals("Program Manager", StringComparison.OrdinalIgnoreCase) ||
                   win.Title.Equals("Task Switching", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static string ShortenMenuSuffix(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        return trimmed.Length > 28 ? trimmed[..25] + "..." : trimmed;
    }

    private static bool IsIgnoredForeground(ForegroundWindowInfo win)
    {
        if (IgnoredProcesses.Contains(win.ProcessName))
        {
            return true;
        }

        if (string.Equals(win.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase))
        {
            return string.IsNullOrWhiteSpace(win.Title) ||
                   win.Title.Equals("Program Manager", StringComparison.OrdinalIgnoreCase) ||
                   win.Title.Equals("Task Switching", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static AppConfig CloneConfig(AppConfig source) => new()
    {
        ConfigVersion = source.ConfigVersion,
        DefaultClientId = source.DefaultClientId,
        PollIntervalMs = source.PollIntervalMs,
        StartWithWindows = source.StartWithWindows,
        MinimizeToTray = source.MinimizeToTray,
        KeepLastWhenIdleOrDiscord = source.KeepLastWhenIdleOrDiscord,
        DarkTheme = source.DarkTheme,
        WindowOpacity = source.WindowOpacity,
        Browser = new BrowserSettings
        {
            Enabled = source.Browser?.Enabled ?? false,
            ShowVideoTitles = source.Browser?.ShowVideoTitles ?? true,
            ShowPageTitles = source.Browser?.ShowPageTitles ?? true,
            ShowSearchQueries = source.Browser?.ShowSearchQueries ?? true,
            EnableBrowserBridge = source.Browser?.EnableBrowserBridge ?? true,
            ClientId = source.Browser?.ClientId ?? string.Empty
        },
        Steam = new SteamSettings
        {
            Enabled = source.Steam?.Enabled ?? true,
            ShowGameArtwork = source.Steam?.ShowGameArtwork ?? true,
            ShowSteamBrowsing = source.Steam?.ShowSteamBrowsing ?? true,
            ShowLibraryCount = source.Steam?.ShowLibraryCount ?? true,
            IncludeLuaTools = source.Steam?.IncludeLuaTools ?? true,
            CustomSteamPath = source.Steam?.CustomSteamPath ?? string.Empty,
            ClientId = source.Steam?.ClientId ?? string.Empty,
            HiddenAppIds = source.Steam?.HiddenAppIds is { } hidden ? new List<uint>(hidden) : new List<uint>()
        },
        Apps = source.Apps?.Select(r => r.Clone()).ToList() ?? new List<AppRule>()
    };

    private (SteamGameEntry Game, int Pid, nint Hwnd)? TryDetectRunningSteamGame(
        AppConfig cfg,
        IReadOnlyList<ForegroundWindowInfo>? visibleWindows)
    {
        var runningAppId = _env.GetSteamRunningAppId();
        var windows = visibleWindows ?? _env.GetVisibleTopLevelWindows();

        // When Spacewar (480) or no registry AppID is reported, check visible windows under steamapps\common\ first
        if (runningAppId is 0 or 480)
        {
            foreach (var win in windows)
            {
                if (IsIgnoredForeground(win))
                {
                    continue;
                }

                var matched = SteamLibrary.TryMatchWindowToSteamGame(win);
                if (matched is not null && !IsSteamAppHidden(matched.AppId, cfg.Steam))
                {
                    return (matched, win.Pid, win.Hwnd);
                }
            }
        }

        if (runningAppId > 0 && !IsSteamAppHidden(runningAppId, cfg.Steam))
        {
            var game = SteamLibrary.TryGetGameById(runningAppId);
            if (game is not null)
            {
                var matchingWindow = windows.FirstOrDefault(w =>
                    !IsIgnoredForeground(w) &&
                    SteamLibrary.TryMatchWindowToSteamGame(w)?.AppId == runningAppId);
                return (game, matchingWindow?.Pid ?? 0, matchingWindow?.Hwnd ?? 0);
            }
        }

        return null;
    }

    private static bool IsSteamAppHidden(uint appId, SteamSettings settings) =>
        appId > 0 && settings.HiddenAppIds.Contains(appId);

    private async Task<DiscordConnectionState> ClearPresenceAsync(AppConfig cfg, CancellationToken ct)
    {
        _lastActivity = null;
        _sessionKey = string.Empty;
        _pendingPostConnectRefreshUtc = null;

        var ipcAlive = await _ipc.RefreshConnectionStateAsync(ct).ConfigureAwait(false);
        if (_hasActiveDiscordPresence && ipcAlive)
        {
            await _ipc.ClearActivityAsync(ct).ConfigureAwait(false);
        }

        _hasActiveDiscordPresence = false;
        _lastSentFingerprint = string.Empty;

        if (string.IsNullOrWhiteSpace(cfg.DefaultClientId))
        {
            return DiscordConnectionState.NoClientId;
        }

        return ipcAlive ? DiscordConnectionState.Connected : DiscordConnectionState.Disconnected;
    }

    private object BuildLocalStatePayload()
    {
        var snap = CurrentSnapshot;
        var now = _utcNow();
        var fg = _ownsRuntimeHooks ? _env.GetForegroundWindowInfo() : null;
        var idleSeconds = _ownsRuntimeHooks ? WindowWatcher.GetIdleTimeSeconds() : 0;
        var tab = _bridge?.GetLatestTabContext();

        var isForegroundBrowserIncognito =
            fg is not null &&
            _env.IsBrowserProcess(fg.ProcessName) &&
            _env.IsIncognito(fg);

        var isIncognito = snap.IsIncognitoHidden || (tab?.IsIncognito ?? false) || isForegroundBrowserIncognito;

        object? foregroundPayload = isIncognito || fg is null
            ? null
            : new
            {
                processName = fg.ProcessName,
                title = fg.Title
            };

        object? activityPayload = isIncognito || snap.Activity is null
            ? null
            : new
            {
                ruleId = snap.Activity.RuleId,
                appName = snap.Activity.AppName,
                kind = snap.Activity.Kind.ToString(),
                details = snap.Activity.Details,
                state = snap.Activity.State,
                sessionKey = snap.Activity.SessionKey
            };

        object? browserPayload;
        if (isIncognito)
        {
            browserPayload = new
            {
                isIncognito = true,
                browserProcess = "",
                title = "",
                url = "",
                searchQuery = (string?)null,
                media = (object?)null
            };
        }
        else if (tab is null)
        {
            browserPayload = null;
        }
        else
        {
            browserPayload = new
            {
                browserProcess = tab.BrowserProcess,
                title = tab.Title,
                url = tab.Url,
                searchQuery = ExtractSearchQuery(tab.Url),
                isIncognito = false,
                media = tab.Media is null
                    ? null
                    : new
                    {
                        title = tab.Media.Title,
                        artist = tab.Media.Artist,
                        isPlaying = tab.Media.IsPlaying,
                        showTitle = tab.Media.ShowTitle,
                        episodeLabel = tab.Media.EpisodeLabel
                    }
            };
        }

        return new
        {
            ok = true,
            app = "Presence",
            version = 2,
            timestampUtc = now.UtcDateTime.ToString("O"),
            isPaused = snap.IsPaused,
            isIncognitoHidden = isIncognito,
            connectionState = snap.ConnectionState.ToString(),
            statusText = snap.StatusText,
            sessionStartUtc = snap.SessionStartUtc.UtcDateTime.ToString("O"),
            sessionDurationSeconds = Math.Max(0, (long)(now - snap.SessionStartUtc).TotalSeconds),
            idleSeconds,
            isBrowserExtensionConnected = snap.IsBrowserExtensionConnected,
            foreground = foregroundPayload,
            activity = activityPayload,
            browser = browserPayload
        };
    }

    private static string? ExtractSearchQuery(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var host = uri.Host;
        var isSearchHost = false;
        foreach (var marker in SearchHostMarkers)
        {
            if (host.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                isSearchHost = true;
                break;
            }
        }

        if (!isSearchHost || string.IsNullOrEmpty(uri.Query))
        {
            return null;
        }

        var query = uri.Query.TrimStart('?');
        if (string.IsNullOrEmpty(query))
        {
            return null;
        }

        Dictionary<string, string>? matchedParams = null;
        foreach (var segment in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eqIdx = segment.IndexOf('=');
            if (eqIdx <= 0)
            {
                continue;
            }

            var key = WebUtility.UrlDecode(segment[..eqIdx]);
            if (string.IsNullOrEmpty(key) || !IsSearchQueryParam(key))
            {
                continue;
            }

            var value = WebUtility.UrlDecode(segment[(eqIdx + 1)..])?.Trim();
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            matchedParams ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            matchedParams.TryAdd(key, value);
        }

        if (matchedParams is null)
        {
            return null;
        }

        foreach (var paramName in SearchQueryParamNames)
        {
            if (matchedParams.TryGetValue(paramName, out var queryText) && !string.IsNullOrWhiteSpace(queryText))
            {
                return queryText;
            }
        }

        return null;
    }

    private static bool IsSearchQueryParam(string key)
    {
        foreach (var paramName in SearchQueryParamNames)
        {
            if (string.Equals(key, paramName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private void TryWriteLiveStateFile(bool force = false)
    {
        try
        {
            var snap = CurrentSnapshot;
            var tabIncognito = _bridge?.GetLatestTabContext()?.IsIncognito ?? false;
            var statusKey = $"{snap.ConnectionState}|{snap.StatusText}|{snap.IsPaused}|{snap.IsIncognitoHidden}|{tabIncognito}|{snap.Activity?.SessionKey}|{snap.IsBrowserExtensionConnected}";
            var now = _utcNow();

            lock (_liveStateFileLock)
            {
                var statusChanged = !string.Equals(statusKey, _lastLiveStateStatusKey, StringComparison.Ordinal);
                if (!force && !statusChanged && now - _lastLiveStateWriteUtc < LiveStateWriteInterval)
                {
                    return;
                }

                var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (string.IsNullOrWhiteSpace(appData))
                {
                    return;
                }

                var dir = Path.Combine(appData, "Presence");
                Directory.CreateDirectory(dir);

                var targetPath = Path.Combine(dir, "live_state.json");
                var tempPath = targetPath + ".tmp";
                var json = JsonSerializer.Serialize(BuildLocalStatePayload(), LiveStateJsonOptions);

                File.WriteAllText(tempPath, json);
                File.Move(tempPath, targetPath, overwrite: true);

                _lastLiveStateWriteUtc = now;
                _lastLiveStateStatusKey = statusKey;
            }
        }
        catch
        {
        }
    }

    private void PublishSnapshot(PresenceSnapshot snapshot)
    {
        var changed = !Equals(CurrentSnapshot, snapshot);
        if (changed)
        {
            CurrentSnapshot = snapshot;
        }

        if (_ownsRuntimeHooks)
        {
            TryWriteLiveStateFile(force: changed);
        }

        if (changed)
        {
            SnapshotChanged?.Invoke(snapshot);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_bridge is not null)
        {
            _bridge.StateUpdated -= WakeLoop;
            _bridge.Dispose();
        }

        if (_ownsRuntimeHooks)
        {
            MediaSessionReader.MediaStateChanged -= WakeLoop;
            MediaSessionReader.StopMonitoring();
        }

        if (_cts is not null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            if (_loopTask is not null)
            {
                try
                {
                    await _loopTask.ConfigureAwait(false);
                }
                catch
                {
                }
            }

            _cts.Dispose();
        }

        try
        {
            using var clearTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
            await _ipc.ClearActivityAsync(clearTimeout.Token).ConfigureAwait(false);
        }
        catch
        {
        }

        _ipc.Dispose();
        _wakeSignal.Dispose();
    }
}
