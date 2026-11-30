using System.Runtime.InteropServices;

namespace Presence.Core;

public static class MemoryTrimmer
{
    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(
        nint hProcess,
        nint dwMinimumWorkingSetSize,
        nint dwMaximumWorkingSetSize);

    public static void Trim(bool collectGc = false)
    {
        try
        {
            if (collectGc)
            {
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }

            SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
        }
        catch
        {
        }
    }

    public static void TrimDeferred(int delayMs = 2500, bool collectGc = false)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs).ConfigureAwait(false);
                Trim(collectGc);
            }
            catch
            {
            }
        });
    }
}
