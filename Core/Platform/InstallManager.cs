using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Presence.Core;

public sealed record InstallProgress(
    string Stage,
    string Detail,
    double Percent,
    bool IsIndeterminate = false);

public sealed record InstallMetadata(
    string Version,
    DateTimeOffset InstalledUtc,
    string Sha256);

public static class InstallManager
{
    public const string SingleInstanceMutexName = @"Local\PresenceDiscordRpcSingleInstance";
    public const string ShowEventName = @"Local\PresenceDiscordRpcShowEvent";
    public const string ShutdownEventName = @"Local\PresenceDiscordRpcShutdownEvent";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string InstallDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Presence");

    public static string InstalledExePath { get; } = Path.Combine(InstallDirectory, "Presence.exe");
    public static string InstallMetadataPath { get; } = Path.Combine(InstallDirectory, "install.json");
    public static string UpdatesDirectory { get; } = Path.Combine(InstallDirectory, "updates");

    public static string StartMenuShortcutPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"Microsoft\Windows\Start Menu\Programs\Presence.lnk");

    public static Version CurrentVersion { get; } = ResolveCurrentVersion();
    public static string CurrentVersionTag => FormatVersionTag(CurrentVersion);

    public static string FormatVersionTag(Version version) =>
        $"v{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";

    public static string FormatVersion(Version version) =>
        $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";

    public static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..].TrimStart();
        }

        var separatorIdx = trimmed.IndexOfAny(['+', '-']);
        if (separatorIdx >= 0)
        {
            trimmed = trimmed[..separatorIdx];
        }

        var parts = trimmed.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts.Length > 4)
        {
            return false;
        }

        if (!int.TryParse(parts[0], out var major) || major < 0 ||
            !int.TryParse(parts[1], out var minor) || minor < 0)
        {
            return false;
        }

        var build = 0;
        if (parts.Length >= 3 && (!int.TryParse(parts[2], out build) || build < 0))
        {
            return false;
        }

        version = new Version(major, minor, build);
        return true;
    }

    public static Version? GetInstalledVersion(string? exePath = null, string? metadataPath = null)
    {
        var targetExe = exePath ?? InstalledExePath;
        if (!File.Exists(targetExe))
        {
            return null;
        }

        var metaFile = metadataPath ?? Path.Combine(Path.GetDirectoryName(targetExe) ?? InstallDirectory, "install.json");
        if (File.Exists(metaFile))
        {
            try
            {
                var json = File.ReadAllText(metaFile);
                var meta = JsonSerializer.Deserialize<InstallMetadata>(json, JsonOptions);
                if (meta is not null && TryParseVersion(meta.Version, out var parsedMeta))
                {
                    return parsedMeta;
                }
            }
            catch
            {
            }
        }

        try
        {
            var info = FileVersionInfo.GetVersionInfo(targetExe);
            if (TryParseVersion(info.ProductVersion, out var prodVersion))
            {
                return prodVersion;
            }

            if (TryParseVersion(info.FileVersion, out var fileVersion))
            {
                return fileVersion;
            }
        }
        catch
        {
        }

        return new Version(1, 0, 0);
    }

    public static bool IsRunningFromInstalledLocation()
    {
        var processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath))
        {
            return false;
        }

        try
        {
            return string.Equals(
                Path.GetFullPath(processPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(InstalledExePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsRunningFromDevelopmentBuild()
    {
        var processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath))
        {
            return true;
        }

        if (string.Equals(Path.GetFileName(processPath), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(processPath));
            for (var i = 0; i < 4 && !string.IsNullOrEmpty(dir); i++)
            {
                if (File.Exists(Path.Combine(dir, "Presence.csproj")))
                {
                    return true;
                }

                dir = Path.GetDirectoryName(dir);
            }
        }
        catch
        {
        }

        return false;
    }

    public static bool ShouldRunInstallerFlow(string[] args)
    {
        foreach (var arg in args)
        {
            if (string.Equals(arg, "--no-install", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "--portable", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "--apply-update", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return !IsRunningFromInstalledLocation() && !IsRunningFromDevelopmentBuild();
    }

    public static string? GetPreferredExecutablePath()
    {
        if (File.Exists(InstalledExePath) && !IsRunningFromDevelopmentBuild())
        {
            return InstalledExePath;
        }

        return Environment.ProcessPath;
    }

    public static bool SignalRunningInstanceToShow() => SignalEvent(ShowEventName);

    public static bool SignalRunningInstanceToShutdown() => SignalEvent(ShutdownEventName);

    private static bool SignalEvent(string eventName)
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(eventName, out var existing))
            {
                using (existing)
                {
                    existing.Set();
                    return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }

    public static async Task<string> ComputeFileSha256Async(string path, CancellationToken ct = default)
    {
        using var sha = SHA256.Create();
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            65536,
            useAsync: true);
        var hash = await sha.ComputeHashAsync(stream, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static async Task ValidateExecutableAsync(
        string path,
        long? expectedSize,
        string? expectedSha256,
        CancellationToken ct = default)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length <= 1024)
        {
            throw new InvalidDataException("Downloaded or source file is missing or incomplete.");
        }

        if (expectedSize is > 0 && info.Length != expectedSize.Value)
        {
            throw new InvalidDataException(
                $"File size mismatch (expected {expectedSize.Value:N0} bytes, got {info.Length:N0} bytes).");
        }

        await using (var headerStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var magic = new byte[2];
            var read = await headerStream.ReadAsync(magic.AsMemory(0, 2), ct);
            if (read < 2 || magic[0] != (byte)'M' || magic[1] != (byte)'Z')
            {
                throw new InvalidDataException("File is not a valid Windows executable.");
            }
        }

        if (!string.IsNullOrWhiteSpace(expectedSha256))
        {
            var normalizedExpected = expectedSha256.Trim();
            if (normalizedExpected.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            {
                normalizedExpected = normalizedExpected["sha256:".Length..].Trim();
            }

            if (!string.IsNullOrEmpty(normalizedExpected))
            {
                var actual = await ComputeFileSha256Async(path, ct);
                if (!string.Equals(actual, normalizedExpected, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("File integrity verification (SHA-256) failed.");
                }
            }
        }
    }

    public static async Task InstallOrReplaceAsync(
        string sourceExePath,
        string targetExePath,
        Version targetVersion,
        int? waitPid = null,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default,
        bool createShortcuts = true)
    {
        if (string.IsNullOrWhiteSpace(sourceExePath) || !File.Exists(sourceExePath))
        {
            throw new FileNotFoundException("Installer source executable was not found.", sourceExePath);
        }

        var fullSource = Path.GetFullPath(sourceExePath);
        var fullTarget = Path.GetFullPath(targetExePath);
        var targetDir = Path.GetDirectoryName(fullTarget)
            ?? throw new InvalidOperationException("Target install directory could not be resolved.");
        var metadataFile = Path.Combine(targetDir, "install.json");
        var updatesDir = Path.Combine(targetDir, "updates");

        progress?.Report(new InstallProgress(
            "Closing running Presence...",
            "Waiting for active background process to exit...",
            8,
            IsIndeterminate: false));

        await StopRunningInstancesAsync(fullTarget, waitPid, ct);

        Directory.CreateDirectory(targetDir);
        Directory.CreateDirectory(updatesDir);

        var stagingPath = fullTarget + ".new";
        var backupPath = fullTarget + ".bak";
        DeleteFileQuietly(stagingPath);

        string sha256Hex;
        var totalBytes = new FileInfo(fullSource).Length;
        var versionTag = FormatVersionTag(targetVersion);

        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[65536];
            long copiedBytes = 0;
            var lastReported = 0L;

            await using (var src = new FileStream(fullSource, FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length, useAsync: true))
            await using (var dst = new FileStream(stagingPath, FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length, useAsync: true))
            {
                while (true)
                {
                    var read = await src.ReadAsync(buffer, ct);
                    if (read <= 0)
                    {
                        break;
                    }

                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    sha.AppendData(buffer, 0, read);
                    copiedBytes += read;

                    if (copiedBytes - lastReported >= 262144 || copiedBytes == totalBytes)
                    {
                        lastReported = copiedBytes;
                        var copyFraction = totalBytes > 0 ? (double)copiedBytes / totalBytes : 1.0;
                        var percent = 15.0 + (copyFraction * 60.0);
                        progress?.Report(new InstallProgress(
                            $"Installing Presence {versionTag}...",
                            $"{copiedBytes / 1048576.0:0.0} / {totalBytes / 1048576.0:0.0} MB",
                            percent));
                    }
                }

                await dst.FlushAsync(ct);
            }

            sha256Hex = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();

            progress?.Report(new InstallProgress(
                "Verifying files...",
                "Checking executable integrity and checksum...",
                82));

            await ValidateExecutableAsync(stagingPath, totalBytes, sha256Hex, ct);

            progress?.Report(new InstallProgress(
                "Applying update...",
                "Updating application executable...",
                90));

            await ReplaceWithRetryAsync(stagingPath, fullTarget, backupPath, ct);

            var metadata = new InstallMetadata(versionTag, DateTimeOffset.UtcNow, sha256Hex);
            await File.WriteAllTextAsync(metadataFile, JsonSerializer.Serialize(metadata, JsonOptions), ct);

            if (createShortcuts)
            {
                TryCreateStartMenuShortcut(fullTarget);
                if (StartupManager.IsEnabled())
                {
                    StartupManager.SetEnabled(true, fullTarget);
                }
            }

            CleanDirectoryArtifacts(targetDir, updatesDir);

            progress?.Report(new InstallProgress(
                $"Presence {versionTag} is ready",
                "Launching Presence...",
                100));
        }
        catch
        {
            DeleteFileQuietly(stagingPath);
            throw;
        }
    }

    public static async Task<string> RepairInPlaceAsync(
        AppConfig config,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        progress?.Report(new InstallProgress("Checking files...", "Verifying application executable...", 20));

        var exePath = GetPreferredExecutablePath() ?? InstalledExePath;
        if (!File.Exists(exePath))
        {
            throw new FileNotFoundException("Presence executable could not be found.", exePath);
        }

        await ValidateExecutableAsync(exePath, expectedSize: null, expectedSha256: null, ct);
        var sha = await ComputeFileSha256Async(exePath, ct);

        progress?.Report(new InstallProgress("Refreshing metadata...", "Updating installation records...", 60));

        if (!IsRunningFromDevelopmentBuild() &&
            string.Equals(Path.GetFullPath(exePath), Path.GetFullPath(InstalledExePath), StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(InstallDirectory);
            Directory.CreateDirectory(UpdatesDirectory);

            var metadata = new InstallMetadata(CurrentVersionTag, DateTimeOffset.UtcNow, sha);
            await File.WriteAllTextAsync(InstallMetadataPath, JsonSerializer.Serialize(metadata, JsonOptions), ct);
            TryCreateStartMenuShortcut(InstalledExePath);
            CleanDirectoryArtifacts(InstallDirectory, UpdatesDirectory);
        }

        progress?.Report(new InstallProgress("Syncing startup settings...", "Verifying Windows startup entry...", 85));
        StartupManager.SetEnabled(config.StartWithWindows, exePath);

        progress?.Report(new InstallProgress("Installation repaired", $"Verified {CurrentVersionTag}", 100));
        return sha;
    }

    public static async Task CleanupTempUpdateFileAsync(string tempPath)
    {
        if (string.IsNullOrWhiteSpace(tempPath))
        {
            return;
        }

        try
        {
            var fullTemp = Path.GetFullPath(tempPath);
            var fullUpdatesDir = Path.GetFullPath(UpdatesDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

            if (!fullTemp.StartsWith(fullUpdatesDir, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            for (var i = 0; i < 10; i++)
            {
                if (!File.Exists(fullTemp))
                {
                    return;
                }

                try
                {
                    File.Delete(fullTemp);
                    return;
                }
                catch
                {
                    await Task.Delay(500);
                }
            }
        }
        catch
        {
        }
    }

    private static async Task StopRunningInstancesAsync(string targetExePath, int? waitPid, CancellationToken ct)
    {
        var currentPid = Environment.ProcessId;

        if (waitPid is > 0 && waitPid.Value != currentPid)
        {
            try
            {
                using var proc = Process.GetProcessById(waitPid.Value);
                if (!proc.HasExited)
                {
                    await proc.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(8), ct);
                }
            }
            catch
            {
            }
        }

        SignalRunningInstanceToShutdown();

        var deadline = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var blockers = FindProcessesAtPath(targetExePath, currentPid);
            if (blockers.Count == 0)
            {
                return;
            }

            foreach (var p in blockers)
            {
                p.Dispose();
            }

            await Task.Delay(200, ct);
        }

        foreach (var proc in FindProcessesAtPath(targetExePath, currentPid))
        {
            using (proc)
            {
                try
                {
                    proc.Kill(entireProcessTree: false);
                    await proc.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(2), ct);
                }
                catch
                {
                }
            }
        }
    }

    private static List<Process> FindProcessesAtPath(string targetExePath, int excludePid)
    {
        var matches = new List<Process>();
        var processName = Path.GetFileNameWithoutExtension(targetExePath);
        if (string.IsNullOrWhiteSpace(processName))
        {
            return matches;
        }

        foreach (var proc in Process.GetProcessesByName(processName))
        {
            if (proc.Id == excludePid)
            {
                proc.Dispose();
                continue;
            }

            try
            {
                var path = proc.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(path) &&
                    string.Equals(Path.GetFullPath(path), targetExePath, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(proc);
                    continue;
                }
            }
            catch
            {
            }

            proc.Dispose();
        }

        return matches;
    }

    private static async Task ReplaceWithRetryAsync(
        string stagingPath,
        string targetPath,
        string backupPath,
        CancellationToken ct)
    {
        Exception? lastError = null;

        for (var attempt = 0; attempt < 15; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var movedToBackup = false;

            try
            {
                DeleteFileQuietly(backupPath);

                if (File.Exists(targetPath))
                {
                    File.Move(targetPath, backupPath, overwrite: true);
                    movedToBackup = true;
                }

                File.Move(stagingPath, targetPath, overwrite: true);
                DeleteFileQuietly(backupPath);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lastError = ex;
                if (movedToBackup && !File.Exists(targetPath) && File.Exists(backupPath))
                {
                    try
                    {
                        File.Move(backupPath, targetPath, overwrite: true);
                    }
                    catch
                    {
                    }
                }

                await Task.Delay(250, ct);
            }
        }

        throw new IOException(
            $"Could not replace '{targetPath}' because it is in use by another process.",
            lastError);
    }

    private static void CleanDirectoryArtifacts(string installDir, string updatesDir)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(installDir, "*.bak"))
            {
                DeleteFileQuietly(file);
            }

            foreach (var file in Directory.EnumerateFiles(installDir, "*.new"))
            {
                DeleteFileQuietly(file);
            }

            if (Directory.Exists(updatesDir))
            {
                foreach (var file in Directory.EnumerateFiles(updatesDir, "*.part"))
                {
                    if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddHours(-1))
                    {
                        DeleteFileQuietly(file);
                    }
                }
            }
        }
        catch
        {
        }
    }

    private static void DeleteFileQuietly(string path)
    {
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

    private static Version ResolveCurrentVersion()
    {
        var asm = typeof(InstallManager).Assembly;
        var infoAttr = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        if (infoAttr is not null && TryParseVersion(infoAttr.InformationalVersion, out var parsedInfo))
        {
            return parsedInfo;
        }

        var asmVersion = asm.GetName().Version;
        if (asmVersion is not null)
        {
            return new Version(asmVersion.Major, asmVersion.Minor, Math.Max(0, asmVersion.Build));
        }

        return new Version(1, 2, 0);
    }

    private static void TryCreateStartMenuShortcut(string targetExePath)
    {
        try
        {
            var folder = Path.GetDirectoryName(StartMenuShortcutPath);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            var link = (IShellLinkW)new ShellLinkCoClass();
            try
            {
                link.SetPath(targetExePath);
                link.SetWorkingDirectory(Path.GetDirectoryName(targetExePath) ?? string.Empty);
                link.SetDescription("Presence — Discord Rich Presence");
                link.SetIconLocation(targetExePath, 0);

                var persist = (IPersistFile)link;
                persist.Save(StartMenuShortcutPath, true);
            }
            finally
            {
                if (Marshal.IsComObject(link))
                {
                    Marshal.ReleaseComObject(link);
                }
            }
        }
        catch
        {
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkCoClass
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, nint pfd, int fFlags);
        void GetIDList(out nint ppidl);
        void SetIDList(nint pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(nint hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
