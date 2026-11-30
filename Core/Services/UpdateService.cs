using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Presence.Core;

public enum UpdateStatus
{
    Idle,
    Checking,
    UpToDate,
    UpdateAvailable,
    Downloading,
    Installing,
    Error
}

public sealed record ReleaseInfo(
    Version Version,
    string TagName,
    string Title,
    string ReleaseNotes,
    string HtmlUrl,
    string DownloadUrl,
    string AssetName,
    long AssetSize,
    string? ExpectedSha256,
    DateTimeOffset? PublishedAt);

public sealed record UpdateState(
    UpdateStatus Status,
    Version CurrentVersion,
    ReleaseInfo? AvailableRelease,
    string StatusMessage,
    string DetailMessage,
    double ProgressPercent,
    bool IsIndeterminate,
    DateTimeOffset? LastCheckedUtc,
    bool CanCancel);

public sealed class UpdateService : IDisposable
{
    public const string RepoOwner = "iceefruit";
    public const string RepoName = "Discord-Activities";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";

    public static readonly TimeSpan PeriodicCheckInterval = TimeSpan.FromHours(6);
    public static readonly TimeSpan InitialCheckDelay = TimeSpan.FromSeconds(8);

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private readonly AppConfig _config;
    private readonly Action<AppConfig> _onConfigChanged;
    private readonly SemaphoreSlim _operationLock = new(1, 1);

    private CancellationTokenSource? _backgroundCts;
    private CancellationTokenSource? _downloadCts;
    private string? _cachedETag;
    private ReleaseInfo? _cachedRelease;
    private UpdateState _currentState;
    private bool _disposed;

    public event Action<UpdateState>? StateChanged;
    public event Action<string, ReleaseInfo>? DownloadedUpdateReady;

    public UpdateService(AppConfig config, Action<AppConfig> onConfigChanged)
    {
        _config = config;
        _onConfigChanged = onConfigChanged;
        _currentState = new UpdateState(
            UpdateStatus.Idle,
            InstallManager.CurrentVersion,
            null,
            $"Presence {InstallManager.CurrentVersionTag}",
            FormatLastChecked(_config.LastUpdateCheckUtc),
            0,
            false,
            _config.LastUpdateCheckUtc,
            false);
    }

    public UpdateState CurrentState => _currentState;

    public void StartBackgroundChecks()
    {
        if (_disposed || _backgroundCts is not null)
        {
            return;
        }

        CleanUpStaleDownloads();
        _backgroundCts = new CancellationTokenSource();
        var ct = _backgroundCts.Token;
        _ = RunBackgroundLoopAsync(ct);
    }

    public void StopBackgroundChecks()
    {
        _backgroundCts?.Cancel();
        _backgroundCts?.Dispose();
        _backgroundCts = null;
    }

    public void SetAutoUpdate(bool enabled)
    {
        if (enabled &&
            _currentState.Status == UpdateStatus.UpdateAvailable &&
            _currentState.AvailableRelease is { } release &&
            !InstallManager.IsRunningFromDevelopmentBuild())
        {
            _ = DownloadAndPrepareUpdateAsync(release);
        }
    }

    public async Task CheckForUpdatesAsync(bool userInitiated, CancellationToken ct = default)
    {
        if (_disposed)
        {
            return;
        }

        if (!await _operationLock.WaitAsync(0, ct))
        {
            return;
        }

        ReleaseInfo? releaseToAutoDownload = null;
        try
        {
            PublishState(new UpdateState(
                UpdateStatus.Checking,
                InstallManager.CurrentVersion,
                _currentState.AvailableRelease,
                "Checking for updates...",
                $"Contacting GitHub Releases ({RepoOwner}/{RepoName})...",
                0,
                IsIndeterminate: true,
                _config.LastUpdateCheckUtc,
                CanCancel: false));

            using var apiCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            apiCts.CancelAfter(TimeSpan.FromSeconds(20));

            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            if (!string.IsNullOrEmpty(_cachedETag))
            {
                request.Headers.IfNoneMatch.ParseAdd(_cachedETag);
            }

            using var response = await SharedHttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, apiCts.Token);

            ReleaseInfo? latest;
            if (response.StatusCode == HttpStatusCode.NotModified && _cachedRelease is not null)
            {
                latest = _cachedRelease;
            }
            else if (response.StatusCode == HttpStatusCode.NotFound)
            {
                latest = null;
            }
            else if (response.StatusCode == HttpStatusCode.Forbidden || response.StatusCode == (HttpStatusCode)429)
            {
                throw new HttpRequestException("GitHub API rate limit reached. Try again later.", null, response.StatusCode);
            }
            else
            {
                response.EnsureSuccessStatusCode();
                if (response.Headers.ETag is { } etag)
                {
                    _cachedETag = etag.ToString();
                }

                var json = await response.Content.ReadAsStringAsync(apiCts.Token);
                latest = ParseLatestReleaseJson(json);
                _cachedRelease = latest;
            }

            var checkedAt = DateTimeOffset.UtcNow;
            _config.LastUpdateCheckUtc = checkedAt;
            _onConfigChanged(_config);

            if (latest is null)
            {
                PublishState(new UpdateState(
                    UpdateStatus.UpToDate,
                    InstallManager.CurrentVersion,
                    null,
                    $"Presence {InstallManager.CurrentVersionTag} is up to date",
                    FormatLastChecked(checkedAt),
                    0,
                    false,
                    checkedAt,
                    false));
                return;
            }

            if (latest.Version > InstallManager.CurrentVersion)
            {
                PublishState(new UpdateState(
                    UpdateStatus.UpdateAvailable,
                    InstallManager.CurrentVersion,
                    latest,
                    $"Update available: {latest.TagName}",
                    BuildReleaseDetail(latest),
                    0,
                    false,
                    checkedAt,
                    false));

                if (!userInitiated &&
                    _config.AutoUpdate &&
                    !InstallManager.IsRunningFromDevelopmentBuild() &&
                    !string.Equals(_config.SkippedUpdateVersion, latest.TagName, StringComparison.OrdinalIgnoreCase))
                {
                    releaseToAutoDownload = latest;
                }
            }
            else
            {
                PublishState(new UpdateState(
                    UpdateStatus.UpToDate,
                    InstallManager.CurrentVersion,
                    null,
                    $"Presence {InstallManager.CurrentVersionTag} is up to date",
                    FormatLastChecked(checkedAt),
                    0,
                    false,
                    checkedAt,
                    false));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (userInitiated || _currentState.Status == UpdateStatus.Error)
            {
                PublishState(new UpdateState(
                    UpdateStatus.Error,
                    InstallManager.CurrentVersion,
                    _currentState.AvailableRelease,
                    "Could not check for updates",
                    SimplifyError(ex),
                    0,
                    false,
                    _config.LastUpdateCheckUtc,
                    false));
            }
            else
            {
                PublishState(_currentState with
                {
                    Status = _currentState.AvailableRelease is not null ? UpdateStatus.UpdateAvailable : UpdateStatus.Idle,
                    IsIndeterminate = false
                });
            }
        }
        finally
        {
            _operationLock.Release();
        }

        if (releaseToAutoDownload is not null && !ct.IsCancellationRequested)
        {
            await DownloadAndPrepareUpdateAsync(releaseToAutoDownload, ct);
        }
    }

    public async Task DownloadAndPrepareUpdateAsync(ReleaseInfo? target = null, CancellationToken ct = default)
    {
        if (_disposed)
        {
            return;
        }

        var release = target ?? _currentState.AvailableRelease;
        if (release is null || string.IsNullOrWhiteSpace(release.DownloadUrl))
        {
            return;
        }

        if (!await _operationLock.WaitAsync(0, ct))
        {
            return;
        }

        CancellationTokenSource? linkedCts = null;
        string? partPath = null;
        try
        {
            _downloadCts?.Cancel();
            _downloadCts?.Dispose();
            _downloadCts = new CancellationTokenSource();
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _downloadCts.Token);
            var downloadToken = linkedCts.Token;

            Directory.CreateDirectory(InstallManager.UpdatesDirectory);
            var safeVer = InstallManager.FormatVersion(release.Version);
            var finalPath = Path.Combine(InstallManager.UpdatesDirectory, $"Presence-{safeVer}.exe");
            partPath = finalPath + ".part";

            if (File.Exists(partPath))
            {
                File.Delete(partPath);
            }

            PublishState(new UpdateState(
                UpdateStatus.Downloading,
                InstallManager.CurrentVersion,
                release,
                $"Downloading {release.TagName}...",
                "Connecting to GitHub...",
                0,
                IsIndeterminate: release.AssetSize <= 0,
                _config.LastUpdateCheckUtc,
                CanCancel: true));

            using var response = await SharedHttpClient.GetAsync(
                release.DownloadUrl,
                HttpCompletionOption.ResponseHeadersRead,
                downloadToken);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength ?? release.AssetSize;
            var buffer = new byte[65536];
            long receivedBytes = 0;
            var uiTimer = Stopwatch.StartNew();

            await using (var sourceStream = await response.Content.ReadAsStreamAsync(downloadToken))
            await using (var fileStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length, useAsync: true))
            {
                while (true)
                {
                    var read = await sourceStream.ReadAsync(buffer, downloadToken);
                    if (read <= 0)
                    {
                        break;
                    }

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), downloadToken);
                    receivedBytes += read;

                    if (uiTimer.ElapsedMilliseconds >= 80)
                    {
                        uiTimer.Restart();
                        var percent = totalBytes > 0
                            ? Math.Clamp((receivedBytes * 100.0) / totalBytes, 0.0, 99.0)
                            : 0.0;
                        var detail = totalBytes > 0
                            ? $"{receivedBytes / 1048576.0:0.0} / {totalBytes / 1048576.0:0.0} MB ({percent:0}%)"
                            : $"{receivedBytes / 1048576.0:0.0} MB downloaded";

                        PublishState(new UpdateState(
                            UpdateStatus.Downloading,
                            InstallManager.CurrentVersion,
                            release,
                            $"Downloading {release.TagName}...",
                            detail,
                            percent,
                            IsIndeterminate: totalBytes <= 0,
                            _config.LastUpdateCheckUtc,
                            CanCancel: true));
                    }
                }

                await fileStream.FlushAsync(downloadToken);
            }

            PublishState(new UpdateState(
                UpdateStatus.Installing,
                InstallManager.CurrentVersion,
                release,
                $"Verifying {release.TagName}...",
                "Checking executable integrity...",
                99,
                IsIndeterminate: false,
                _config.LastUpdateCheckUtc,
                CanCancel: false));

            await InstallManager.ValidateExecutableAsync(partPath, release.AssetSize, release.ExpectedSha256, downloadToken);

            if (File.Exists(finalPath))
            {
                File.Delete(finalPath);
            }

            File.Move(partPath, finalPath, overwrite: true);
            partPath = null;

            PublishState(new UpdateState(
                UpdateStatus.Installing,
                InstallManager.CurrentVersion,
                release,
                $"Installing Presence {release.TagName}...",
                "Launching updater...",
                100,
                IsIndeterminate: false,
                _config.LastUpdateCheckUtc,
                CanCancel: false));

            DownloadedUpdateReady?.Invoke(finalPath, release);
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(partPath);
            PublishState(new UpdateState(
                UpdateStatus.UpdateAvailable,
                InstallManager.CurrentVersion,
                release,
                $"Update available: {release.TagName}",
                "Download cancelled.",
                0,
                false,
                _config.LastUpdateCheckUtc,
                false));
        }
        catch (Exception ex)
        {
            TryDeleteFile(partPath);
            PublishState(new UpdateState(
                UpdateStatus.Error,
                InstallManager.CurrentVersion,
                release,
                $"Failed to download {release.TagName}",
                SimplifyError(ex),
                0,
                false,
                _config.LastUpdateCheckUtc,
                false));
        }
        finally
        {
            linkedCts?.Dispose();
            _downloadCts?.Dispose();
            _downloadCts = null;
            _operationLock.Release();
        }
    }

    public void CancelDownload()
    {
        try
        {
            _downloadCts?.Cancel();
        }
        catch
        {
        }
    }

    public void CleanUpStaleDownloads()
    {
        try
        {
            if (!Directory.Exists(InstallManager.UpdatesDirectory))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(InstallManager.UpdatesDirectory, "*.part"))
            {
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddHours(-1))
                {
                    TryDeleteFile(file);
                }
            }
        }
        catch
        {
        }
    }

    public static ReleaseInfo? ParseLatestReleaseJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
        {
            return null;
        }

        if (root.TryGetProperty("prerelease", out var preProp) && preProp.ValueKind == JsonValueKind.True)
        {
            return null;
        }

        var tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? string.Empty : string.Empty;
        if (!InstallManager.TryParseVersion(tagName, out var version))
        {
            return null;
        }

        if (!root.TryGetProperty("assets", out var assetsProp) || assetsProp.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        JsonElement? selectedAsset = null;
        JsonElement? fallbackExe = null;

        foreach (var asset in assetsProp.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? string.Empty : string.Empty;
            if (string.Equals(name, "Presence.exe", StringComparison.OrdinalIgnoreCase))
            {
                selectedAsset = asset;
                break;
            }

            if (fallbackExe is null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                fallbackExe = asset;
            }
        }

        var chosen = selectedAsset ?? fallbackExe;
        if (chosen is null)
        {
            return null;
        }

        var chosenEl = chosen.Value;
        var downloadUrl = chosenEl.TryGetProperty("browser_download_url", out var urlProp)
            ? urlProp.GetString() ?? string.Empty
            : string.Empty;
        if (string.IsNullOrWhiteSpace(downloadUrl))
        {
            return null;
        }

        var assetName = chosenEl.TryGetProperty("name", out var chosenNameProp)
            ? chosenNameProp.GetString() ?? "Presence.exe"
            : "Presence.exe";
        var assetSize = chosenEl.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out var size)
            ? size
            : 0L;
        var digest = chosenEl.TryGetProperty("digest", out var digestProp)
            ? digestProp.GetString()
            : null;

        var title = root.TryGetProperty("name", out var titleProp) && !string.IsNullOrWhiteSpace(titleProp.GetString())
            ? titleProp.GetString()!
            : tagName;
        var htmlUrl = root.TryGetProperty("html_url", out var htmlProp)
            ? htmlProp.GetString() ?? ReleasesPageUrl
            : ReleasesPageUrl;
        var rawBody = root.TryGetProperty("body", out var bodyProp)
            ? bodyProp.GetString() ?? string.Empty
            : string.Empty;
        DateTimeOffset? publishedAt = null;
        if (root.TryGetProperty("published_at", out var pubProp) &&
            DateTimeOffset.TryParse(pubProp.GetString(), out var parsedPub))
        {
            publishedAt = parsedPub;
        }

        return new ReleaseInfo(
            version,
            InstallManager.FormatVersionTag(version),
            title,
            FormatReleaseNotes(rawBody),
            htmlUrl,
            downloadUrl,
            assetName,
            assetSize,
            digest,
            publishedAt);
    }

    private async Task RunBackgroundLoopAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(InitialCheckDelay, ct);
            while (!ct.IsCancellationRequested)
            {
                await CheckForUpdatesAsync(userInitiated: false, ct);
                await Task.Delay(PeriodicCheckInterval, ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void PublishState(UpdateState next)
    {
        _currentState = next;
        StateChanged?.Invoke(next);
    }

    private static string BuildReleaseDetail(ReleaseInfo release)
    {
        var sizePart = release.AssetSize > 0 ? $"{release.AssetSize / 1048576.0:0.1} MB" : string.Empty;
        if (!string.IsNullOrEmpty(sizePart) && release.PublishedAt is { } published)
        {
            return $"{sizePart} · Released {published.ToLocalTime():MMM d, yyyy}";
        }

        if (!string.IsNullOrEmpty(sizePart))
        {
            return sizePart;
        }

        return release.PublishedAt is { } pub ? $"Released {pub.ToLocalTime():MMM d, yyyy}" : "Ready to download";
    }

    private static string FormatLastChecked(DateTimeOffset? checkedAt)
    {
        if (checkedAt is null)
        {
            return "Not checked yet";
        }

        var age = DateTimeOffset.UtcNow - checkedAt.Value;
        if (age < TimeSpan.FromMinutes(1))
        {
            return "Last checked just now";
        }

        if (age < TimeSpan.FromHours(1))
        {
            return $"Last checked {(int)age.TotalMinutes}m ago";
        }

        if (age < TimeSpan.FromDays(1))
        {
            return $"Last checked {(int)age.TotalHours}h ago";
        }

        return $"Last checked {checkedAt.Value.ToLocalTime():MMM d, h:mm tt}";
    }

    private static string FormatReleaseNotes(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var lines = raw.Replace("\r\n", "\n").Split('\n');
        var sb = new StringBuilder();
        var kept = 0;

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                continue;
            }

            if (trimmed.StartsWith("## Downloads", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            if (trimmed.StartsWith('#'))
            {
                trimmed = trimmed.TrimStart('#', ' ');
            }

            trimmed = trimmed.Replace("**", string.Empty).Replace("`", string.Empty);

            if (sb.Length > 0)
            {
                sb.AppendLine();
            }

            sb.Append(trimmed);
            kept++;
            if (kept >= 6 || sb.Length >= 420)
            {
                break;
            }
        }

        var result = sb.ToString().Trim();
        return result.Length > 450 ? result[..447] + "..." : result;
    }

    private static string SimplifyError(Exception ex) => ex switch
    {
        TaskCanceledException => "Request timed out.",
        HttpRequestException httpEx when httpEx.StatusCode == HttpStatusCode.Forbidden => "GitHub API rate limit reached. Try again later.",
        HttpRequestException => "Unable to reach GitHub. Check your internet connection.",
        InvalidDataException dataEx => dataEx.Message,
        _ => ex.Message
    };

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("Presence", InstallManager.FormatVersion(InstallManager.CurrentVersion)));
        client.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopBackgroundChecks();
        CancelDownload();
        _downloadCts?.Dispose();
        _operationLock.Dispose();
    }
}
