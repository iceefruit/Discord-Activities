using System.IO;
using System.Runtime.InteropServices;

namespace Presence.Core;

public static class WindowWatcher
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExAppWindow = 0x00040000L;

    private static readonly HashSet<string> ExcludedShellProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "TextInputHost",
        "ApplicationFrameHost",
        "ShellExperienceHost",
        "SearchHost",
        "StartMenuExperienceHost",
        "LockApp",
        "ScreenClippingHost",
        "SystemSettings",
        "explorer",
        "Presence"
    };

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint hwnd, char[] lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLengthW(nint hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr64(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(nint hWnd, int nIndex);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(nint hProcess, uint dwFlags, char[] lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    public static ForegroundWindowInfo? GetForegroundWindowInfo()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == 0)
        {
            return null;
        }

        _ = GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0)
        {
            return null;
        }

        var exePath = GetExecutablePath(pid);
        var processName = string.IsNullOrEmpty(exePath)
            ? GetFallbackProcessName((int)pid)
            : Path.GetFileNameWithoutExtension(exePath);

        var title = GetWindowTitle(hwnd);
        return new ForegroundWindowInfo(hwnd, (int)pid, processName, exePath, title);
    }

    public static List<ForegroundWindowInfo> GetVisibleTopLevelWindows()
    {
        var windows = new List<ForegroundWindowInfo>();

        EnumWindows((hwnd, lParam) =>
        {
            if (!IsWindowVisible(hwnd))
            {
                return true;
            }

            var exStyle = (long)GetWindowExStyle(hwnd);
            if ((exStyle & WsExToolWindow) != 0 && (exStyle & WsExAppWindow) == 0)
            {
                return true;
            }

            var title = GetWindowTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title))
            {
                return true;
            }

            _ = GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0)
            {
                return true;
            }

            var exePath = GetExecutablePath(pid);
            var procName = string.IsNullOrEmpty(exePath)
                ? GetFallbackProcessName((int)pid)
                : Path.GetFileNameWithoutExtension(exePath);

            if (string.IsNullOrWhiteSpace(procName))
            {
                return true;
            }

            windows.Add(new ForegroundWindowInfo(hwnd, (int)pid, procName, exePath, title));
            return true;
        }, 0);

        return windows;
    }

    public static List<RunningAppItem> GetRunningDesktopApps()
    {
        var byProcess = new Dictionary<string, RunningAppItem>(StringComparer.OrdinalIgnoreCase);

        EnumWindows((hwnd, lParam) =>
        {
            if (!IsWindowVisible(hwnd))
            {
                return true;
            }

            var title = GetWindowTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title))
            {
                return true;
            }

            _ = GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0)
            {
                return true;
            }

            var exePath = GetExecutablePath(pid);
            var procName = string.IsNullOrEmpty(exePath)
                ? GetFallbackProcessName((int)pid)
                : Path.GetFileNameWithoutExtension(exePath);

            if (string.IsNullOrWhiteSpace(procName) || ExcludedShellProcesses.Contains(procName))
            {
                return true;
            }

            if (!byProcess.ContainsKey(procName))
            {
                byProcess[procName] = new RunningAppItem(procName, title);
            }

            return true;
        }, 0);

        return byProcess.Values
            .OrderBy(item => item.ProcessName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static nint GetWindowExStyle(nint hwnd) =>
        nint.Size == 8 ? GetWindowLongPtr64(hwnd, GwlExStyle) : GetWindowLong32(hwnd, GwlExStyle);

    private static string GetWindowTitle(nint hwnd)
    {
        var len = GetWindowTextLengthW(hwnd);
        if (len <= 0)
        {
            return string.Empty;
        }

        var buffer = new char[len + 1];
        var copied = GetWindowTextW(hwnd, buffer, buffer.Length);
        return copied > 0 ? new string(buffer, 0, copied) : string.Empty;
    }

    private static string GetExecutablePath(uint pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == 0)
        {
            return string.Empty;
        }

        try
        {
            var buffer = new char[1024];
            var size = (uint)buffer.Length;
            if (QueryFullProcessImageNameW(handle, 0, buffer, ref size) && size > 0)
            {
                return new string(buffer, 0, (int)size);
            }

            return string.Empty;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static string GetFallbackProcessName(int pid)
    {
        try
        {
            using var proc = System.Diagnostics.Process.GetProcessById(pid);
            return proc.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }
}

public sealed class ForegroundFocusTracker : IDisposable
{
    private const uint EventSystemForeground = 0x0003;
    private const uint WinEventOutOfContext = 0x0000;
    private const uint WinEventSkipOwnProcess = 0x0002;
    private const int ObjIdWindow = 0;
    private const int ChildIdSelf = 0;

    private delegate void WinEventDelegate(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(
        uint eventMin,
        uint eventMax,
        nint hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(nint hWinEventHook);

    private readonly Action<nint> _onForegroundChanged;
    private readonly WinEventDelegate _callback;
    private nint _hook;

    public ForegroundFocusTracker(Action<nint> onForegroundChanged)
    {
        _onForegroundChanged = onForegroundChanged ?? throw new ArgumentNullException(nameof(onForegroundChanged));
        _callback = OnWinEvent;
        _hook = SetWinEventHook(
            EventSystemForeground,
            EventSystemForeground,
            0,
            _callback,
            0,
            0,
            WinEventOutOfContext | WinEventSkipOwnProcess);
    }

    private void OnWinEvent(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (hwnd == 0 || idObject != ObjIdWindow || idChild != ChildIdSelf)
        {
            return;
        }

        try
        {
            _onForegroundChanged(hwnd);
        }
        catch
        {
            // Never let a focus tracking callback disrupt the UI message loop.
        }
    }

    public void Dispose()
    {
        var hook = Interlocked.Exchange(ref _hook, 0);
        if (hook != 0)
        {
            UnhookWinEvent(hook);
        }
    }
}
