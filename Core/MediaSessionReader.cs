using Windows.Media.Control;

namespace Presence.Core;

public static class MediaSessionReader
{
    private static readonly object MonitorLock = new();
    private static GlobalSystemMediaTransportControlsSessionManager? _manager;
    private static readonly Dictionary<string, GlobalSystemMediaTransportControlsSession> TrackedSessions = new(StringComparer.OrdinalIgnoreCase);
    private static bool _monitoring;

    public static event Action? MediaStateChanged;

    public static void StartMonitoring()
    {
        lock (MonitorLock)
        {
            if (_monitoring)
            {
                return;
            }

            _monitoring = true;
        }

        _ = Task.Run(InitializeMonitoringAsync);
    }

    public static void StopMonitoring()
    {
        lock (MonitorLock)
        {
            _monitoring = false;
            DetachAllSessionsLocked();
            if (_manager is not null)
            {
                try
                {
                    _manager.SessionsChanged -= OnSessionsChanged;
                }
                catch
                {
                }

                _manager = null;
            }
        }
    }

    public static Task<BrowserMediaInfo?> TryGetBrowserMediaAsync(string processName) =>
        TryGetBrowserMediaAsync(processName, null);

    public static async Task<BrowserMediaInfo?> TryGetBrowserMediaAsync(string processName, string? windowTitleHint)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return null;
        }

        try
        {
            var manager = _manager ?? await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var sessions = manager?.GetSessions();
            if (sessions is null || sessions.Count == 0)
            {
                return null;
            }

            var hint = windowTitleHint?.Trim() ?? string.Empty;
            var candidates = new List<(GlobalSystemMediaTransportControlsSession Session, string Title, string Artist, string Subtitle, bool IsPlaying, int Score)>();

            foreach (var session in sessions)
            {
                var appId = session.SourceAppUserModelId ?? string.Empty;
                if (!MatchesBrowserAppId(appId, processName))
                {
                    continue;
                }

                var playback = session.GetPlaybackInfo();
                var isPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

                GlobalSystemMediaTransportControlsSessionMediaProperties? props = null;
                try
                {
                    props = await session.TryGetMediaPropertiesAsync();
                }
                catch
                {
                }

                var title = props?.Title?.Trim() ?? string.Empty;
                var artist = props?.Artist?.Trim() ?? string.Empty;
                var subtitle = props?.Subtitle?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(title))
                {
                    continue;
                }

                var score = isPlaying ? 10 : 0;
                if (!string.IsNullOrEmpty(hint))
                {
                    if (hint.Contains(title, StringComparison.OrdinalIgnoreCase) ||
                        title.Contains(hint, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 50;
                    }
                }

                candidates.Add((session, title, artist, subtitle, isPlaying, score));
            }

            if (candidates.Count == 0)
            {
                return null;
            }

            var best = candidates
                .OrderByDescending(c => c.Score)
                .ThenByDescending(c => c.IsPlaying)
                .First();

            var timeline = best.Session.GetTimelineProperties();
            var duration = timeline?.EndTime ?? TimeSpan.Zero;
            var position = timeline?.Position ?? TimeSpan.Zero;

            // Only extrapolate when actively playing; when paused keep exact timeline position.
            if (best.IsPlaying && timeline is not null && timeline.LastUpdatedTime != default)
            {
                var elapsedSinceUpdate = DateTimeOffset.UtcNow - timeline.LastUpdatedTime.ToUniversalTime();
                if (elapsedSinceUpdate > TimeSpan.Zero && elapsedSinceUpdate < TimeSpan.FromHours(12))
                {
                    position += elapsedSinceUpdate;
                }
            }

            if (duration > TimeSpan.Zero && position > duration)
            {
                position = duration;
            }

            if (position < TimeSpan.Zero)
            {
                position = TimeSpan.Zero;
            }

            return new BrowserMediaInfo(
                Title: best.Title,
                Artist: best.Artist,
                IsPlaying: best.IsPlaying,
                Position: position,
                Duration: duration,
                Subtitle: best.Subtitle,
                Source: "smtc");
        }
        catch
        {
            return null;
        }
    }

    private static async Task InitializeMonitoringAsync()
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (manager is null)
            {
                return;
            }

            lock (MonitorLock)
            {
                if (!_monitoring)
                {
                    return;
                }

                _manager = manager;
                manager.SessionsChanged += OnSessionsChanged;
                SyncSessionSubscriptionsLocked(manager);
            }
        }
        catch
        {
        }
    }

    private static void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        lock (MonitorLock)
        {
            if (!_monitoring)
            {
                return;
            }

            SyncSessionSubscriptionsLocked(sender);
        }

        NotifyChanged();
    }

    private static void SyncSessionSubscriptionsLocked(GlobalSystemMediaTransportControlsSessionManager manager)
    {
        DetachAllSessionsLocked();

        try
        {
            var sessions = manager.GetSessions();
            if (sessions is null)
            {
                return;
            }

            var index = 0;
            foreach (var session in sessions)
            {
                var appId = session.SourceAppUserModelId ?? string.Empty;
                if (!IsAnyKnownBrowserAppId(appId))
                {
                    continue;
                }

                var key = $"{appId}#{index++}";
                session.PlaybackInfoChanged += OnSessionPlaybackChanged;
                session.TimelinePropertiesChanged += OnSessionTimelineChanged;
                session.MediaPropertiesChanged += OnSessionMediaChanged;
                TrackedSessions[key] = session;
            }
        }
        catch
        {
        }
    }

    private static void DetachAllSessionsLocked()
    {
        foreach (var session in TrackedSessions.Values)
        {
            try
            {
                session.PlaybackInfoChanged -= OnSessionPlaybackChanged;
                session.TimelinePropertiesChanged -= OnSessionTimelineChanged;
                session.MediaPropertiesChanged -= OnSessionMediaChanged;
            }
            catch
            {
            }
        }

        TrackedSessions.Clear();
    }

    private static void OnSessionPlaybackChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) =>
        NotifyChanged();

    private static void OnSessionTimelineChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) =>
        NotifyChanged();

    private static void OnSessionMediaChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) =>
        NotifyChanged();

    private static void NotifyChanged()
    {
        try
        {
            MediaStateChanged?.Invoke();
        }
        catch
        {
        }
    }

    private static bool IsAnyKnownBrowserAppId(string appId) =>
        MatchesBrowserAppId(appId, "chrome") ||
        MatchesBrowserAppId(appId, "msedge") ||
        MatchesBrowserAppId(appId, "brave") ||
        MatchesBrowserAppId(appId, "firefox") ||
        MatchesBrowserAppId(appId, "opera") ||
        MatchesBrowserAppId(appId, "vivaldi") ||
        MatchesBrowserAppId(appId, "zen");

    private static bool MatchesBrowserAppId(string appId, string processName)
    {
        if (string.IsNullOrWhiteSpace(appId))
        {
            return false;
        }

        if (appId.Contains(processName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Chromium PWAs (like YouTube) can report "youtube" or browser keywords in SourceAppUserModelId.
        return processName.ToLowerInvariant() switch
        {
            "chrome" => appId.Contains("chrome", StringComparison.OrdinalIgnoreCase) ||
                        appId.Contains("youtube", StringComparison.OrdinalIgnoreCase),
            "msedge" => appId.Contains("edge", StringComparison.OrdinalIgnoreCase) ||
                        appId.Contains("youtube", StringComparison.OrdinalIgnoreCase),
            "brave" => appId.Contains("brave", StringComparison.OrdinalIgnoreCase),
            "firefox" => appId.Contains("firefox", StringComparison.OrdinalIgnoreCase) ||
                         appId.Contains("mozilla", StringComparison.OrdinalIgnoreCase),
            "opera" => appId.Contains("opera", StringComparison.OrdinalIgnoreCase),
            "vivaldi" => appId.Contains("vivaldi", StringComparison.OrdinalIgnoreCase),
            "zen" => appId.Contains("zen", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }
}
