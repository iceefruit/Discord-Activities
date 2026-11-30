using Microsoft.Win32;

namespace Presence.Core;

public static class StartupManager
{
    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Presence";

    public static void SetEnabled(bool enabled, string? targetExePath = null)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true);
            if (key is null)
            {
                return;
            }

            if (enabled)
            {
                var exePath = string.IsNullOrWhiteSpace(targetExePath)
                    ? InstallManager.GetPreferredExecutablePath()
                    : targetExePath;
                if (!string.IsNullOrWhiteSpace(exePath) &&
                    !string.Equals(System.IO.Path.GetFileName(exePath), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
                {
                    key.SetValue(ValueName, $"\"{exePath}\" --minimized");
                }
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
        }
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: false);
            return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }
}
