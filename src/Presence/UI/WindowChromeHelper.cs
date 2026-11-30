using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Presence.UI;

public static class WindowChromeHelper
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;
    private const int GwlExStyle = -20;
    private const int WsExLayered = 0x00080000;
    private const int LwaAlpha = 0x2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    public static void ApplyNativeCorners(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            var preference = DwmwcpRound;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref preference, sizeof(int));
        }
        catch
        {
            // Safe no-op on Windows 10 or older builds without DWMWA_WINDOW_CORNER_PREFERENCE.
        }
    }

    public static void ApplyOpacity(Window window, double opacity)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            var clamped = Math.Clamp(opacity, 0.75, 1.0);
            var exStyle = GetWindowLong(hwnd, GwlExStyle);

            if (clamped >= 0.999)
            {
                if ((exStyle & WsExLayered) != 0)
                {
                    _ = SetWindowLong(hwnd, GwlExStyle, exStyle & ~WsExLayered);
                }
                return;
            }

            if ((exStyle & WsExLayered) == 0)
            {
                _ = SetWindowLong(hwnd, GwlExStyle, exStyle | WsExLayered);
            }

            var alpha = (byte)Math.Round(clamped * 255.0);
            _ = SetLayeredWindowAttributes(hwnd, 0, alpha, LwaAlpha);
        }
        catch
        {
            // Ignore Win32 style errors if handle is tearing down.
        }
    }
}
