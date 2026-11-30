using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Presence.Core;

public static class ProcessInspector
{
    private const uint Th32csSnapProcess = 0x00000002;
    private const uint ProcessVmRead = 0x0010;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint StillActive = 259;

    // 64-bit PEB / RTL_USER_PROCESS_PARAMETERS offsets on Windows x64.
    private const int PebProcessParametersOffset = 0x20;
    private const int ParamsCurrentDirectoryDosPathOffset = 0x38;
    private const int ParamsCommandLineOffset = 0x70;
    private const int MaxPebStringBytes = 4096;

    private static readonly HashSet<string> TerminalProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowsTerminal",
        "OpenConsole",
        "pwsh",
        "powershell",
        "cmd",
        "wezterm-gui",
        "alacritty",
        "mintty",
        "Tabby",
        "Hyper",
        "ConEmu64",
        "ConEmu"
    };

    private static readonly HashSet<string> CliHostProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "node",
        "claude",
        "codex",
        "nvim",
        "python",
        "python3",
        "bun",
        "deno",
        "cmd",
        "pwsh"
    };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public nuint th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public nint Reserved1;
        public nint PebBaseAddress;
        public nint Reserved2_0;
        public nint Reserved2_1;
        public nint UniqueProcessId;
        public nint Reserved3;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString64
    {
        public ushort Length;
        public ushort MaximumLength;
        public uint Padding;
        public nint Buffer;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(nint hSnapshot, ref ProcessEntry32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(nint hSnapshot, ref ProcessEntry32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(nint hProcess, nint lpBaseAddress, [Out] byte[] lpBuffer, nuint nSize, out nuint lpNumberOfBytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWow64Process(nint hProcess, [MarshalAs(UnmanagedType.Bool)] out bool wow64Process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(nint hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        nint processHandle,
        int processInformationClass,
        ref ProcessBasicInformation processInformation,
        int processInformationLength,
        out int returnLength);

    public sealed record CliMatch(AppRule Rule, int Pid, string FolderName, string CommandLine);

    private sealed record ProcNode(int Pid, int ParentPid, string ExeName);

    public static bool IsTerminalProcess(string processName) =>
        !string.IsNullOrWhiteSpace(processName) && TerminalProcesses.Contains(processName);

    public static bool IsProcessAlive(int pid)
    {
        if (pid <= 0)
        {
            return false;
        }

        var handle = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
        if (handle == 0)
        {
            return false;
        }

        try
        {
            return GetExitCodeProcess(handle, out var exitCode) && exitCode == StillActive;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static CliMatch? FindActiveCliTool(
        int foregroundPid,
        string terminalTitle,
        IReadOnlyList<AppRule> enabledCliRules)
    {
        if (enabledCliRules.Count == 0)
        {
            return null;
        }

        var snapshot = GetProcessSnapshot();
        if (snapshot.Count == 0)
        {
            return null;
        }

        var childrenByParent = snapshot
            .GroupBy(p => p.ParentPid)
            .ToDictionary(g => g.Key, g => g.ToList());

        var descendants = CollectDescendants(foregroundPid, childrenByParent, maxDepth: 8);
        var matches = EvaluateCandidates(descendants, enabledCliRules);

        // Windows Terminal default-terminal handoff can leave shells parented outside WindowsTerminal.exe.
        if (matches.Count == 0 && TitleMentionsAnyCliRule(terminalTitle, enabledCliRules))
        {
            var hostCandidates = snapshot
                .Where(p => CliHostProcesses.Contains(p.ExeName) || MatchesAnyProcessName(p.ExeName, enabledCliRules))
                .ToList();

            matches = EvaluateCandidates(hostCandidates, enabledCliRules);
        }

        if (matches.Count == 0)
        {
            return null;
        }

        if (matches.Count == 1)
        {
            return matches[0];
        }

        if (!string.IsNullOrWhiteSpace(terminalTitle))
        {
            var titleMatch = matches.FirstOrDefault(m =>
                !string.IsNullOrEmpty(m.FolderName) &&
                terminalTitle.Contains(m.FolderName, StringComparison.OrdinalIgnoreCase));
            if (titleMatch is not null)
            {
                return titleMatch;
            }
        }

        return matches.OrderByDescending(m => m.Pid).First();
    }

    public static (string? CommandLine, string? CurrentDirectory) ReadProcessPebStrings(int pid)
    {
        if (!Environment.Is64BitProcess || pid <= 0)
        {
            return (null, null);
        }

        var handle = OpenProcess(ProcessQueryLimitedInformation | ProcessVmRead, false, (uint)pid);
        if (handle == 0)
        {
            return (null, null);
        }

        try
        {
            if (IsWow64Process(handle, out var isWow64) && isWow64)
            {
                return (null, null);
            }

            var pbi = new ProcessBasicInformation();
            var status = NtQueryInformationProcess(
                handle,
                0,
                ref pbi,
                Marshal.SizeOf<ProcessBasicInformation>(),
                out _);

            if (status != 0 || pbi.PebBaseAddress == 0)
            {
                return (null, null);
            }

            var processParamsPtr = ReadPointer(handle, pbi.PebBaseAddress + PebProcessParametersOffset);
            if (processParamsPtr == 0)
            {
                return (null, null);
            }

            var cwd = ReadUnicodeString(handle, processParamsPtr + ParamsCurrentDirectoryDosPathOffset);
            var cmdLine = ReadUnicodeString(handle, processParamsPtr + ParamsCommandLineOffset);
            return (cmdLine, cwd);
        }
        catch
        {
            return (null, null);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static List<CliMatch> EvaluateCandidates(List<ProcNode> candidates, IReadOnlyList<AppRule> rules)
    {
        var matches = new List<CliMatch>();

        foreach (var proc in candidates)
        {
            (string? cmdLine, string? cwd)? pebCache = null;
            (string? cmdLine, string? cwd) GetPeb() => pebCache ??= ReadProcessPebStrings(proc.Pid);

            foreach (var rule in rules)
            {
                var exeMatched = rule.ProcessNames.Any(name =>
                    string.Equals(name, proc.ExeName, StringComparison.OrdinalIgnoreCase));

                string? cmdLine = null;
                string? cwd = null;
                var keywordMatched = false;

                if (exeMatched || rule.CommandKeywords.Count > 0)
                {
                    (cmdLine, cwd) = GetPeb();
                    if (!exeMatched && !string.IsNullOrEmpty(cmdLine))
                    {
                        keywordMatched = rule.CommandKeywords.Any(kw =>
                            !string.IsNullOrWhiteSpace(kw) &&
                            cmdLine.Contains(kw, StringComparison.OrdinalIgnoreCase));
                    }
                }

                if (!exeMatched && !keywordMatched)
                {
                    continue;
                }

                var folder = ExtractFolderName(cwd);
                matches.Add(new CliMatch(rule, proc.Pid, folder, cmdLine ?? string.Empty));
                break;
            }
        }

        return matches;
    }

    private static bool TitleMentionsAnyCliRule(string title, IReadOnlyList<AppRule> rules)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        foreach (var rule in rules)
        {
            if (title.Contains(rule.Name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (rule.ProcessNames.Any(p => title.Contains(p, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            if (rule.CommandKeywords.Any(k => !string.IsNullOrWhiteSpace(k) && title.Contains(k, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesAnyProcessName(string exeName, IReadOnlyList<AppRule> rules) =>
        rules.Any(r => r.ProcessNames.Any(p => string.Equals(p, exeName, StringComparison.OrdinalIgnoreCase)));

    private static List<ProcNode> CollectDescendants(
        int rootPid,
        Dictionary<int, List<ProcNode>> childrenByParent,
        int maxDepth)
    {
        var result = new List<ProcNode>();
        var visited = new HashSet<int> { rootPid };
        var queue = new Queue<(int Pid, int Depth)>();
        queue.Enqueue((rootPid, 0));

        while (queue.Count > 0)
        {
            var (pid, depth) = queue.Dequeue();
            if (depth >= maxDepth)
            {
                continue;
            }

            if (!childrenByParent.TryGetValue(pid, out var children))
            {
                continue;
            }

            foreach (var child in children)
            {
                if (visited.Add(child.Pid))
                {
                    result.Add(child);
                    queue.Enqueue((child.Pid, depth + 1));
                }
            }
        }

        return result;
    }

    private static List<ProcNode> GetProcessSnapshot()
    {
        var list = new List<ProcNode>();
        var snap = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snap == 0 || snap == -1)
        {
            return list;
        }

        try
        {
            var entry = new ProcessEntry32W { dwSize = (uint)Marshal.SizeOf<ProcessEntry32W>() };
            if (!Process32FirstW(snap, ref entry))
            {
                return list;
            }

            do
            {
                var exeName = Path.GetFileNameWithoutExtension(entry.szExeFile ?? string.Empty);
                list.Add(new ProcNode((int)entry.th32ProcessID, (int)entry.th32ParentProcessID, exeName));
            }
            while (Process32NextW(snap, ref entry));
        }
        finally
        {
            CloseHandle(snap);
        }

        return list;
    }

    private static nint ReadPointer(nint hProcess, nint address)
    {
        var buf = new byte[nint.Size];
        if (!ReadProcessMemory(hProcess, address, buf, (nuint)buf.Length, out var read) || read != (nuint)buf.Length)
        {
            return 0;
        }

        return (nint)BitConverter.ToInt64(buf, 0);
    }

    private static string? ReadUnicodeString(nint hProcess, nint unicodeStringAddress)
    {
        var headerSize = Marshal.SizeOf<UnicodeString64>();
        var headerBytes = new byte[headerSize];
        if (!ReadProcessMemory(hProcess, unicodeStringAddress, headerBytes, (nuint)headerSize, out var read) || read != (nuint)headerSize)
        {
            return null;
        }

        var handle = GCHandle.Alloc(headerBytes, GCHandleType.Pinned);
        UnicodeString64 ustr;
        try
        {
            ustr = Marshal.PtrToStructure<UnicodeString64>(handle.AddrOfPinnedObject());
        }
        finally
        {
            handle.Free();
        }

        if (ustr.Length == 0 || ustr.Buffer == 0)
        {
            return null;
        }

        var byteLen = Math.Min((int)ustr.Length, MaxPebStringBytes);
        var strBytes = new byte[byteLen];
        if (!ReadProcessMemory(hProcess, ustr.Buffer, strBytes, (nuint)byteLen, out var strRead) || strRead == 0)
        {
            return null;
        }

        return Encoding.Unicode.GetString(strBytes, 0, (int)strRead).TrimEnd('\0');
    }

    internal static string ExtractFolderName(string? cwd)
    {
        if (string.IsNullOrWhiteSpace(cwd))
        {
            return string.Empty;
        }

        var trimmed = cwd.Trim().TrimEnd('\\', '/');
        if (string.IsNullOrEmpty(trimmed))
        {
            return string.Empty;
        }

        var folder = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(folder) ? trimmed : folder;
    }
}
