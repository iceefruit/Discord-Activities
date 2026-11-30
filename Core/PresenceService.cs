using System.Collections.Concurrent;

namespace Presence.Core;

internal interface IWindowEnvironment
{
    ForegroundWindowInfo? GetForegroundWindowInfo();
    IReadOnlyList<ForegroundWindowInfo> GetVisibleTopLevelWindows();
    bool IsBrowserProcess(string processName);
    bool IsIncognito(ForegroundWindowInfo window);
    string? TryGetBrowserUrl(ForegroundWindowInfo window);
    Task<BrowserMediaInfo?> TryGetBrowserMediaAsync(string processName, string? windowTitleHint = null);
    bool IsTerminalProcess(string processName);
    ProcessInspector.CliMatch? FindActiveCliTool(int terminalPid, string terminalTitle, IReadOnlyList<AppRule> enabledCliRules);
}

internal sealed class SystemWindowEnvironment : IWindowEnvironment
{
    public ForegroundWindowInfo? GetForegroundWindowInfo() =>
        WindowWatcher.GetForegroundWindowInfo();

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
    private readonly ConcurrentDictionary<nint, long> _focusOrderByHwnd = new();
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private readonly BrowserBridgeServer? _bridge;
    private readonly bool _ownsRuntimeHooks;

    private AppConfig _config;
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

    public event Action<PresenceSnapshot>? SnapshotChanged;

    public PresenceSnapshot CurrentSnapshot { get; private set; }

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
            _bridge.StateUpdated += OnExternalStateChanged;
            if (_config.Browser.EnableBrowserBridge)
            {
                _bridge.Start();
            }
        }

        if (_ownsRuntimeHooks)
        {
            MediaSessionReader.MediaStateChanged += OnExternalStateChanged;
            MediaSessionReader.StartMonitoring();
        }

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    private void OnExternalStateChanged()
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

        OnExternalStateChanged();
    }

    public void ReloadConfig(AppConfig config)
    {
        lock (_configLock)
        {
            _config = CloneConfig(config);
        }

        _lastSentFingerprint = string.Empty;
        OnExternalStateChanged();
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

        OnExternalStateChanged();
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
        var fg = _env.GetForegroundWindowInfo();
        if (fg is not null && fg.Hwnd != 0 &&
            (fg.Hwnd != _lastRecordedForegroundHwnd || !_focusOrderByHwnd.ContainsKey(fg.Hwnd)))
        {
            RecordForegroundFocus(fg.Hwnd);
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

        return null;
    }

    private async Task<(DetectedActivity? Activity, bool IncognitoHidden)> EvaluateWindowAsync(ForegroundWindowInfo win, AppConfig cfg)
    {
        if (_env.IsBrowserProcess(win.ProcessName))
        {
            if (!cfg.Browser.Enabled)
            {
                return (null, false);
            }

            if (_env.IsIncognito(win))
            {
                return (null, true);
            }

            var tabContext = cfg.Browser.EnableBrowserBridge
                ? _bridge?.TryGetTabContext(win.ProcessName, win.Title)
                : null;

            if (tabContext is { IsIncognito: true })
            {
                return (null, true);
            }

            if (tabContext is null)
            {
                var uiaUrl = _env.TryGetBrowserUrl(win);
                if (!string.IsNullOrWhiteSpace(uiaUrl))
                {
                    tabContext = new BrowserTabContext(
                        BrowserProcess: win.ProcessName,
                        Url: uiaUrl,
                        Title: win.Title,
                        FavIconUrl: string.Empty,
                        IsIncognito: false,
                        UpdatedUtc: _utcNow(),
                        Media: null,
                        Source: "uia");
                }
            }

            var media = tabContext?.Media ??
                        await _env.TryGetBrowserMediaAsync(win.ProcessName, win.Title).ConfigureAwait(false);
            return (TitleParser.ParseBrowserActivity(win, cfg.Browser, cfg.DefaultClientId, media, tabContext), false);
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
        Apps = source.Apps?.Select(r => r.Clone()).ToList() ?? new List<AppRule>()
    };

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

    private void PublishSnapshot(PresenceSnapshot snapshot)
    {
        CurrentSnapshot = snapshot;
        SnapshotChanged?.Invoke(snapshot);
    }

    public async ValueTask DisposeAsync()
    {
        if (_bridge is not null)
        {
            _bridge.StateUpdated -= OnExternalStateChanged;
            _bridge.Dispose();
        }

        if (_ownsRuntimeHooks)
        {
            MediaSessionReader.MediaStateChanged -= OnExternalStateChanged;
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
    }
}
