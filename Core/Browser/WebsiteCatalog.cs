using System.Globalization;
using System.Net;

namespace Presence.Core;

public static class WebsiteCatalog
{
    public sealed record WebsiteInfo(
        string Name,
        string IconUrl,
        ActivityKind Kind,
        string HostKey,
        bool IsMediaSite = false);

    public sealed record SearchQueryInfo(
        string EngineName,
        string IconUrl,
        string Query,
        string SessionPrefix);

    private static readonly HashSet<string> InternalPages = new(StringComparer.OrdinalIgnoreCase)
    {
        "New Tab",
        "Settings",
        "Extensions",
        "Start Page",
        "History",
        "Downloads",
        "Bookmarks",
        "Flags",
        "About",
        "Private Browsing",
        "InPrivate"
    };

    private static readonly Dictionary<string, WebsiteInfo> ExactHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["canva.com"] = new("Canva", ConfigStore.CanvaIconUrl, ActivityKind.Watching, "canva"),
        ["google.com"] = new("Google", ConfigStore.GoogleIconUrl, ActivityKind.Watching, "google"),
        ["mail.google.com"] = new("Gmail", ConfigStore.Icon("gmail.png"), ActivityKind.Watching, "gmail"),
        ["calendar.google.com"] = new("Google Calendar", ConfigStore.Icon("google-calendar.png"), ActivityKind.Watching, "gcal"),
        ["drive.google.com"] = new("Google Drive", FaviconUrl("drive.google.com"), ActivityKind.Watching, "gdrive"),
        ["gemini.google.com"] = new("Gemini", ConfigStore.Icon("google-gemini.png"), ActivityKind.Watching, "gemini"),
        ["maps.google.com"] = new("Google Maps", ConfigStore.Icon("google-maps.png"), ActivityKind.Watching, "gmaps"),
        ["youtube.com"] = new("YouTube", ConfigStore.YouTubeSquareIconUrl, ActivityKind.Watching, "youtube", true),
        ["m.youtube.com"] = new("YouTube", ConfigStore.YouTubeSquareIconUrl, ActivityKind.Watching, "youtube", true),
        ["youtu.be"] = new("YouTube", ConfigStore.YouTubeSquareIconUrl, ActivityKind.Watching, "youtube", true),
        ["music.youtube.com"] = new("YouTube Music", ConfigStore.Icon("youtube-music.png"), ActivityKind.Listening, "ytmusic", true),
        ["netflix.com"] = new("Netflix", ConfigStore.Icon("netflix.png"), ActivityKind.Watching, "netflix", true),
        ["twitch.tv"] = new("Twitch", ConfigStore.Icon("twitch.png"), ActivityKind.Watching, "twitch", true),
        ["primevideo.com"] = new("Prime Video", ConfigStore.Icon("prime-video.png"), ActivityKind.Watching, "prime", true),
        ["disneyplus.com"] = new("Disney+", ConfigStore.Icon("disney-plus.png"), ActivityKind.Watching, "disney", true),
        ["crunchyroll.com"] = new("Crunchyroll", ConfigStore.Icon("crunchyroll.png"), ActivityKind.Watching, "crunchyroll", true),
        ["open.spotify.com"] = new("Spotify", ConfigStore.Icon("spotify.png"), ActivityKind.Listening, "spotify", true),
        ["soundcloud.com"] = new("SoundCloud", ConfigStore.Icon("soundcloud.png"), ActivityKind.Listening, "soundcloud", true),
        ["github.com"] = new("GitHub", ConfigStore.Icon("github.png"), ActivityKind.Watching, "github"),
        ["gist.github.com"] = new("GitHub", ConfigStore.Icon("github.png"), ActivityKind.Watching, "github"),
        ["gitlab.com"] = new("GitLab", ConfigStore.Icon("gitlab.png"), ActivityKind.Watching, "gitlab"),
        ["linear.app"] = new("Linear", ConfigStore.Icon("linear.png"), ActivityKind.Watching, "linear"),
        ["chatgpt.com"] = new("ChatGPT", ConfigStore.Icon("chatgpt.png"), ActivityKind.Watching, "chatgpt"),
        ["chat.openai.com"] = new("ChatGPT", ConfigStore.Icon("chatgpt.png"), ActivityKind.Watching, "chatgpt"),
        ["claude.ai"] = new("Claude", ConfigStore.Icon("claude-ai.png"), ActivityKind.Watching, "claude"),
        ["figma.com"] = new("Figma", ConfigStore.PresetIcons["Figma"], ActivityKind.Watching, "figma"),
        ["notion.so"] = new("Notion", ConfigStore.Icon("notion.png"), ActivityKind.Watching, "notion"),
        ["notion.site"] = new("Notion", ConfigStore.Icon("notion.png"), ActivityKind.Watching, "notion"),
        ["reddit.com"] = new("Reddit", ConfigStore.Icon("reddit.png"), ActivityKind.Watching, "reddit"),
        ["old.reddit.com"] = new("Reddit", ConfigStore.Icon("reddit.png"), ActivityKind.Watching, "reddit"),
        ["instagram.com"] = new("Instagram", ConfigStore.Icon("instagram.png"), ActivityKind.Watching, "instagram"),
        ["web.whatsapp.com"] = new("WhatsApp", ConfigStore.Icon("whatsapp.png"), ActivityKind.Watching, "whatsapp"),
        ["web.telegram.org"] = new("Telegram", ConfigStore.Icon("telegram.png"), ActivityKind.Watching, "telegram"),
        ["pinterest.com"] = new("Pinterest", ConfigStore.Icon("pinterest.png"), ActivityKind.Watching, "pinterest"),
        ["tiktok.com"] = new("TikTok", ConfigStore.Icon("tiktok.png"), ActivityKind.Watching, "tiktok"),
        ["duckduckgo.com"] = new("DuckDuckGo", ConfigStore.Icon("duckduckgo.png"), ActivityKind.Watching, "ddg"),
        ["bing.com"] = new("Bing", ConfigStore.Icon("bing.png"), ActivityKind.Watching, "bing"),
        ["perplexity.ai"] = new("Perplexity", ConfigStore.Icon("perplexity.png"), ActivityKind.Watching, "perplexity"),
        ["x.com"] = new("X", FaviconUrl("x.com"), ActivityKind.Watching, "x"),
        ["twitter.com"] = new("X", FaviconUrl("x.com"), ActivityKind.Watching, "x"),
        ["wikipedia.org"] = new("Wikipedia", FaviconUrl("wikipedia.org"), ActivityKind.Watching, "wikipedia"),
        ["stackoverflow.com"] = new("Stack Overflow", FaviconUrl("stackoverflow.com"), ActivityKind.Watching, "stackoverflow"),
        ["linkedin.com"] = new("LinkedIn", FaviconUrl("linkedin.com"), ActivityKind.Watching, "linkedin"),
        ["roblox.com"] = new("Roblox", FaviconUrl("roblox.com"), ActivityKind.Playing, "roblox")
    };

    private static readonly (string Name, string IconUrl, string HostKey, string[] Suffixes)[] TitleFallbacks =
    [
        ("Canva", ConfigStore.CanvaIconUrl, "canva", ["Canva"]),
        ("Google", ConfigStore.GoogleIconUrl, "google", ["Google"]),
        ("Gmail", ConfigStore.Icon("gmail.png"), "gmail", ["Gmail"]),
        ("Google Docs", ConfigStore.Icon("google-docs.png"), "gdocs", ["Google Docs"]),
        ("Google Sheets", ConfigStore.Icon("google-sheets.png"), "gsheets", ["Google Sheets"]),
        ("Google Slides", ConfigStore.Icon("google-slides.png"), "gslides", ["Google Slides"]),
        ("Google Drive", FaviconUrl("drive.google.com"), "gdrive", ["Google Drive"]),
        ("Google Calendar", ConfigStore.Icon("google-calendar.png"), "gcal", ["Google Calendar"]),
        ("Gemini", ConfigStore.Icon("google-gemini.png"), "gemini", ["Google Gemini", "Gemini"]),
        ("ChatGPT", ConfigStore.Icon("chatgpt.png"), "chatgpt", ["ChatGPT"]),
        ("Claude", ConfigStore.Icon("claude-ai.png"), "claude", ["Claude"]),
        ("Figma", ConfigStore.PresetIcons["Figma"], "figma", ["Figma"]),
        ("Notion", ConfigStore.Icon("notion.png"), "notion", ["Notion"]),
        ("Reddit", ConfigStore.Icon("reddit.png"), "reddit", ["Reddit"]),
        ("GitHub", ConfigStore.Icon("github.png"), "github", ["GitHub"]),
        ("GitLab", ConfigStore.Icon("gitlab.png"), "gitlab", ["GitLab"]),
        ("Instagram", ConfigStore.Icon("instagram.png"), "instagram", ["Instagram"]),
        ("WhatsApp", ConfigStore.Icon("whatsapp.png"), "whatsapp", ["WhatsApp"]),
        ("Telegram", ConfigStore.Icon("telegram.png"), "telegram", ["Telegram", "Telegram Web"]),
        ("Pinterest", ConfigStore.Icon("pinterest.png"), "pinterest", ["Pinterest"]),
        ("TikTok", ConfigStore.Icon("tiktok.png"), "tiktok", ["TikTok"]),
        ("Amazon", ConfigStore.Icon("amazon.png"), "amazon", ["Amazon", "Amazon.com", "Amazon.in"]),
        ("Perplexity", ConfigStore.Icon("perplexity.png"), "perplexity", ["Perplexity"]),
        ("Wikipedia", FaviconUrl("wikipedia.org"), "wikipedia", ["Wikipedia"]),
        ("Stack Overflow", FaviconUrl("stackoverflow.com"), "stackoverflow", ["Stack Overflow"]),
        ("LinkedIn", FaviconUrl("linkedin.com"), "linkedin", ["LinkedIn"]),
        ("X", FaviconUrl("x.com"), "x", ["X", "Twitter"])
    ];

    private static readonly string[] TitleSeparators = [" - ", " — ", " – ", " | ", " · "];

    private static readonly HashSet<string> TwoPartTlds = new(StringComparer.OrdinalIgnoreCase)
    {
        "co.uk", "org.uk", "ac.uk", "gov.uk",
        "co.in", "net.in", "org.in",
        "co.jp", "ne.jp", "or.jp",
        "com.au", "net.au", "org.au",
        "com.br", "com.mx", "com.sg", "com.tw", "co.kr", "co.nz", "co.za"
    };

    public static string FaviconUrl(string host) =>
        $"https://www.google.com/s2/favicons?domain={Uri.EscapeDataString(host)}&sz=256";

    public static bool IsInternalBrowserPage(string? url, string? cleanTitle)
    {
        if (!string.IsNullOrWhiteSpace(url))
        {
            var lower = url.Trim().ToLowerInvariant();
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
                return true;
            }
        }

        if (string.IsNullOrWhiteSpace(cleanTitle))
        {
            return string.IsNullOrWhiteSpace(url);
        }

        return InternalPages.Contains(cleanTitle.Trim());
    }

    public static SearchQueryInfo? TryParseSearchQuery(string? url, string cleanTitle)
    {
        if (TryCreateHttpUri(url, out var uri))
        {
            var host = NormalizeHost(uri.Host);
            var path = uri.AbsolutePath;
            var queryParams = ParseQueryParams(uri.Query);

            if (IsGoogleSearchHost(host) &&
                (path.Equals("/search", StringComparison.OrdinalIgnoreCase) || queryParams.ContainsKey("q")))
            {
                queryParams.TryGetValue("q", out var q);
                if (!string.IsNullOrWhiteSpace(q))
                {
                    return new SearchQueryInfo("Google", ConfigStore.GoogleIconUrl, q.Trim(), "google-search");
                }

                if (path.Equals("/search", StringComparison.OrdinalIgnoreCase))
                {
                    return new SearchQueryInfo("Google", ConfigStore.GoogleIconUrl, string.Empty, "google-search");
                }
            }

            if (host.Equals("bing.com", StringComparison.OrdinalIgnoreCase) &&
                path.Equals("/search", StringComparison.OrdinalIgnoreCase))
            {
                queryParams.TryGetValue("q", out var q);
                return new SearchQueryInfo("Bing", ConfigStore.Icon("bing.png"), q?.Trim() ?? string.Empty, "bing-search");
            }

            if (host.Equals("duckduckgo.com", StringComparison.OrdinalIgnoreCase) &&
                queryParams.TryGetValue("q", out var ddgQ) &&
                !string.IsNullOrWhiteSpace(ddgQ))
            {
                return new SearchQueryInfo("DuckDuckGo", ConfigStore.Icon("duckduckgo.png"), ddgQ.Trim(), "ddg-search");
            }

            if (host.Equals("search.brave.com", StringComparison.OrdinalIgnoreCase) &&
                path.StartsWith("/search", StringComparison.OrdinalIgnoreCase))
            {
                queryParams.TryGetValue("q", out var q);
                return new SearchQueryInfo("Brave Search", ConfigStore.Icon("brave.png"), q?.Trim() ?? string.Empty, "brave-search");
            }

            if (host.Equals("search.yahoo.com", StringComparison.OrdinalIgnoreCase) &&
                path.StartsWith("/search", StringComparison.OrdinalIgnoreCase))
            {
                queryParams.TryGetValue("p", out var p);
                return new SearchQueryInfo("Yahoo Search", FaviconUrl("search.yahoo.com"), p?.Trim() ?? string.Empty, "yahoo-search");
            }

            if (host.Equals("ecosia.org", StringComparison.OrdinalIgnoreCase) &&
                path.StartsWith("/search", StringComparison.OrdinalIgnoreCase))
            {
                queryParams.TryGetValue("q", out var q);
                return new SearchQueryInfo("Ecosia", FaviconUrl("ecosia.org"), q?.Trim() ?? string.Empty, "ecosia-search");
            }

            if ((host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) ||
                 host.Equals("m.youtube.com", StringComparison.OrdinalIgnoreCase)) &&
                path.Equals("/results", StringComparison.OrdinalIgnoreCase) &&
                queryParams.TryGetValue("search_query", out var ytQ))
            {
                return new SearchQueryInfo("YouTube", ConfigStore.YouTubeSquareIconUrl, ytQ.Trim(), "youtube-search");
            }
        }

        if (string.IsNullOrWhiteSpace(cleanTitle))
        {
            return null;
        }

        var trimmed = cleanTitle.Trim();
        if (TryStripSearchSuffix(trimmed, [" - Google Search", " — Google Search"], out var googleQuery))
        {
            return new SearchQueryInfo("Google", ConfigStore.GoogleIconUrl, googleQuery, "google-search");
        }

        if (TryStripSearchSuffix(trimmed, [" - Search", " — Search"], out var bingQuery))
        {
            return new SearchQueryInfo("Bing", ConfigStore.Icon("bing.png"), bingQuery, "bing-search");
        }

        if (TryStripSearchSuffix(trimmed, [" at DuckDuckGo"], out var ddgQuery))
        {
            return new SearchQueryInfo("DuckDuckGo", ConfigStore.Icon("duckduckgo.png"), ddgQuery, "ddg-search");
        }

        if (TryStripSearchSuffix(trimmed, [" - Brave Search", " — Brave Search"], out var braveQuery))
        {
            return new SearchQueryInfo("Brave Search", ConfigStore.Icon("brave.png"), braveQuery, "brave-search");
        }

        if (TryStripSearchSuffix(trimmed, [" - Yahoo Search Results"], out var yahooQuery))
        {
            return new SearchQueryInfo("Yahoo Search", FaviconUrl("search.yahoo.com"), yahooQuery, "yahoo-search");
        }

        return null;
    }

    public static WebsiteInfo? ResolveWebsite(string? url, string cleanTitle, string? favIconUrl = null)
    {
        if (IsInternalBrowserPage(url, cleanTitle))
        {
            return null;
        }

        if (TryCreateHttpUri(url, out var uri))
        {
            var host = NormalizeHost(uri.Host);
            if (IsLocalOrPrivateHost(host))
            {
                return null;
            }

            if (host.Equals("docs.google.com", StringComparison.OrdinalIgnoreCase))
            {
                var path = uri.AbsolutePath.ToLowerInvariant();
                if (path.StartsWith("/spreadsheets", StringComparison.Ordinal))
                {
                    return new WebsiteInfo("Google Sheets", ConfigStore.Icon("google-sheets.png"), ActivityKind.Watching, "gsheets");
                }

                if (path.StartsWith("/presentation", StringComparison.Ordinal))
                {
                    return new WebsiteInfo("Google Slides", ConfigStore.Icon("google-slides.png"), ActivityKind.Watching, "gslides");
                }

                return new WebsiteInfo("Google Docs", ConfigStore.Icon("google-docs.png"), ActivityKind.Watching, "gdocs");
            }

            if (ExactHosts.TryGetValue(host, out var exact))
            {
                return exact;
            }

            var rootDomain = GetRegistrableDomain(host);
            if (ExactHosts.TryGetValue(rootDomain, out var rootExact))
            {
                return rootExact;
            }

            if (IsGoogleSearchHost(host))
            {
                return new WebsiteInfo("Google", ConfigStore.GoogleIconUrl, ActivityKind.Watching, "google");
            }

            if (IsAmazonHost(host))
            {
                return new WebsiteInfo("Amazon", ConfigStore.Icon("amazon.png"), ActivityKind.Watching, "amazon");
            }

            var displayName = FormatSiteNameFromHost(rootDomain);
            var iconUrl = PickReliableIconUrl(host, favIconUrl);
            return new WebsiteInfo(displayName, iconUrl, ActivityKind.Watching, rootDomain.ToLowerInvariant());
        }

        if (string.IsNullOrWhiteSpace(cleanTitle))
        {
            return null;
        }

        var trimmedTitle = cleanTitle.Trim();
        foreach (var (name, iconUrl, hostKey, suffixes) in TitleFallbacks)
        {
            foreach (var token in suffixes)
            {
                if (trimmedTitle.Equals(token, StringComparison.OrdinalIgnoreCase))
                {
                    return new WebsiteInfo(name, iconUrl, ActivityKind.Watching, hostKey);
                }

                foreach (var sep in TitleSeparators)
                {
                    if (trimmedTitle.EndsWith(sep + token, StringComparison.OrdinalIgnoreCase) ||
                        trimmedTitle.StartsWith(token + sep, StringComparison.OrdinalIgnoreCase))
                    {
                        return new WebsiteInfo(name, iconUrl, ActivityKind.Watching, hostKey);
                    }
                }
            }
        }

        return null;
    }

    public static string StripSiteNameFromTitle(string title, string siteName)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(siteName))
        {
            return title?.Trim() ?? string.Empty;
        }

        var trimmed = title.Trim();
        if (trimmed.Equals(siteName, StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        foreach (var sep in TitleSeparators)
        {
            var suffix = sep + siteName;
            if (trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return trimmed[..^suffix.Length].Trim();
            }

            var prefix = siteName + sep;
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return trimmed[prefix.Length..].Trim();
            }
        }

        return trimmed;
    }

    public static bool TryCreateHttpUri(string? rawUrl, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return false;
        }

        var candidate = rawUrl.Trim();
        if (!candidate.Contains("://", StringComparison.Ordinal))
        {
            if (candidate.Contains(' ', StringComparison.Ordinal) || !candidate.Contains('.', StringComparison.Ordinal))
            {
                return false;
            }

            candidate = "https://" + candidate;
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (!parsed.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !parsed.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(parsed.Host))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    private static string PickReliableIconUrl(string host, string? favIconUrl)
    {
        if (!string.IsNullOrWhiteSpace(favIconUrl) &&
            Uri.TryCreate(favIconUrl.Trim(), UriKind.Absolute, out var iconUri) &&
            (iconUri.Scheme == Uri.UriSchemeHttp || iconUri.Scheme == Uri.UriSchemeHttps))
        {
            var path = iconUri.AbsolutePath.ToLowerInvariant();
            if ((path.EndsWith(".png", StringComparison.Ordinal) ||
                 path.EndsWith(".jpg", StringComparison.Ordinal) ||
                 path.EndsWith(".jpeg", StringComparison.Ordinal) ||
                 path.EndsWith(".webp", StringComparison.Ordinal)) &&
                !IsLocalOrPrivateHost(iconUri.Host))
            {
                return iconUri.ToString();
            }
        }

        return FaviconUrl(host);
    }

    private static string NormalizeHost(string host)
    {
        var h = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (h.StartsWith("www.", StringComparison.Ordinal))
        {
            h = h[4..];
        }

        return h;
    }

    private static bool IsLocalOrPrivateHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return true;
        }

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IPAddress.TryParse(host, out var ip))
        {
            return IPAddress.IsLoopback(ip);
        }

        return !host.Contains('.', StringComparison.Ordinal);
    }

    private static bool IsGoogleSearchHost(string host) =>
        host.Equals("google.com", StringComparison.OrdinalIgnoreCase) ||
        host.StartsWith("google.co.", StringComparison.OrdinalIgnoreCase) ||
        host.StartsWith("google.com.", StringComparison.OrdinalIgnoreCase) ||
        (host.StartsWith("google.", StringComparison.OrdinalIgnoreCase) && host.Count(c => c == '.') == 1);

    private static bool IsAmazonHost(string host) =>
        host.Equals("amazon.com", StringComparison.OrdinalIgnoreCase) ||
        host.StartsWith("amazon.co.", StringComparison.OrdinalIgnoreCase) ||
        (host.StartsWith("amazon.", StringComparison.OrdinalIgnoreCase) && host.Count(c => c == '.') == 1);

    private static string GetRegistrableDomain(string host)
    {
        var parts = host.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 2)
        {
            return host;
        }

        var lastTwo = $"{parts[^2]}.{parts[^1]}";
        if (TwoPartTlds.Contains(lastTwo) && parts.Length >= 3)
        {
            return $"{parts[^3]}.{lastTwo}";
        }

        return lastTwo;
    }

    private static string FormatSiteNameFromHost(string rootDomain)
    {
        var label = rootDomain.Split('.', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? rootDomain;
        if (string.IsNullOrWhiteSpace(label))
        {
            return "Website";
        }

        var words = label.Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries);
        var formatted = words.Select(w =>
            w.Length <= 2
                ? w.ToUpperInvariant()
                : char.ToUpper(w[0], CultureInfo.InvariantCulture) + w[1..]);

        return string.Join(' ', formatted);
    }

    private static bool TryStripSearchSuffix(string title, string[] suffixes, out string query)
    {
        query = string.Empty;
        foreach (var suffix in suffixes)
        {
            if (title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                query = title[..^suffix.Length].Trim();
                return true;
            }
        }

        return false;
    }

    private static Dictionary<string, string> ParseQueryParams(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(query))
        {
            return result;
        }

        var trimmed = query.StartsWith('?') ? query[1..] : query;
        foreach (var pair in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx <= 0)
            {
                continue;
            }

            var key = Uri.UnescapeDataString(pair[..idx].Replace('+', ' '));
            var value = Uri.UnescapeDataString(pair[(idx + 1)..].Replace('+', ' '));
            result[key] = value;
        }

        return result;
    }
}
