using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Presence.Core;

public sealed class BrowserBridgeServer : IDisposable
{
    public const int DefaultPort = 49152;
    private const int MaxBodyBytes = 32 * 1024;
    private static readonly TimeSpan ContextFreshness = TimeSpan.FromSeconds(30);
    private static readonly JsonSerializerOptions StateJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly int _port;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly ConcurrentDictionary<string, BrowserTabContext> _contextsByBrowser = new(StringComparer.OrdinalIgnoreCase);

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private long _lastReceivedTicks;

    public event Action? StateUpdated;

    public BrowserBridgeServer(int port = DefaultPort, Func<DateTimeOffset>? utcNow = null)
    {
        _port = port;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public int ListeningPort { get; private set; }

    public Func<object?>? StateProvider { get; set; }

    public bool IsExtensionConnected
    {
        get
        {
            var ticks = Interlocked.Read(ref _lastReceivedTicks);
            if (ticks == 0)
            {
                return false;
            }

            var last = new DateTimeOffset(ticks, TimeSpan.Zero);
            return _utcNow() - last <= ContextFreshness;
        }
    }

    public void Start()
    {
        if (_listener is not null)
        {
            return;
        }

        try
        {
            var listener = new TcpListener(IPAddress.Loopback, _port);
            listener.Start();
            _listener = listener;
            ListeningPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            _cts = new CancellationTokenSource();
            _acceptTask = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));
        }
        catch
        {
            _listener = null;
            ListeningPort = 0;
        }
    }

    public BrowserTabContext? TryGetTabContext(string processName, string windowTitle)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return null;
        }

        var now = _utcNow();
        var normalizedProc = NormalizeBrowserKey(processName);

        BrowserTabContext? candidate = null;
        if (_contextsByBrowser.TryGetValue(normalizedProc, out var direct) &&
            now - direct.UpdatedUtc <= ContextFreshness)
        {
            candidate = direct;
        }
        else if (IsChromiumBrowser(normalizedProc) &&
                 _contextsByBrowser.TryGetValue("chromium", out var generic) &&
                 now - generic.UpdatedUtc <= ContextFreshness)
        {
            candidate = generic;
        }

        if (candidate is null)
        {
            return null;
        }

        if (candidate.IsIncognito)
        {
            return candidate;
        }

        // Guard against a stale background browser context overriding a different active tab title.
        var winTitle = windowTitle?.Trim() ?? string.Empty;
        var ctxTitle = candidate.Title?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(winTitle) &&
            !string.IsNullOrEmpty(ctxTitle) &&
            !TitlesOverlap(winTitle, ctxTitle))
        {
            if (now - candidate.UpdatedUtc > TimeSpan.FromSeconds(5))
            {
                return null;
            }
        }

        return candidate;
    }

    public BrowserTabContext? GetLatestTabContext()
    {
        var now = _utcNow();
        var latest = _contextsByBrowser.Values
            .Where(ctx => now - ctx.UpdatedUtc <= ContextFreshness)
            .OrderByDescending(ctx => ctx.UpdatedUtc)
            .FirstOrDefault();

        if (latest is null)
        {
            return null;
        }

        if (latest.IsIncognito)
        {
            return new BrowserTabContext(
                latest.BrowserProcess,
                string.Empty,
                string.Empty,
                string.Empty,
                true,
                latest.UpdatedUtc,
                null,
                latest.Source);
        }

        return latest;
    }

    internal bool IngestJsonPayload(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var now = _utcNow();
            var browser = ReadString(root, "browser");
            var browserKey = string.IsNullOrWhiteSpace(browser) ? "chrome" : NormalizeBrowserKey(browser);
            var incognito = ReadBool(root, "incognito");

            BrowserTabContext context;
            if (incognito)
            {
                context = new BrowserTabContext(
                    BrowserProcess: browserKey,
                    Url: string.Empty,
                    Title: string.Empty,
                    FavIconUrl: string.Empty,
                    IsIncognito: true,
                    UpdatedUtc: now,
                    Media: null,
                    Source: "extension");
            }
            else
            {
                var url = ReadString(root, "url");
                var title = ReadString(root, "title");
                var favIconUrl = ReadString(root, "favIconUrl");
                var media = ParseMedia(root);

                context = new BrowserTabContext(
                    BrowserProcess: browserKey,
                    Url: url,
                    Title: title,
                    FavIconUrl: favIconUrl,
                    IsIncognito: false,
                    UpdatedUtc: now,
                    Media: media,
                    Source: "extension");
            }

            _contextsByBrowser[browserKey] = context;
            Interlocked.Exchange(ref _lastReceivedTicks, now.UtcTicks);

            try
            {
                StateUpdated?.Invoke();
            }
            catch
            {
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                await Task.Delay(100, ct).ConfigureAwait(false);
                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));
            var token = timeoutCts.Token;

            try
            {
                using var stream = client.GetStream();
                var request = await ReadHttpRequestAsync(stream, token).ConfigureAwait(false);
                if (request is null)
                {
                    return;
                }

                var (method, path, body) = request.Value;

                if (method.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteHttpResponseAsync(stream, 204, "No Content", null, token).ConfigureAwait(false);
                    return;
                }

                if (method.Equals("GET", StringComparison.OrdinalIgnoreCase) &&
                    path.Equals("/v1/health", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteHttpResponseAsync(
                        stream,
                        200,
                        "OK",
                        "{\"ok\":true,\"app\":\"Presence\",\"version\":1}",
                        token).ConfigureAwait(false);
                    return;
                }

                if (method.Equals("GET", StringComparison.OrdinalIgnoreCase) &&
                    path.Equals("/v1/state", StringComparison.OrdinalIgnoreCase))
                {
                    var payload = StateProvider?.Invoke() ?? new { ok = true, app = "Presence", ready = false };
                    var json = JsonSerializer.Serialize(payload, StateJsonOptions);
                    await WriteHttpResponseAsync(stream, 200, "OK", json, token).ConfigureAwait(false);
                    return;
                }

                if (method.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
                    path.Equals("/v1/browser-state", StringComparison.OrdinalIgnoreCase))
                {
                    var ok = !string.IsNullOrWhiteSpace(body) && IngestJsonPayload(body);
                    if (ok)
                    {
                        await WriteHttpResponseAsync(stream, 200, "OK", "{\"ok\":true}", token).ConfigureAwait(false);
                    }
                    else
                    {
                        await WriteHttpResponseAsync(stream, 400, "Bad Request", "{\"ok\":false}", token).ConfigureAwait(false);
                    }

                    return;
                }

                await WriteHttpResponseAsync(stream, 404, "Not Found", "{\"ok\":false}", token).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private static async Task<(string Method, string Path, string Body)?> ReadHttpRequestAsync(
        NetworkStream stream,
        CancellationToken ct)
    {
        var buffer = new byte[4096];
        using var ms = new MemoryStream();
        var headerEnd = -1;

        while (headerEnd < 0 && ms.Length < 16 * 1024)
        {
            var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            ms.Write(buffer, 0, read);
            headerEnd = FindHeaderEnd(ms.GetBuffer(), (int)ms.Length);
        }

        if (headerEnd < 0)
        {
            return null;
        }

        var rawBytes = ms.GetBuffer();
        var headerText = Encoding.ASCII.GetString(rawBytes, 0, headerEnd);
        var lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0)
        {
            return null;
        }

        var requestParts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestParts.Length < 2)
        {
            return null;
        }

        var method = requestParts[0];
        var rawPath = requestParts[1];
        var qIdx = rawPath.IndexOf('?');
        var path = qIdx >= 0 ? rawPath[..qIdx] : rawPath;

        var contentLength = 0;
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            var headerName = lines[i][..colon].Trim();
            if (headerName.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                var valueStr = lines[i][(colon + 1)..].Trim();
                if (!int.TryParse(valueStr, out contentLength) || contentLength < 0 || contentLength > MaxBodyBytes)
                {
                    return null;
                }
            }
        }

        var bodyStart = headerEnd + 4;
        var alreadyReadBody = Math.Max(0, (int)ms.Length - bodyStart);
        var bodyBytes = new byte[contentLength];
        if (alreadyReadBody > 0)
        {
            var copyCount = Math.Min(alreadyReadBody, contentLength);
            Buffer.BlockCopy(rawBytes, bodyStart, bodyBytes, 0, copyCount);
            alreadyReadBody = copyCount;
        }

        while (alreadyReadBody < contentLength)
        {
            var read = await stream.ReadAsync(bodyBytes.AsMemory(alreadyReadBody, contentLength - alreadyReadBody), ct)
                .ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            alreadyReadBody += read;
        }

        var body = alreadyReadBody > 0 ? Encoding.UTF8.GetString(bodyBytes, 0, alreadyReadBody) : string.Empty;
        return (method, path, body);
    }

    private static int FindHeaderEnd(byte[] buffer, int length)
    {
        for (var i = 0; i <= length - 4; i++)
        {
            if (buffer[i] == '\r' &&
                buffer[i + 1] == '\n' &&
                buffer[i + 2] == '\r' &&
                buffer[i + 3] == '\n')
            {
                return i;
            }
        }

        return -1;
    }

    private static async Task WriteHttpResponseAsync(
        NetworkStream stream,
        int statusCode,
        string statusText,
        string? jsonBody,
        CancellationToken ct)
    {
        var bodyBytes = string.IsNullOrEmpty(jsonBody) ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(jsonBody);
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {statusCode} {statusText}\r\n");
        sb.Append("Access-Control-Allow-Origin: *\r\n");
        sb.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
        sb.Append("Access-Control-Allow-Headers: Content-Type\r\n");
        sb.Append("Access-Control-Allow-Private-Network: true\r\n");
        sb.Append("Connection: close\r\n");
        if (bodyBytes.Length > 0)
        {
            sb.Append("Content-Type: application/json; charset=utf-8\r\n");
        }

        sb.Append($"Content-Length: {bodyBytes.Length}\r\n\r\n");
        var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        if (bodyBytes.Length > 0)
        {
            await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
        }

        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static BrowserMediaInfo? ParseMedia(JsonElement root)
    {
        if (!root.TryGetProperty("media", out var mediaEl) || mediaEl.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var title = ReadString(mediaEl, "title");
        var showTitle = ReadString(mediaEl, "showTitle");
        var episodeLabel = ReadString(mediaEl, "episodeLabel");
        var description = ReadString(mediaEl, "description");
        var artist = ReadString(mediaEl, "artist");
        var isPlaying = ReadBool(mediaEl, "isPlaying");
        var isLive = ReadBool(mediaEl, "isLive");
        var positionSec = ReadDouble(mediaEl, "positionSeconds");
        var durationSec = ReadDouble(mediaEl, "durationSeconds");
        var playbackRate = ReadDouble(mediaEl, "playbackRate", 1.0);
        var seekSeq = (int)Math.Max(0, ReadDouble(mediaEl, "seekSeq"));

        if (string.IsNullOrWhiteSpace(title) &&
            string.IsNullOrWhiteSpace(showTitle) &&
            durationSec <= 0 &&
            positionSec <= 0)
        {
            return null;
        }

        var pos = TimeSpan.FromSeconds(Math.Max(0, positionSec));
        var dur = TimeSpan.FromSeconds(Math.Max(0, durationSec));
        if (dur > TimeSpan.Zero && pos > dur)
        {
            pos = dur;
        }

        return new BrowserMediaInfo(
            Title: title,
            Artist: artist,
            IsPlaying: isPlaying,
            Position: pos,
            Duration: dur,
            Subtitle: episodeLabel,
            Description: description,
            ShowTitle: showTitle,
            EpisodeLabel: episodeLabel,
            IsLive: isLive,
            PlaybackRate: playbackRate > 0 ? playbackRate : 1.0,
            SeekSequence: seekSeq,
            Source: "extension");
    }

    private static string ReadString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()?.Trim() ?? string.Empty
            : string.Empty;

    private static bool ReadBool(JsonElement el, string name) =>
        el.TryGetProperty(name, out var prop) &&
        (prop.ValueKind == JsonValueKind.True ||
         (prop.ValueKind == JsonValueKind.String && bool.TryParse(prop.GetString(), out var b) && b));

    private static double ReadDouble(JsonElement el, string name, double fallback = 0) =>
        el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var d)
            ? d
            : fallback;

    private static string NormalizeBrowserKey(string processName) => processName.Trim().ToLowerInvariant() switch
    {
        "edge" or "msedge" => "msedge",
        "chrome" => "chrome",
        "brave" => "brave",
        "opera" => "opera",
        "vivaldi" => "vivaldi",
        "firefox" => "firefox",
        "zen" => "zen",
        "arc" => "arc",
        _ => processName.Trim().ToLowerInvariant()
    };

    private static bool IsChromiumBrowser(string normalized) =>
        normalized is "chrome" or "msedge" or "brave" or "opera" or "vivaldi" or "arc";

    private static bool TitlesOverlap(string windowTitle, string tabTitle)
    {
        if (windowTitle.Contains(tabTitle, StringComparison.OrdinalIgnoreCase) ||
            tabTitle.Contains(windowTitle, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Compare first meaningful prefix (handles "YouTube" / "Netflix" / truncated titles).
        var prefixLen = Math.Min(16, Math.Min(windowTitle.Length, tabTitle.Length));
        return prefixLen >= 4 &&
               windowTitle[..prefixLen].Equals(tabTitle[..prefixLen], StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        try
        {
            _cts?.Cancel();
        }
        catch
        {
        }

        try
        {
            _listener?.Stop();
        }
        catch
        {
        }

        _listener = null;
        _cts?.Dispose();
        _cts = null;
    }
}
