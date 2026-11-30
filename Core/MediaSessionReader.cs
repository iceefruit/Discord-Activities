using Windows.Media.Control;

namespace Presence.Core;

public static class MediaSessionReader
{
    public static async Task<BrowserMediaInfo?> TryGetBrowserMediaAsync(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return null;
        }

        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var sessions = manager?.GetSessions();
            if (sessions is null || sessions.Count == 0)
            {
                return null;
            }

            GlobalSystemMediaTransportControlsSession? bestSession = null;
            var bestIsPlaying = false;

            foreach (var session in sessions)
            {
                var appId = session.SourceAppUserModelId ?? string.Empty;
                if (!MatchesBrowserAppId(appId, processName))
                {
                    continue;
                }

                var playback = session.GetPlaybackInfo();
                var isPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                if (bestSession is null || (isPlaying && !bestIsPlaying))
                {
                    bestSession = session;
                    bestIsPlaying = isPlaying;
                }
            }

            if (bestSession is null)
            {
                return null;
            }

            var props = await bestSession.TryGetMediaPropertiesAsync();
            var title = props?.Title?.Trim() ?? string.Empty;
            var artist = props?.Artist?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(title))
            {
                return null;
            }

            var timeline = bestSession.GetTimelineProperties();
            var duration = timeline?.EndTime ?? TimeSpan.Zero;
            var position = timeline?.Position ?? TimeSpan.Zero;

            if (bestIsPlaying && timeline is not null && timeline.LastUpdatedTime != default)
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

            return new BrowserMediaInfo(title, artist, bestIsPlaying, position, duration);
        }
        catch
        {
            return null;
        }
    }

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
