using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace Presence.Core;

public sealed record SteamAppMetadata(
    uint AppId,
    string Name,
    string Type,
    string IconHash,
    string HeaderImagePath,
    string CapsuleImagePath,
    string InstallDir,
    IReadOnlyList<string> LaunchExecutables);

public static class SteamAppInfoParser
{
    private const uint MagicV39 = 0x07564427;
    private const uint MagicV40 = 0x07564428;
    private const uint MagicV41 = 0x07564429;

    public static Dictionary<uint, SteamAppMetadata> Parse(string appInfoPath)
    {
        var result = new Dictionary<uint, SteamAppMetadata>();
        if (string.IsNullOrWhiteSpace(appInfoPath) || !File.Exists(appInfoPath))
        {
            return result;
        }

        byte[] data;
        try
        {
            using var fs = new FileStream(appInfoPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < 16 || fs.Length > 512 * 1024 * 1024)
            {
                return result;
            }

            data = new byte[(int)fs.Length];
            var offset = 0;
            while (offset < data.Length)
            {
                var read = fs.Read(data, offset, data.Length - offset);
                if (read <= 0)
                {
                    break;
                }

                offset += read;
            }
        }
        catch
        {
            return result;
        }

        if (data.Length < 16)
        {
            return result;
        }

        var magic = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0, 4));
        var hasStringTable = magic == MagicV41;
        int entryHeaderSize;
        int pos;
        int entriesLimit;
        string[]? stringTable = null;

        if (magic == MagicV41)
        {
            var strOffsetLong = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(8, 8));
            if (strOffsetLong < 16 || strOffsetLong >= data.Length)
            {
                return result;
            }

            var strOffset = (int)strOffsetLong;
            stringTable = ReadStringTable(data, strOffset);
            entryHeaderSize = 60;
            pos = 16;
            entriesLimit = strOffset;
        }
        else if (magic == MagicV40)
        {
            entryHeaderSize = 60;
            pos = 8;
            entriesLimit = data.Length;
        }
        else if (magic == MagicV39)
        {
            entryHeaderSize = 40;
            pos = 8;
            entriesLimit = data.Length;
        }
        else
        {
            return result;
        }

        var collector = new EntryCollector();
        while (pos + 8 <= entriesLimit)
        {
            var appId = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4));
            pos += 4;
            if (appId == 0)
            {
                break;
            }

            var size = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4));
            pos += 4;

            if (size > (uint)(entriesLimit - pos))
            {
                break;
            }

            var entryEnd = pos + (int)size;
            var vdfStart = pos + entryHeaderSize;
            if (vdfStart < entryEnd)
            {
                collector.Reset();
                var p = vdfStart;
                WalkVdfMap(data, ref p, entryEnd, stringTable, depth: 0, SectionKind.Root, collector);
                var meta = collector.Build(appId);
                if (meta is not null)
                {
                    result[appId] = meta;
                }
            }

            pos = entryEnd;
        }

        return result;
    }

    private static string[] ReadStringTable(byte[] data, int offset)
    {
        if (offset + 4 > data.Length)
        {
            return [];
        }

        var count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
        if (count > 2_000_000)
        {
            return [];
        }

        var table = new string[count];
        var pos = offset + 4;
        for (uint i = 0; i < count && pos < data.Length; i++)
        {
            var end = Array.IndexOf(data, (byte)0, pos);
            if (end < 0)
            {
                break;
            }

            table[i] = Encoding.UTF8.GetString(data, pos, end - pos);
            pos = end + 1;
        }

        return table;
    }

    private enum SectionKind
    {
        Ignore,
        Root,
        AppInfo,
        Common,
        HeaderImage,
        LibraryAssetsFull,
        LibraryCapsule,
        LibraryCapsuleImage,
        Config,
        Launch,
        LaunchEntry,
        LaunchEntryConfig
    }

    private sealed class EntryCollector
    {
        public string Name = string.Empty;
        public string Type = string.Empty;
        public string IconHash = string.Empty;
        public string HeaderImagePath = string.Empty;
        public bool HasEnglishHeader;
        public string CapsuleImagePath = string.Empty;
        public bool HasEnglishCapsule;
        public string InstallDir = string.Empty;

        private readonly List<(string Executable, string OsList)> _launchEntries = [];
        private string _currentExe = string.Empty;
        private string _currentOsList = string.Empty;

        public void Reset()
        {
            Name = string.Empty;
            Type = string.Empty;
            IconHash = string.Empty;
            HeaderImagePath = string.Empty;
            HasEnglishHeader = false;
            CapsuleImagePath = string.Empty;
            HasEnglishCapsule = false;
            InstallDir = string.Empty;
            _launchEntries.Clear();
            _currentExe = string.Empty;
            _currentOsList = string.Empty;
        }

        public void BeginLaunchEntry()
        {
            _currentExe = string.Empty;
            _currentOsList = string.Empty;
        }

        public void SetLaunchExecutable(string exe) => _currentExe = exe;

        public void SetLaunchOsList(string osList) => _currentOsList = osList;

        public void EndLaunchEntry()
        {
            if (!string.IsNullOrWhiteSpace(_currentExe))
            {
                _launchEntries.Add((_currentExe, _currentOsList));
            }

            _currentExe = string.Empty;
            _currentOsList = string.Empty;
        }

        public SteamAppMetadata? Build(uint appId)
        {
            if (string.IsNullOrWhiteSpace(Name) &&
                string.IsNullOrWhiteSpace(Type) &&
                string.IsNullOrWhiteSpace(InstallDir))
            {
                return null;
            }

            var exes = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var (rawExe, osList) in _launchEntries)
            {
                if (!string.IsNullOrWhiteSpace(osList) &&
                    !osList.Contains("windows", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var normalized = rawExe.Replace('/', '\\').Trim();
                var fileName = Path.GetFileName(normalized);
                if (string.IsNullOrWhiteSpace(fileName))
                {
                    continue;
                }

                if (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    var stem = fileName[..^4];
                    if (!string.IsNullOrWhiteSpace(stem) && seen.Add(stem))
                    {
                        exes.Add(stem.ToLowerInvariant());
                    }
                }
            }

            return new SteamAppMetadata(
                AppId: appId,
                Name: Name,
                Type: Type,
                IconHash: IconHash,
                HeaderImagePath: HeaderImagePath,
                CapsuleImagePath: CapsuleImagePath,
                InstallDir: InstallDir,
                LaunchExecutables: exes);
        }
    }

    private static bool WalkVdfMap(
        byte[] data,
        ref int pos,
        int entryEnd,
        string[]? stringTable,
        int depth,
        SectionKind section,
        EntryCollector collector)
    {
        if (depth > 32)
        {
            return false;
        }

        while (pos < entryEnd)
        {
            var type = data[pos++];
            if (type == 8)
            {
                return true;
            }

            string key;
            if (stringTable is not null)
            {
                if (pos + 4 > entryEnd)
                {
                    return false;
                }

                var idx = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4));
                pos += 4;
                key = idx < (uint)stringTable.Length ? stringTable[idx] : string.Empty;
            }
            else
            {
                var keyEnd = Array.IndexOf(data, (byte)0, pos, entryEnd - pos);
                if (keyEnd < 0)
                {
                    return false;
                }

                key = Encoding.UTF8.GetString(data, pos, keyEnd - pos);
                pos = keyEnd + 1;
            }

            switch (type)
            {
                case 0:
                {
                    var childSection = ResolveChildSection(section, key);
                    if (childSection == SectionKind.LaunchEntry)
                    {
                        collector.BeginLaunchEntry();
                    }

                    if (!WalkVdfMap(data, ref pos, entryEnd, stringTable, depth + 1, childSection, collector))
                    {
                        return false;
                    }

                    if (childSection == SectionKind.LaunchEntry)
                    {
                        collector.EndLaunchEntry();
                    }
                    break;
                }
                case 1:
                {
                    var strEnd = Array.IndexOf(data, (byte)0, pos, entryEnd - pos);
                    if (strEnd < 0)
                    {
                        return false;
                    }

                    if (section != SectionKind.Ignore)
                    {
                        var val = Encoding.UTF8.GetString(data, pos, strEnd - pos);
                        RecordString(section, key, val, collector);
                    }

                    pos = strEnd + 1;
                    break;
                }
                case 2:
                case 3:
                case 4:
                case 6:
                {
                    if (pos + 4 > entryEnd)
                    {
                        return false;
                    }

                    pos += 4;
                    break;
                }
                case 5:
                {
                    while (pos + 1 < entryEnd && (data[pos] != 0 || data[pos + 1] != 0))
                    {
                        pos += 2;
                    }

                    if (pos + 2 > entryEnd)
                    {
                        return false;
                    }

                    pos += 2;
                    break;
                }
                case 7:
                case 10:
                {
                    if (pos + 8 > entryEnd)
                    {
                        return false;
                    }

                    pos += 8;
                    break;
                }
                default:
                    return false;
            }
        }

        return true;
    }

    private static SectionKind ResolveChildSection(SectionKind parent, string key) =>
        parent switch
        {
            SectionKind.Root when key.Equals("appinfo", StringComparison.OrdinalIgnoreCase) => SectionKind.AppInfo,
            SectionKind.AppInfo when key.Equals("common", StringComparison.OrdinalIgnoreCase) => SectionKind.Common,
            SectionKind.AppInfo when key.Equals("config", StringComparison.OrdinalIgnoreCase) => SectionKind.Config,
            SectionKind.Common when key.Equals("header_image", StringComparison.OrdinalIgnoreCase) => SectionKind.HeaderImage,
            SectionKind.Common when key.Equals("library_assets_full", StringComparison.OrdinalIgnoreCase) => SectionKind.LibraryAssetsFull,
            SectionKind.LibraryAssetsFull when key.Equals("library_capsule", StringComparison.OrdinalIgnoreCase) => SectionKind.LibraryCapsule,
            SectionKind.LibraryCapsule when key.Equals("image", StringComparison.OrdinalIgnoreCase) => SectionKind.LibraryCapsuleImage,
            SectionKind.Config when key.Equals("launch", StringComparison.OrdinalIgnoreCase) => SectionKind.Launch,
            SectionKind.Launch => SectionKind.LaunchEntry,
            SectionKind.LaunchEntry when key.Equals("config", StringComparison.OrdinalIgnoreCase) => SectionKind.LaunchEntryConfig,
            _ => SectionKind.Ignore
        };

    private static void RecordString(SectionKind section, string key, string value, EntryCollector collector)
    {
        switch (section)
        {
            case SectionKind.Common:
                if (key.Equals("name", StringComparison.OrdinalIgnoreCase))
                {
                    collector.Name = value;
                }
                else if (key.Equals("type", StringComparison.OrdinalIgnoreCase))
                {
                    collector.Type = value;
                }
                else if (key.Equals("icon", StringComparison.OrdinalIgnoreCase))
                {
                    collector.IconHash = value;
                }
                break;

            case SectionKind.HeaderImage:
                if (key.Equals("english", StringComparison.OrdinalIgnoreCase))
                {
                    collector.HeaderImagePath = value;
                    collector.HasEnglishHeader = true;
                }
                else if (!collector.HasEnglishHeader && string.IsNullOrEmpty(collector.HeaderImagePath))
                {
                    collector.HeaderImagePath = value;
                }
                break;

            case SectionKind.LibraryCapsuleImage:
                if (key.Equals("english", StringComparison.OrdinalIgnoreCase))
                {
                    collector.CapsuleImagePath = value;
                    collector.HasEnglishCapsule = true;
                }
                else if (!collector.HasEnglishCapsule && string.IsNullOrEmpty(collector.CapsuleImagePath))
                {
                    collector.CapsuleImagePath = value;
                }
                break;

            case SectionKind.Config:
                if (key.Equals("installdir", StringComparison.OrdinalIgnoreCase))
                {
                    collector.InstallDir = value;
                }
                break;

            case SectionKind.LaunchEntry:
                if (key.Equals("executable", StringComparison.OrdinalIgnoreCase))
                {
                    collector.SetLaunchExecutable(value);
                }
                break;

            case SectionKind.LaunchEntryConfig:
                if (key.Equals("oslist", StringComparison.OrdinalIgnoreCase))
                {
                    collector.SetLaunchOsList(value);
                }
                break;
        }
    }
}
