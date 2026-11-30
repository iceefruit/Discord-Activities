using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Presence.Core;

[Flags]
public enum SteamGameSource
{
    None = 0,
    Installed = 1,
    LuaTools = 2,
    Owned = 4
}

public sealed record SteamGameEntry(
    uint AppId,
    string Name,
    string Type,
    SteamGameSource Sources,
    bool IsInstalled,
    string InstallPath,
    string InstallDirName,
    long SizeOnDiskBytes,
    long LastPlayedUnix,
    string HeaderImageUrl,
    string IconHash,
    IReadOnlyList<string> LaunchExecutables)
{
    public bool IsLuaTools => Sources.HasFlag(SteamGameSource.LuaTools);
    public bool IsOwned => Sources.HasFlag(SteamGameSource.Owned);
    public string FormattedSize => FormatBytes(SizeOnDiskBytes);

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0)
        {
            return string.Empty;
        }

        const double kb = 1024.0;
        const double mb = kb * 1024.0;
        const double gb = mb * 1024.0;

        if (bytes >= gb)
        {
            return $"{bytes / gb:0.1} GB";
        }

        if (bytes >= mb)
        {
            return $"{bytes / mb:0} MB";
        }

        return $"{Math.Max(1, bytes / kb):0} KB";
    }
}

public sealed record SteamLibrarySnapshot(
    string SteamPath,
    bool IsSteamFound,
    IReadOnlyList<SteamGameEntry> Games,
    int TotalCount,
    int InstalledCount,
    int LuaToolsCount,
    int OwnedCount,
    DateTimeOffset ScannedUtc)
{
    public static readonly SteamLibrarySnapshot Empty = new(
        string.Empty,
        false,
        Array.Empty<SteamGameEntry>(),
        0,
        0,
        0,
        0,
        DateTimeOffset.MinValue);
}

public sealed partial class SteamLibraryService
{
    private static readonly HashSet<string> GenericExecutableStems = new(StringComparer.OrdinalIgnoreCase)
    {
        "launcher",
        "setup",
        "crashhandler",
        "unitycrashhandler64",
        "unitycrashhandler32",
        "dotnet",
        "vcredist",
        "dxsetup",
        "ue4prereqsetup_x64",
        "steam",
        "steamwebhelper",
        "redist",
        "uninstall",
        "config",
        "settings",
        "updater",
        "bootstrapper",
        "eac_launcher",
        "start_protected_game"
    };

    private static readonly HashSet<uint> InternalSteamAppIds = [7, 8, 228980];

    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    private SteamLibrarySnapshot _snapshot = SteamLibrarySnapshot.Empty;
    private Dictionary<uint, SteamAppMetadata> _appInfoCache = new();
    private string _cachedAppInfoPath = string.Empty;
    private DateTime _cachedAppInfoWriteUtc = DateTime.MinValue;
    private long _cachedAppInfoLength = -1;

    private Dictionary<uint, SteamGameEntry> _byAppId = new();
    private List<(string Prefix, SteamGameEntry Game)> _installedDirPrefixes = [];
    private Dictionary<string, SteamGameEntry> _byLaunchExe = new(StringComparer.OrdinalIgnoreCase);

    public event Action<SteamLibrarySnapshot>? LibraryUpdated;

    public SteamLibrarySnapshot CurrentSnapshot
    {
        get
        {
            lock (_stateLock)
            {
                return _snapshot;
            }
        }
    }

    public static bool IsSteamClientProcess(string? processName) =>
        !string.IsNullOrWhiteSpace(processName) &&
        (string.Equals(processName, "steam", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(processName, "steamwebhelper", StringComparison.OrdinalIgnoreCase));

    public static uint ReadRunningAppIdFromRegistry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var raw = key?.GetValue("RunningAppID");
            return raw switch
            {
                int i when i > 0 => (uint)i,
                uint u when u > 0 => u,
                long l when l > 0 && l <= uint.MaxValue => (uint)l,
                string s when uint.TryParse(s, out var parsed) => parsed,
                _ => 0
            };
        }
        catch
        {
            return 0;
        }
    }

    public static string ResolveSteamPath(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            var trimmed = customPath.Trim();
            if (Directory.Exists(trimmed))
            {
                return trimmed;
            }
        }

        var fromHkcu = ReadRegistryPath(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
        if (!string.IsNullOrEmpty(fromHkcu))
        {
            return fromHkcu;
        }

        var fromWow64 = ReadRegistryPath(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
        if (!string.IsNullOrEmpty(fromWow64))
        {
            return fromWow64;
        }

        var fromHklm = ReadRegistryPath(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");
        if (!string.IsNullOrEmpty(fromHklm))
        {
            return fromHklm;
        }

        string[] fallbacks =
        [
            @"C:\Program Files (x86)\Steam",
            @"C:\Program Files\Steam"
        ];

        foreach (var candidate in fallbacks)
        {
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return string.Empty;
    }

    public async Task<SteamLibrarySnapshot> RefreshAsync(SteamSettings settings, CancellationToken ct = default)
    {
        await _refreshGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var snapshot = await Task.Run(() => BuildAndCommitSnapshot(settings), ct).ConfigureAwait(false);
            LibraryUpdated?.Invoke(snapshot);
            return snapshot;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    public SteamLibrarySnapshot Refresh(SteamSettings settings)
    {
        _refreshGate.Wait();
        try
        {
            var snapshot = BuildAndCommitSnapshot(settings);
            LibraryUpdated?.Invoke(snapshot);
            return snapshot;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    public SteamGameEntry? TryGetGameById(uint appId)
    {
        if (appId == 0)
        {
            return null;
        }

        lock (_stateLock)
        {
            if (_byAppId.TryGetValue(appId, out var existing))
            {
                return existing;
            }

            if (_appInfoCache.TryGetValue(appId, out var meta) &&
                !IsInternalSteamApp(appId, meta.Type))
            {
                return CreateEntryFromMetadata(appId, meta, SteamGameSource.None);
            }
        }

        return null;
    }

    public SteamGameEntry? TryMatchWindowToSteamGame(ForegroundWindowInfo win)
    {
        if (win is null)
        {
            return null;
        }

        List<(string Prefix, SteamGameEntry Game)> prefixes;
        Dictionary<string, SteamGameEntry> byLaunchExe;
        Dictionary<uint, SteamGameEntry> byAppId;

        lock (_stateLock)
        {
            prefixes = _installedDirPrefixes;
            byLaunchExe = _byLaunchExe;
            byAppId = _byAppId;
        }

        if (!string.IsNullOrWhiteSpace(win.ExecutablePath))
        {
            var normalizedExe = NormalizePath(win.ExecutablePath);

            foreach (var (prefix, game) in prefixes)
            {
                if (normalizedExe.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return game;
                }
            }

            const string marker = @"\steamapps\common\";
            var markerIdx = normalizedExe.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (markerIdx >= 0)
            {
                var afterMarker = normalizedExe[(markerIdx + marker.Length)..];
                var slashIdx = afterMarker.IndexOf('\\');
                var folderName = slashIdx > 0 ? afterMarker[..slashIdx] : afterMarker;
                if (!string.IsNullOrWhiteSpace(folderName))
                {
                    foreach (var game in byAppId.Values)
                    {
                        if (string.Equals(game.InstallDirName, folderName, StringComparison.OrdinalIgnoreCase))
                        {
                            return game;
                        }
                    }

                    return new SteamGameEntry(
                        AppId: 0,
                        Name: folderName,
                        Type: "Game",
                        Sources: SteamGameSource.Installed,
                        IsInstalled: true,
                        InstallPath: normalizedExe[..(markerIdx + marker.Length + folderName.Length)],
                        InstallDirName: folderName,
                        SizeOnDiskBytes: 0,
                        LastPlayedUnix: 0,
                        HeaderImageUrl: ConfigStore.SteamIconUrl,
                        IconHash: string.Empty,
                        LaunchExecutables: Array.Empty<string>());
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(win.ProcessName) &&
            byLaunchExe.TryGetValue(win.ProcessName, out var exeMatch))
        {
            return exeMatch;
        }

        return null;
    }

    private SteamLibrarySnapshot BuildAndCommitSnapshot(SteamSettings settings)
    {
        var steamPath = ResolveSteamPath(settings.CustomSteamPath);
        if (string.IsNullOrEmpty(steamPath))
        {
            var empty = new SteamLibrarySnapshot(
                string.Empty,
                false,
                Array.Empty<SteamGameEntry>(),
                0,
                0,
                0,
                0,
                DateTimeOffset.UtcNow);

            lock (_stateLock)
            {
                _snapshot = empty;
                _byAppId = new Dictionary<uint, SteamGameEntry>();
                _installedDirPrefixes = [];
                _byLaunchExe = new Dictionary<string, SteamGameEntry>(StringComparer.OrdinalIgnoreCase);
            }

            return empty;
        }

        var appInfo = LoadOrReuseAppInfo(steamPath);
        var libraryFolders = DiscoverLibraryFolders(steamPath);
        var merged = new Dictionary<uint, MutableGameRecord>();

        static MutableGameRecord GetOrCreate(Dictionary<uint, MutableGameRecord> map, uint appId)
        {
            if (!map.TryGetValue(appId, out var rec))
            {
                rec = new MutableGameRecord(appId);
                map[appId] = rec;
            }

            return rec;
        }

        // 1. Installed games from appmanifest_*.acf
        foreach (var libFolder in libraryFolders)
        {
            var steamAppsDir = Path.Combine(libFolder, "steamapps");
            if (!Directory.Exists(steamAppsDir))
            {
                continue;
            }

            IEnumerable<string> manifests;
            try
            {
                manifests = Directory.EnumerateFiles(steamAppsDir, "appmanifest_*.acf");
            }
            catch
            {
                continue;
            }

            foreach (var acfPath in manifests)
            {
                var manifest = ParseAppManifest(acfPath);
                if (manifest is null || manifest.AppId == 0)
                {
                    continue;
                }

                var rec = GetOrCreate(merged, manifest.AppId);
                rec.Sources |= SteamGameSource.Installed;
                rec.IsInstalled = true;

                if (!string.IsNullOrWhiteSpace(manifest.Name))
                {
                    rec.AcfName = manifest.Name;
                }

                if (!string.IsNullOrWhiteSpace(manifest.InstallDir))
                {
                    rec.InstallDirName = manifest.InstallDir;
                    rec.InstallPath = Path.Combine(steamAppsDir, "common", manifest.InstallDir);
                }

                if (manifest.SizeOnDiskBytes > rec.SizeOnDiskBytes)
                {
                    rec.SizeOnDiskBytes = manifest.SizeOnDiskBytes;
                }

                if (manifest.LastPlayedUnix > rec.LastPlayedUnix)
                {
                    rec.LastPlayedUnix = manifest.LastPlayedUnix;
                }
            }
        }

        // 2. LuaTools / SteamTools plugin manifests (*.lua, *.st)
        if (settings.IncludeLuaTools)
        {
            ScanLuaPluginDirectory(Path.Combine(steamPath, "config", "stplug-in"), includeStFiles: true, merged, GetOrCreate);
            ScanLuaPluginDirectory(Path.Combine(steamPath, "config", "lua"), includeStFiles: false, merged, GetOrCreate);
        }

        // 3. Local Steam account userdata & registry games
        ScanLocalConfigUsers(steamPath, merged, GetOrCreate);
        ScanRegistryApps(merged, GetOrCreate);

        // 4. Merge metadata & filter internal config entries
        var games = new List<SteamGameEntry>(merged.Count);
        var byAppId = new Dictionary<uint, SteamGameEntry>(merged.Count);
        var dirPrefixes = new List<(string Prefix, SteamGameEntry Game)>();
        var launchExeCounts = new Dictionary<string, List<SteamGameEntry>>(StringComparer.OrdinalIgnoreCase);

        foreach (var rec in merged.Values)
        {
            appInfo.TryGetValue(rec.AppId, out var meta);
            var rawType = meta?.Type ?? string.Empty;
            if (IsInternalSteamApp(rec.AppId, rawType))
            {
                continue;
            }

            var resolvedName = FirstNonEmpty(rec.AcfName, meta?.Name, rec.RegistryName) ?? $"Steam App {rec.AppId}";
            var resolvedType = NormalizeAppType(rawType);
            var installDirName = FirstNonEmpty(rec.InstallDirName, meta?.InstallDir) ?? string.Empty;
            var installPath = rec.InstallPath;
            if (string.IsNullOrWhiteSpace(installPath) && rec.IsInstalled && !string.IsNullOrWhiteSpace(installDirName))
            {
                installPath = Path.Combine(steamPath, "steamapps", "common", installDirName);
            }

            var headerUrl = BuildHeaderImageUrl(rec.AppId, meta);
            var launchExes = meta?.LaunchExecutables ?? Array.Empty<string>();

            var entry = new SteamGameEntry(
                AppId: rec.AppId,
                Name: resolvedName,
                Type: resolvedType,
                Sources: rec.Sources,
                IsInstalled: rec.IsInstalled,
                InstallPath: installPath,
                InstallDirName: installDirName,
                SizeOnDiskBytes: rec.SizeOnDiskBytes,
                LastPlayedUnix: rec.LastPlayedUnix,
                HeaderImageUrl: headerUrl,
                IconHash: meta?.IconHash ?? string.Empty,
                LaunchExecutables: launchExes);

            games.Add(entry);
            byAppId[entry.AppId] = entry;

            if (entry.IsInstalled && !string.IsNullOrWhiteSpace(entry.InstallPath))
            {
                var normalizedPrefix = EnsureTrailingBackslash(NormalizePath(entry.InstallPath));
                dirPrefixes.Add((normalizedPrefix, entry));

                foreach (var exe in entry.LaunchExecutables)
                {
                    if (GenericExecutableStems.Contains(exe))
                    {
                        continue;
                    }

                    if (!launchExeCounts.TryGetValue(exe, out var list))
                    {
                        list = [];
                        launchExeCounts[exe] = list;
                    }

                    list.Add(entry);
                }
            }
        }

        games.Sort(static (a, b) =>
        {
            var installedCmp = b.IsInstalled.CompareTo(a.IsInstalled);
            if (installedCmp != 0)
            {
                return installedCmp;
            }

            if (a.IsInstalled)
            {
                var playedCmp = b.LastPlayedUnix.CompareTo(a.LastPlayedUnix);
                if (playedCmp != 0)
                {
                    return playedCmp;
                }
            }

            var nameCmp = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            return nameCmp != 0 ? nameCmp : a.AppId.CompareTo(b.AppId);
        });

        dirPrefixes.Sort(static (a, b) => b.Prefix.Length.CompareTo(a.Prefix.Length));

        var uniqueExeMap = new Dictionary<string, SteamGameEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in launchExeCounts)
        {
            if (kv.Value.Count == 1)
            {
                uniqueExeMap[kv.Key] = kv.Value[0];
            }
        }

        var installedCount = 0;
        var luaToolsCount = 0;
        var ownedCount = 0;
        foreach (var g in games)
        {
            if (g.IsInstalled) installedCount++;
            if (g.IsLuaTools) luaToolsCount++;
            if (g.IsOwned) ownedCount++;
        }

        var snapshot = new SteamLibrarySnapshot(
            SteamPath: steamPath,
            IsSteamFound: true,
            Games: games,
            TotalCount: games.Count,
            InstalledCount: installedCount,
            LuaToolsCount: luaToolsCount,
            OwnedCount: ownedCount,
            ScannedUtc: DateTimeOffset.UtcNow);

        lock (_stateLock)
        {
            _snapshot = snapshot;
            _byAppId = byAppId;
            _installedDirPrefixes = dirPrefixes;
            _byLaunchExe = uniqueExeMap;
        }

        return snapshot;
    }

    private Dictionary<uint, SteamAppMetadata> LoadOrReuseAppInfo(string steamPath)
    {
        var appInfoPath = Path.Combine(steamPath, "appcache", "appinfo.vdf");
        if (!File.Exists(appInfoPath))
        {
            return new Dictionary<uint, SteamAppMetadata>();
        }

        try
        {
            var info = new FileInfo(appInfoPath);
            lock (_stateLock)
            {
                if (string.Equals(_cachedAppInfoPath, appInfoPath, StringComparison.OrdinalIgnoreCase) &&
                    _cachedAppInfoWriteUtc == info.LastWriteTimeUtc &&
                    _cachedAppInfoLength == info.Length &&
                    _appInfoCache.Count > 0)
                {
                    return _appInfoCache;
                }
            }

            var parsed = SteamAppInfoParser.Parse(appInfoPath);
            lock (_stateLock)
            {
                _cachedAppInfoPath = appInfoPath;
                _cachedAppInfoWriteUtc = info.LastWriteTimeUtc;
                _cachedAppInfoLength = info.Length;
                _appInfoCache = parsed;
            }

            return parsed;
        }
        catch
        {
            lock (_stateLock)
            {
                return _appInfoCache;
            }
        }
    }

    private static List<string> DiscoverLibraryFolders(string steamPath)
    {
        var folders = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddFolder(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var normalized = NormalizePath(path).TrimEnd('\\');
            if (Directory.Exists(normalized) && seen.Add(normalized))
            {
                folders.Add(normalized);
            }
        }

        AddFolder(steamPath);

        var vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        var content = ReadAllTextShared(vdfPath);
        if (!string.IsNullOrEmpty(content))
        {
            foreach (Match match in LibraryFolderPathRegex().Matches(content))
            {
                var rawPath = match.Groups[1].Value.Replace(@"\\", @"\");
                AddFolder(rawPath);
            }
        }

        return folders;
    }

    private static AcfManifest? ParseAppManifest(string acfPath)
    {
        var text = ReadAllTextShared(acfPath);
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        uint appId = 0;
        var name = string.Empty;
        var installDir = string.Empty;
        long sizeOnDisk = 0;
        long lastPlayed = 0;

        foreach (var rawLine in text.AsSpan().EnumerateLines())
        {
            if (!TryParseKeyValueLine(rawLine, out var key, out var value))
            {
                continue;
            }

            if (key.Equals("appid", StringComparison.OrdinalIgnoreCase))
            {
                uint.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out appId);
            }
            else if (key.Equals("name", StringComparison.OrdinalIgnoreCase))
            {
                name = value.ToString();
            }
            else if (key.Equals("installdir", StringComparison.OrdinalIgnoreCase))
            {
                installDir = value.ToString();
            }
            else if (key.Equals("SizeOnDisk", StringComparison.OrdinalIgnoreCase))
            {
                long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out sizeOnDisk);
            }
            else if (key.Equals("LastPlayed", StringComparison.OrdinalIgnoreCase))
            {
                long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out lastPlayed);
            }
        }

        return appId > 0
            ? new AcfManifest(appId, name, installDir, sizeOnDisk, lastPlayed)
            : null;
    }

    private static void ScanLuaPluginDirectory(
        string directory,
        bool includeStFiles,
        Dictionary<uint, MutableGameRecord> merged,
        Func<Dictionary<uint, MutableGameRecord>, uint, MutableGameRecord> getOrCreate)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(directory);
        }
        catch
        {
            return;
        }

        foreach (var file in files)
        {
            var ext = Path.GetExtension(file);
            var isValidExt = ext.Equals(".lua", StringComparison.OrdinalIgnoreCase) ||
                             (includeStFiles && ext.Equals(".st", StringComparison.OrdinalIgnoreCase));
            if (!isValidExt)
            {
                continue;
            }

            var stem = Path.GetFileNameWithoutExtension(file);
            if (uint.TryParse(stem, NumberStyles.Integer, CultureInfo.InvariantCulture, out var appId) && appId > 0)
            {
                var rec = getOrCreate(merged, appId);
                rec.Sources |= SteamGameSource.LuaTools;
            }
        }
    }

    private static void ScanLocalConfigUsers(
        string steamPath,
        Dictionary<uint, MutableGameRecord> merged,
        Func<Dictionary<uint, MutableGameRecord>, uint, MutableGameRecord> getOrCreate)
    {
        var userDataDir = Path.Combine(steamPath, "userdata");
        if (!Directory.Exists(userDataDir))
        {
            return;
        }

        IEnumerable<string> userDirs;
        try
        {
            userDirs = Directory.EnumerateDirectories(userDataDir);
        }
        catch
        {
            return;
        }

        foreach (var userDir in userDirs)
        {
            var localConfigPath = Path.Combine(userDir, "config", "localconfig.vdf");
            var text = ReadAllTextShared(localConfigPath);
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            var appsMatch = AppsSectionRegex().Match(text);
            if (!appsMatch.Success)
            {
                continue;
            }

            var depth = 0;
            uint currentAppId = 0;

            foreach (var rawLine in text.AsSpan(appsMatch.Index + appsMatch.Length - 1).EnumerateLines())
            {
                var trimmed = rawLine.Trim();
                if (trimmed.IsEmpty)
                {
                    continue;
                }

                if (trimmed.Equals("{", StringComparison.Ordinal))
                {
                    depth++;
                    continue;
                }

                if (trimmed.Equals("}", StringComparison.Ordinal))
                {
                    if (depth == 2)
                    {
                        currentAppId = 0;
                    }

                    depth--;
                    if (depth <= 0)
                    {
                        break;
                    }

                    continue;
                }

                if (depth == 1 && trimmed.Length >= 3 && trimmed[0] == '"' && trimmed[^1] == '"')
                {
                    var idSpan = trimmed[1..^1];
                    if (uint.TryParse(idSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var appId) && appId > 0)
                    {
                        currentAppId = appId;
                        var rec = getOrCreate(merged, appId);
                        rec.Sources |= SteamGameSource.Owned;
                    }
                    else
                    {
                        currentAppId = 0;
                    }
                }
                else if (depth == 2 && currentAppId > 0 &&
                         TryParseKeyValueLine(trimmed, out var key, out var val) &&
                         key.Equals("LastPlayed", StringComparison.OrdinalIgnoreCase) &&
                         long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lastPlayed) &&
                         lastPlayed > 0)
                {
                    var rec = getOrCreate(merged, currentAppId);
                    if (lastPlayed > rec.LastPlayedUnix)
                    {
                        rec.LastPlayedUnix = lastPlayed;
                    }
                }
            }
        }
    }

    private static void ScanRegistryApps(
        Dictionary<uint, MutableGameRecord> merged,
        Func<Dictionary<uint, MutableGameRecord>, uint, MutableGameRecord> getOrCreate)
    {
        try
        {
            using var appsKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\Apps");
            if (appsKey is null)
            {
                return;
            }

            foreach (var subName in appsKey.GetSubKeyNames())
            {
                if (!uint.TryParse(subName, NumberStyles.Integer, CultureInfo.InvariantCulture, out var appId) || appId == 0)
                {
                    continue;
                }

                var rec = getOrCreate(merged, appId);
                rec.Sources |= SteamGameSource.Owned;

                try
                {
                    using var sub = appsKey.OpenSubKey(subName);
                    if (sub?.GetValue("Name") is string regName && !string.IsNullOrWhiteSpace(regName))
                    {
                        rec.RegistryName = regName;
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    private static SteamGameEntry CreateEntryFromMetadata(uint appId, SteamAppMetadata meta, SteamGameSource sources) =>
        new(
            AppId: appId,
            Name: string.IsNullOrWhiteSpace(meta.Name) ? $"Steam App {appId}" : meta.Name,
            Type: NormalizeAppType(meta.Type),
            Sources: sources,
            IsInstalled: sources.HasFlag(SteamGameSource.Installed),
            InstallPath: string.Empty,
            InstallDirName: meta.InstallDir,
            SizeOnDiskBytes: 0,
            LastPlayedUnix: 0,
            HeaderImageUrl: BuildHeaderImageUrl(appId, meta),
            IconHash: meta.IconHash,
            LaunchExecutables: meta.LaunchExecutables);

    private static string BuildHeaderImageUrl(uint appId, SteamAppMetadata? meta)
    {
        if (!string.IsNullOrWhiteSpace(meta?.HeaderImagePath))
        {
            return $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/{meta.HeaderImagePath}";
        }

        if (!string.IsNullOrWhiteSpace(meta?.CapsuleImagePath))
        {
            return $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/{meta.CapsuleImagePath}";
        }

        return $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg";
    }

    private static bool IsInternalSteamApp(uint appId, string rawType) =>
        InternalSteamAppIds.Contains(appId) ||
        rawType.Equals("config", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeAppType(string rawType)
    {
        if (string.IsNullOrWhiteSpace(rawType))
        {
            return "Game";
        }

        return rawType.Trim().ToLowerInvariant() switch
        {
            "game" => "Game",
            "application" => "App",
            "demo" => "Demo",
            "tool" => "Tool",
            "music" => "Music",
            "dlc" => "DLC",
            "beta" => "Beta",
            "media" => "Media",
            var other => char.ToUpperInvariant(other[0]) + other[1..]
        };
    }

    private static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (var c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c))
            {
                return c.Trim();
            }
        }

        return null;
    }

    private static string ReadRegistryPath(RegistryKey root, string subKey, string valueName)
    {
        try
        {
            using var key = root.OpenSubKey(subKey);
            if (key?.GetValue(valueName) is string raw && !string.IsNullOrWhiteSpace(raw))
            {
                var normalized = NormalizePath(raw).TrimEnd('\\');
                if (Directory.Exists(normalized))
                {
                    return normalized;
                }
            }
        }
        catch
        {
        }

        return string.Empty;
    }

    private static string ReadAllTextShared(string path)
    {
        if (!File.Exists(path))
        {
            return string.Empty;
        }

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            return reader.ReadToEnd();
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool TryParseKeyValueLine(
        ReadOnlySpan<char> line,
        out ReadOnlySpan<char> key,
        out ReadOnlySpan<char> value)
    {
        key = default;
        value = default;

        var trimmed = line.Trim();
        if (trimmed.Length < 5 || trimmed[0] != '"')
        {
            return false;
        }

        var keyEnd = trimmed[1..].IndexOf('"');
        if (keyEnd < 0)
        {
            return false;
        }

        key = trimmed.Slice(1, keyEnd);
        var rest = trimmed[(keyEnd + 2)..].TrimStart();
        if (rest.Length < 2 || rest[0] != '"')
        {
            return false;
        }

        var valEnd = rest[1..].IndexOf('"');
        if (valEnd < 0)
        {
            return false;
        }

        value = rest.Slice(1, valEnd);
        return true;
    }

    private static string NormalizePath(string path) => path.Replace('/', '\\').Trim();

    private static string EnsureTrailingBackslash(string path) =>
        path.EndsWith('\\') ? path : path + "\\";

    private sealed class MutableGameRecord(uint appId)
    {
        public uint AppId { get; } = appId;
        public SteamGameSource Sources;
        public bool IsInstalled;
        public string AcfName = string.Empty;
        public string RegistryName = string.Empty;
        public string InstallDirName = string.Empty;
        public string InstallPath = string.Empty;
        public long SizeOnDiskBytes;
        public long LastPlayedUnix;
    }

    private sealed record AcfManifest(
        uint AppId,
        string Name,
        string InstallDir,
        long SizeOnDiskBytes,
        long LastPlayedUnix);

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex LibraryFolderPathRegex();

    [GeneratedRegex("\"apps\"\\s*\\{", RegexOptions.IgnoreCase)]
    private static partial Regex AppsSectionRegex();
}
