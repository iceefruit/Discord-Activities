using System.Windows.Automation;

namespace Presence.Core;

public static class IncognitoDetector
{
    private const int MaxCacheEntries = 128;
    private const int MaxUiaNodes = 120;

    private static readonly HashSet<string> BrowserProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome",
        "msedge",
        "firefox",
        "brave",
        "opera",
        "vivaldi",
        "zen",
        "arc",
        "floorp",
        "waterfox"
    };

    private static readonly HashSet<string> ChromiumProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome",
        "msedge",
        "brave",
        "opera",
        "vivaldi",
        "arc"
    };

    private static readonly string[] PrivateTitleMarkers =
    [
        "Private Browsing",
        "InPrivate",
        "(Incognito)",
        "New Incognito Tab",
        "Private Window",
        "Tor Browser"
    ];

    private static readonly Dictionary<nint, bool> UiaCache = new();
    private static readonly object CacheLock = new();

    public static bool IsBrowserProcess(string processName) =>
        !string.IsNullOrWhiteSpace(processName) && BrowserProcesses.Contains(processName);

    public static bool IsPrivateTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        foreach (var marker in PrivateTitleMarkers)
        {
            if (title.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return title.TrimEnd().EndsWith("- Incognito", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsIncognito(nint hwnd, string processName, string title)
    {
        if (IsPrivateTitle(title))
        {
            return true;
        }

        if (hwnd == 0 || !ChromiumProcesses.Contains(processName))
        {
            return false;
        }

        lock (CacheLock)
        {
            if (UiaCache.TryGetValue(hwnd, out var cached))
            {
                return cached;
            }
        }

        var detected = CheckChromiumWindowChromeViaUia(hwnd);

        lock (CacheLock)
        {
            if (UiaCache.Count >= MaxCacheEntries)
            {
                UiaCache.Clear();
            }

            UiaCache[hwnd] = detected;
        }

        return detected;
    }

    public static bool IsIncognitoChromeButtonName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var trimmed = name.Trim();
        return trimmed.Equals("Incognito", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("InPrivate", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("Private", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("Incognito ", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("Incognito(", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("InPrivate ", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("Private window", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("Private browsing", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("Tor", StringComparison.OrdinalIgnoreCase);
    }

    private static bool CheckChromiumWindowChromeViaUia(nint hwnd)
    {
        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            if (root is null)
            {
                return false;
            }

            var walker = TreeWalker.ControlViewWalker;
            var queue = new Queue<AutomationElement>();
            queue.Enqueue(root);
            var visited = 0;

            while (queue.Count > 0 && visited < MaxUiaNodes)
            {
                var current = queue.Dequeue();
                visited++;

                ControlType controlType;
                string name;
                try
                {
                    controlType = current.Current.ControlType;
                    name = current.Current.Name ?? string.Empty;
                }
                catch
                {
                    continue;
                }

                // Never walk into web page DOM content or tab titles.
                if (controlType == ControlType.Document ||
                    controlType == ControlType.Tab ||
                    controlType == ControlType.TabItem)
                {
                    continue;
                }

                if ((controlType == ControlType.Button || controlType == ControlType.MenuItem) &&
                    IsIncognitoChromeButtonName(name))
                {
                    return true;
                }

                try
                {
                    var child = walker.GetFirstChild(current);
                    while (child is not null && visited + queue.Count < MaxUiaNodes)
                    {
                        queue.Enqueue(child);
                        child = walker.GetNextSibling(child);
                    }
                }
                catch
                {
                    // Window may have closed mid-walk.
                }
            }
        }
        catch
        {
            return false;
        }

        return false;
    }
}
