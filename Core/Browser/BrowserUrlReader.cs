using System.Windows.Automation;

namespace Presence.Core;

public static class BrowserUrlReader
{
    private const int MaxCacheEntries = 64;
    private const int MaxUiaNodes = 140;
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(2);

    private sealed record CachedEntry(string Title, string Url, DateTimeOffset CachedAtUtc);

    private static readonly Dictionary<nint, CachedEntry> Cache = new();
    private static readonly object CacheLock = new();

    public static string? TryGetActiveTabUrl(nint hwnd, string processName, string windowTitle)
    {
        if (hwnd == 0 || string.IsNullOrWhiteSpace(processName))
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        var titleKey = windowTitle?.Trim() ?? string.Empty;

        lock (CacheLock)
        {
            if (Cache.TryGetValue(hwnd, out var cached) &&
                string.Equals(cached.Title, titleKey, StringComparison.Ordinal) &&
                now - cached.CachedAtUtc <= CacheDuration)
            {
                return string.IsNullOrEmpty(cached.Url) ? null : cached.Url;
            }
        }

        var rawUrl = ReadAddressBarViaUia(hwnd);
        var normalized = NormalizeAddressBarText(rawUrl);

        lock (CacheLock)
        {
            if (Cache.Count >= MaxCacheEntries)
            {
                Cache.Clear();
            }

            Cache[hwnd] = new CachedEntry(titleKey, normalized ?? string.Empty, now);
        }

        return normalized;
    }

    internal static string? NormalizeAddressBarText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (trimmed.Contains(' ', StringComparison.Ordinal))
        {
            return null;
        }

        var lower = trimmed.ToLowerInvariant();
        if (lower.StartsWith("chrome://", StringComparison.Ordinal) ||
            lower.StartsWith("edge://", StringComparison.Ordinal) ||
            lower.StartsWith("about:", StringComparison.Ordinal) ||
            lower.StartsWith("brave://", StringComparison.Ordinal) ||
            lower.StartsWith("opera://", StringComparison.Ordinal) ||
            lower.StartsWith("vivaldi://", StringComparison.Ordinal) ||
            lower.StartsWith("chrome-extension://", StringComparison.Ordinal) ||
            lower.StartsWith("moz-extension://", StringComparison.Ordinal) ||
            lower.StartsWith("file://", StringComparison.Ordinal))
        {
            return null;
        }

        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            if (!trimmed.Contains('.', StringComparison.Ordinal))
            {
                return null;
            }

            trimmed = "https://" + trimmed;
        }

        return WebsiteCatalog.TryCreateHttpUri(trimmed, out var uri) ? uri.ToString() : null;
    }

    private static string? ReadAddressBarViaUia(nint hwnd)
    {
        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            if (root is null)
            {
                return null;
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
                string automationId;
                try
                {
                    controlType = current.Current.ControlType;
                    name = current.Current.Name ?? string.Empty;
                    automationId = current.Current.AutomationId ?? string.Empty;
                }
                catch
                {
                    continue;
                }

                // Never walk into web page DOM content or tab strips.
                if (controlType == ControlType.Document ||
                    controlType == ControlType.Tab ||
                    controlType == ControlType.TabItem)
                {
                    continue;
                }

                if (controlType == ControlType.Edit && IsAddressBarElement(automationId, name))
                {
                    try
                    {
                        if (current.TryGetCurrentPattern(ValuePattern.Pattern, out var patternObj) &&
                            patternObj is ValuePattern valuePattern)
                        {
                            var value = valuePattern.Current.Value;
                            if (!string.IsNullOrWhiteSpace(value))
                            {
                                return value;
                            }
                        }
                    }
                    catch
                    {
                    }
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
                }
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    private static bool IsAddressBarElement(string automationId, string name)
    {
        if (automationId.Equals("urlbar-input", StringComparison.OrdinalIgnoreCase) ||
            automationId.Equals("view_1012", StringComparison.OrdinalIgnoreCase) ||
            automationId.Equals("view_1022", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return name.Contains("Address and search bar", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Address bar", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Search or enter address", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Search with", StringComparison.OrdinalIgnoreCase);
    }
}
