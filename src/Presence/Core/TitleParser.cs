using System.IO;
using System.Text.RegularExpressions;

namespace Presence.Core;

public static partial class TitleParser
{
    private static readonly HashSet<string> NonFileEditorTabs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Welcome",
        "Get Started",
        "Settings",
        "Keyboard Shortcuts",
        "Extensions",
        "Release Notes",
        "Untitled"
    };

    private static readonly string[] VsCodeSuffixes =
    [
        "Visual Studio Code - Insiders",
        "Visual Studio Code",
        "VSCodium",
        "Google Antigravity",
        "Antigravity",
        "Cursor",
        "Windsurf"
    ];

    private static readonly HashSet<string> KnownFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "cs", "fs", "vb", "xaml", "axaml", "csproj", "sln",
        "ts", "tsx", "js", "jsx", "mjs", "cjs", "json", "jsonc",
        "py", "pyw", "ipynb", "java", "kt", "kts", "scala", "go", "rs",
        "c", "h", "cpp", "hpp", "cc", "cxx", "m", "mm", "swift",
        "rb", "php", "lua", "pl", "r", "dart", "zig", "nim", "ex", "exs", "erl", "hs", "ml",
        "html", "htm", "css", "scss", "sass", "less", "vue", "svelte", "astro",
        "xml", "svg", "yaml", "yml", "toml", "ini", "cfg", "conf", "env", "properties",
        "md", "mdx", "txt", "rst", "tex", "csv", "tsv", "sql", "graphql", "gql", "proto",
        "sh", "bash", "zsh", "ps1", "psm1", "bat", "cmd", "lock", "log",
        "blend", "fbx", "obj", "png", "jpg", "jpeg", "webp", "gif", "pdf", "doc", "docx", "xlsx"
    };

    private static readonly (string Suffix, string DisplayName)[] BrowserSuffixes =
    [
        (" - Google Chrome", "Google Chrome"),
        (" — Google Chrome", "Google Chrome"),
        (" - Microsoft Edge", "Microsoft Edge"),
        (" — Microsoft Edge", "Microsoft Edge"),
        (" — Mozilla Firefox", "Mozilla Firefox"),
        (" - Mozilla Firefox", "Mozilla Firefox"),
        (" - Brave", "Brave"),
        (" — Brave", "Brave"),
        (" - Opera", "Opera"),
        (" — Opera", "Opera"),
        (" - Vivaldi", "Vivaldi"),
        (" — Vivaldi", "Vivaldi"),
        (" — Zen Browser", "Zen Browser"),
        (" - Zen Browser", "Zen Browser"),
        (" - Arc", "Arc"),
        (" — Arc", "Arc"),
        (" — Waterfox", "Waterfox"),
        (" - Waterfox", "Waterfox"),
        (" — Floorp", "Floorp"),
        (" - Floorp", "Floorp")
    ];

    public static DetectedActivity ParseRuleActivity(AppRule rule, ForegroundWindowInfo win, string defaultClientId)
    {
        var clientId = ResolveClientId(rule.ClientId, defaultClientId);
        var title = win.Title?.Trim() ?? string.Empty;

        return rule.Parser switch
        {
            ParserMode.VsCodeLike => ParseVsCodeLike(rule, win.Pid, title, clientId),
            ParserMode.Blender => ParseBlender(rule, win.Pid, title, clientId),
            ParserMode.Figma => ParseFigma(rule, win.Pid, title, clientId),
            ParserMode.ClaudeDesktop => ParseClaudeDesktop(rule, win.Pid, title, clientId),
            ParserMode.CodexDesktop => ParseCodexDesktop(rule, win.Pid, title, clientId),
            ParserMode.VisualStudio => ParseVisualStudio(rule, win.Pid, title, clientId),
            ParserMode.JetBrains => ParseJetBrains(rule, win.Pid, title, clientId),
            ParserMode.CliCwd => BuildCliActivity(rule, win.Pid, string.Empty, defaultClientId),
            _ => ParseGenericOrTemplate(rule, win.Pid, title, clientId)
        };
    }

    public static DetectedActivity BuildCliActivity(AppRule rule, int pid, string folderName, string defaultClientId)
    {
        var clientId = ResolveClientId(rule.ClientId, defaultClientId);
        var hasCustomClientId = !string.IsNullOrWhiteSpace(rule.ClientId);

        string details;
        string state;
        int statusDisplayType;

        if (!hasCustomClientId)
        {
            details = !string.IsNullOrWhiteSpace(rule.DetailsTemplate)
                ? ApplyTemplate(rule.DetailsTemplate, rule.Name, folderName, string.Empty, folderName)
                : rule.Name;
            state = !string.IsNullOrWhiteSpace(rule.StateTemplate)
                ? ApplyTemplate(rule.StateTemplate, rule.Name, folderName, string.Empty, folderName)
                : !string.IsNullOrWhiteSpace(folderName)
                    ? $"In {folderName}"
                    : "Terminal";
            statusDisplayType = 2;
        }
        else
        {
            details = !string.IsNullOrWhiteSpace(rule.DetailsTemplate)
                ? ApplyTemplate(rule.DetailsTemplate, rule.Name, folderName, string.Empty, folderName)
                : !string.IsNullOrWhiteSpace(folderName)
                    ? $"In {folderName}"
                    : $"Running {rule.Name}";
            state = !string.IsNullOrWhiteSpace(rule.StateTemplate)
                ? ApplyTemplate(rule.StateTemplate, rule.Name, folderName, string.Empty, folderName)
                : "Terminal";
            statusDisplayType = 0;
        }

        return new DetectedActivity(
            RuleId: rule.Id,
            AppName: rule.Name,
            Kind: rule.ActivityType,
            Details: details,
            State: state,
            LargeImage: rule.ImageUrl,
            LargeText: rule.Name,
            SmallImage: rule.SmallImageUrl,
            SmallText: string.Empty,
            ClientId: clientId,
            SourcePid: pid,
            SessionKey: $"{rule.Id}:{folderName}",
            StatusDisplayType: statusDisplayType);
    }

    public static DetectedActivity ParseBrowserActivity(
        ForegroundWindowInfo win,
        BrowserSettings settings,
        string defaultClientId,
        BrowserMediaInfo? media = null)
    {
        var clientId = ResolveClientId(settings.ClientId, defaultClientId);
        var (cleanTitle, browserName, browserIcon) = StripBrowserChrome(win.ProcessName, win.Title);
        cleanTitle = UnreadPrefixRegex().Replace(cleanTitle, string.Empty).Trim();

        var (mediaStart, mediaEnd) = ComputeMediaTimestamps(media);
        var mediaTitle = settings.ShowVideoTitles && media is not null && !string.IsNullOrWhiteSpace(media.Title)
            ? media.Title.Trim()
            : string.Empty;

        // Site-specific detection
        if (TryExtractSiteTitle(cleanTitle, "YouTube Music", out var ytMusicTrack))
        {
            var resolved = !string.IsNullOrEmpty(ytMusicTrack) ? ytMusicTrack : mediaTitle;
            var details = string.IsNullOrEmpty(resolved)
                ? "Browsing YouTube Music"
                : settings.ShowVideoTitles ? resolved : "Listening to music";
            return BrowserActivity(win.Pid, "YouTube Music", ActivityKind.Listening, details, "YouTube Music",
                ConfigStore.Icon("youtube-music.png"), clientId, $"browser:ytmusic:{details}",
                string.IsNullOrEmpty(resolved) ? null : mediaStart,
                string.IsNullOrEmpty(resolved) ? null : mediaEnd);
        }

        if (TryExtractSiteTitle(cleanTitle, "YouTube", out var ytVideo))
        {
            var resolved = !string.IsNullOrEmpty(ytVideo) ? ytVideo : mediaTitle;
            var details = string.IsNullOrEmpty(resolved)
                ? "Browsing YouTube"
                : settings.ShowVideoTitles ? resolved : "Watching a video";
            return BrowserActivity(win.Pid, "YouTube", ActivityKind.Watching, details, "YouTube",
                ConfigStore.YouTubeSquareIconUrl, clientId, $"browser:youtube:{details}",
                string.IsNullOrEmpty(resolved) ? null : mediaStart,
                string.IsNullOrEmpty(resolved) ? null : mediaEnd);
        }

        if (TryExtractSiteTitle(cleanTitle, "Twitch", out var twitchTitle))
        {
            var resolved = !string.IsNullOrEmpty(twitchTitle) ? twitchTitle : mediaTitle;
            var details = string.IsNullOrEmpty(resolved)
                ? "Browsing Twitch"
                : settings.ShowVideoTitles ? resolved : "Watching a stream";
            return BrowserActivity(win.Pid, "Twitch", ActivityKind.Watching, details, "Twitch",
                ConfigStore.Icon("twitch.png"), clientId, $"browser:twitch:{details}",
                string.IsNullOrEmpty(resolved) ? null : mediaStart,
                string.IsNullOrEmpty(resolved) ? null : mediaEnd);
        }

        if (TryExtractSiteTitle(cleanTitle, "Netflix", out var netflixTitle))
        {
            var resolved = !string.IsNullOrEmpty(netflixTitle) ? netflixTitle : mediaTitle;
            var details = string.IsNullOrEmpty(resolved)
                ? "Browsing Netflix"
                : settings.ShowVideoTitles ? resolved : "Watching Netflix";
            return BrowserActivity(win.Pid, "Netflix", ActivityKind.Watching, details, "Netflix",
                ConfigStore.Icon("netflix.png"), clientId, $"browser:netflix:{details}",
                string.IsNullOrEmpty(resolved) ? null : mediaStart,
                string.IsNullOrEmpty(resolved) ? null : mediaEnd);
        }

        if (TryExtractSiteTitle(cleanTitle, "Prime Video", out var primeTitle))
        {
            var resolved = !string.IsNullOrEmpty(primeTitle) ? primeTitle : mediaTitle;
            var details = string.IsNullOrEmpty(resolved)
                ? "Browsing Prime Video"
                : settings.ShowVideoTitles ? resolved : "Watching Prime Video";
            return BrowserActivity(win.Pid, "Prime Video", ActivityKind.Watching, details, "Prime Video",
                ConfigStore.Icon("prime-video.png"), clientId, $"browser:prime:{details}",
                string.IsNullOrEmpty(resolved) ? null : mediaStart,
                string.IsNullOrEmpty(resolved) ? null : mediaEnd);
        }

        if (TryExtractSiteTitle(cleanTitle, "Disney+", out var disneyTitle))
        {
            var resolved = !string.IsNullOrEmpty(disneyTitle) ? disneyTitle : mediaTitle;
            var details = string.IsNullOrEmpty(resolved)
                ? "Browsing Disney+"
                : settings.ShowVideoTitles ? resolved : "Watching Disney+";
            return BrowserActivity(win.Pid, "Disney+", ActivityKind.Watching, details, "Disney+",
                ConfigStore.Icon("disney-plus.png"), clientId, $"browser:disney:{details}",
                string.IsNullOrEmpty(resolved) ? null : mediaStart,
                string.IsNullOrEmpty(resolved) ? null : mediaEnd);
        }

        if (TryExtractSiteTitle(cleanTitle, "Crunchyroll", out var crunchyTitle))
        {
            var resolved = !string.IsNullOrEmpty(crunchyTitle) ? crunchyTitle : mediaTitle;
            var details = string.IsNullOrEmpty(resolved)
                ? "Browsing Crunchyroll"
                : settings.ShowVideoTitles ? resolved : "Watching anime";
            return BrowserActivity(win.Pid, "Crunchyroll", ActivityKind.Watching, details, "Crunchyroll",
                ConfigStore.Icon("crunchyroll.png"), clientId, $"browser:crunchyroll:{details}",
                string.IsNullOrEmpty(resolved) ? null : mediaStart,
                string.IsNullOrEmpty(resolved) ? null : mediaEnd);
        }

        if (TryExtractSiteTitle(cleanTitle, "Spotify", out var spotifyTitle) ||
            cleanTitle.Contains("Spotify – Web Player", StringComparison.OrdinalIgnoreCase))
        {
            var resolved = !string.IsNullOrEmpty(spotifyTitle) && !cleanTitle.StartsWith("Spotify – Web Player", StringComparison.OrdinalIgnoreCase)
                ? spotifyTitle
                : mediaTitle;
            var details = string.IsNullOrEmpty(resolved)
                ? "Listening on Spotify"
                : settings.ShowVideoTitles ? resolved : "Listening on Spotify";
            return BrowserActivity(win.Pid, "Spotify", ActivityKind.Listening, details, "Spotify",
                ConfigStore.Icon("spotify.png"), clientId, $"browser:spotify:{details}",
                string.IsNullOrEmpty(resolved) ? null : mediaStart,
                string.IsNullOrEmpty(resolved) ? null : mediaEnd);
        }

        if (TryExtractSiteTitle(cleanTitle, "SoundCloud", out var scTitle))
        {
            var resolved = !string.IsNullOrEmpty(scTitle) ? scTitle : mediaTitle;
            var details = string.IsNullOrEmpty(resolved)
                ? "Browsing SoundCloud"
                : settings.ShowVideoTitles ? resolved : "Listening on SoundCloud";
            return BrowserActivity(win.Pid, "SoundCloud", ActivityKind.Listening, details, "SoundCloud",
                ConfigStore.Icon("soundcloud.png"), clientId, $"browser:soundcloud:{details}",
                string.IsNullOrEmpty(resolved) ? null : mediaStart,
                string.IsNullOrEmpty(resolved) ? null : mediaEnd);
        }

        if (cleanTitle.EndsWith(" - Google Search", StringComparison.OrdinalIgnoreCase) ||
            cleanTitle.EndsWith(" - Search", StringComparison.OrdinalIgnoreCase) ||
            cleanTitle.EndsWith(" at DuckDuckGo", StringComparison.OrdinalIgnoreCase) ||
            cleanTitle.Equals("Google", StringComparison.OrdinalIgnoreCase))
        {
            var details = settings.ShowPageTitles && !string.IsNullOrWhiteSpace(cleanTitle)
                ? cleanTitle
                : "Searching the web";
            return BrowserActivity(win.Pid, browserName, ActivityKind.Watching, details, browserName,
                browserIcon, clientId, $"browser:{browserName}:search");
        }

        if (TryStripSiteSuffix(cleanTitle, "GitHub", out var ghTitle) ||
            cleanTitle.StartsWith("GitHub", StringComparison.OrdinalIgnoreCase))
        {
            var details = settings.ShowPageTitles && !string.IsNullOrEmpty(ghTitle)
                ? ghTitle
                : "Browsing GitHub";
            return BrowserActivity(win.Pid, "GitHub", ActivityKind.Watching, details, "GitHub",
                ConfigStore.Icon("github.png"), clientId, $"browser:github:{details}");
        }

        if (string.IsNullOrWhiteSpace(cleanTitle) ||
            cleanTitle.Equals("New Tab", StringComparison.OrdinalIgnoreCase) ||
            cleanTitle.Equals("Settings", StringComparison.OrdinalIgnoreCase) ||
            cleanTitle.Equals("Extensions", StringComparison.OrdinalIgnoreCase) ||
            cleanTitle.Equals("Start Page", StringComparison.OrdinalIgnoreCase))
        {
            return BrowserActivity(win.Pid, browserName, ActivityKind.Watching, "Browsing", browserName,
                browserIcon, clientId, $"browser:{browserName}");
        }

        var genericDetails = settings.ShowPageTitles ? cleanTitle : "Browsing the web";
        return BrowserActivity(win.Pid, browserName, ActivityKind.Watching, genericDetails, browserName,
            browserIcon, clientId, $"browser:{browserName}:web");
    }

    private static DetectedActivity ParseVsCodeLike(AppRule rule, int pid, string rawTitle, string clientId)
    {
        var hasCustomClientId = !string.IsNullOrWhiteSpace(rule.ClientId);
        var title = DirtyIndicatorRegex().Replace(rawTitle, string.Empty).Trim();
        title = AdminTagRegex().Replace(title, string.Empty).Trim();

        // Strip multi-segment suffix first so splitting on " - " keeps segments clean.
        const string insidersSuffix = " - Visual Studio Code - Insiders";
        if (title.EndsWith(insidersSuffix, StringComparison.OrdinalIgnoreCase))
        {
            title = title[..^insidersSuffix.Length].Trim();
        }
        else if (title.Equals("Visual Studio Code - Insiders", StringComparison.OrdinalIgnoreCase))
        {
            title = string.Empty;
        }

        var folder = string.Empty;
        var file = string.Empty;

        if (!string.IsNullOrWhiteSpace(title))
        {
            var parts = SeparatorSplitRegex().Split(title)
                .Select(p => p.Trim())
                .Where(p => p.Length > 0)
                .ToList();

            var editorNames = VsCodeSuffixes
                .Append(rule.Name)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var appIdx = parts.FindIndex(p => editorNames.Contains(AdminTagRegex().Replace(p, string.Empty).Trim()));

            if (appIdx > 0 && appIdx < parts.Count - 1)
            {
                var afterApp = string.Join(" - ", parts.Skip(appIdx + 1));
                if (appIdx == 1 && LooksLikeFileName(parts[0]) && !LooksLikeFileName(afterApp))
                {
                    // Format: "<file> - <App> - <folder>"
                    file = parts[0];
                    folder = StripWorkspaceQualifier(afterApp);
                }
                else if (appIdx >= 2 && LooksLikeFileName(parts[0]) && !LooksLikeFileName(afterApp))
                {
                    // Format: "<file> - <folder> - <App> - <profile>"
                    file = parts[0];
                    folder = StripWorkspaceQualifier(parts[appIdx - 1]);
                }
                else
                {
                    // Format: "<folder> - <App> - <file or chat>" (e.g. Antigravity)
                    folder = StripWorkspaceQualifier(parts[appIdx - 1]);
                    file = afterApp;
                }
            }
            else if (appIdx == 0)
            {
                // Format: "<App> - <folder or file> [- <file>]"
                if (parts.Count == 2)
                {
                    if (LooksLikeFileName(parts[1]))
                    {
                        file = parts[1];
                    }
                    else
                    {
                        folder = StripWorkspaceQualifier(parts[1]);
                    }
                }
                else if (parts.Count >= 3)
                {
                    folder = StripWorkspaceQualifier(parts[1]);
                    file = string.Join(" - ", parts.Skip(2));
                }
            }
            else
            {
                if (appIdx == parts.Count - 1)
                {
                    parts.RemoveAt(appIdx);
                }

                // Format: "[<file> - ]<folder>" or "<folder> - <file>"
                if (parts.Count == 2 && !LooksLikeFileName(parts[0]) && LooksLikeFileName(parts[1]))
                {
                    folder = StripWorkspaceQualifier(parts[0]);
                    file = parts[1];
                }
                else if (parts.Count >= 2)
                {
                    file = parts[0];
                    folder = StripWorkspaceQualifier(parts[^1]);
                }
                else if (parts.Count == 1)
                {
                    var single = StripWorkspaceQualifier(parts[0]);
                    if (!NonFileEditorTabs.Contains(single))
                    {
                        if (LooksLikeFileName(single))
                        {
                            file = single;
                        }
                        else
                        {
                            folder = single;
                        }
                    }
                }
            }

            if (NonFileEditorTabs.Contains(file))
            {
                file = string.Empty;
            }
        }

        var effectiveFile = rule.ShowFileName ? file : string.Empty;
        var effectiveTitle = rule.ShowFileName ? title : folder;
        string details;
        string state;
        int statusDisplayType;

        if (!hasCustomClientId)
        {
            details = !string.IsNullOrWhiteSpace(rule.DetailsTemplate)
                ? ApplyTemplate(rule.DetailsTemplate, rule.Name, folder, effectiveFile, effectiveTitle)
                : rule.Name;

            if (!string.IsNullOrWhiteSpace(rule.StateTemplate))
            {
                state = ApplyTemplate(rule.StateTemplate, rule.Name, folder, effectiveFile, effectiveTitle);
            }
            else if (!string.IsNullOrEmpty(folder) && !string.IsNullOrEmpty(effectiveFile))
            {
                state = $"In {folder} - {effectiveFile}";
            }
            else if (!string.IsNullOrEmpty(folder))
            {
                state = $"In {folder}";
            }
            else if (!string.IsNullOrEmpty(effectiveFile))
            {
                state = $"Editing {effectiveFile}";
            }
            else
            {
                state = "Idle";
            }

            statusDisplayType = 2;
        }
        else
        {
            details = !string.IsNullOrWhiteSpace(rule.DetailsTemplate)
                ? ApplyTemplate(rule.DetailsTemplate, rule.Name, folder, effectiveFile, effectiveTitle)
                : !string.IsNullOrEmpty(folder)
                    ? $"In {folder}"
                    : $"In {rule.Name}";

            state = !string.IsNullOrWhiteSpace(rule.StateTemplate)
                ? ApplyTemplate(rule.StateTemplate, rule.Name, folder, effectiveFile, effectiveTitle)
                : !string.IsNullOrEmpty(effectiveFile)
                    ? $"Editing {effectiveFile}"
                    : rule.Name;

            statusDisplayType = 0;
        }

        return new DetectedActivity(
            RuleId: rule.Id,
            AppName: rule.Name,
            Kind: rule.ActivityType,
            Details: details,
            State: state,
            LargeImage: rule.ImageUrl,
            LargeText: rule.Name,
            SmallImage: rule.SmallImageUrl,
            SmallText: string.Empty,
            ClientId: clientId,
            SourcePid: pid,
            SessionKey: $"{rule.Id}:{folder}",
            StatusDisplayType: statusDisplayType);
    }

    private static DetectedActivity ParseBlender(AppRule rule, int pid, string title, string clientId)
    {
        var hasCustomClientId = !string.IsNullOrWhiteSpace(rule.ClientId);
        var file = string.Empty;

        var bracketMatch = BlenderBracketRegex().Match(title);
        if (bracketMatch.Success)
        {
            file = Path.GetFileName(bracketMatch.Groups[1].Value.Trim());
        }
        else
        {
            var dashMatch = BlenderDashRegex().Match(title);
            if (dashMatch.Success)
            {
                file = Path.GetFileName(dashMatch.Groups[1].Value.Trim());
            }
        }

        var sceneText = !rule.ShowFileName
            ? "Working in Blender"
            : !string.IsNullOrEmpty(file)
                ? $"Working on {file}"
                : "Working on a new scene";

        var details = hasCustomClientId ? sceneText : "Blender";
        var state = hasCustomClientId ? "Blender" : sceneText;

        return new DetectedActivity(
            RuleId: rule.Id,
            AppName: rule.Name,
            Kind: rule.ActivityType,
            Details: details,
            State: state,
            LargeImage: rule.ImageUrl,
            LargeText: rule.Name,
            SmallImage: rule.SmallImageUrl,
            SmallText: string.Empty,
            ClientId: clientId,
            SourcePid: pid,
            SessionKey: rule.ShowFileName ? $"{rule.Id}:{file}" : rule.Id,
            StatusDisplayType: hasCustomClientId ? 0 : 2);
    }

    private static DetectedActivity ParseFigma(AppRule rule, int pid, string title, string clientId)
    {
        var hasCustomClientId = !string.IsNullOrWhiteSpace(rule.ClientId);
        var clean = StripTrailingToken(title, "Figma");
        var isBrowsing = string.IsNullOrWhiteSpace(clean) ||
                         clean.Equals("Figma", StringComparison.OrdinalIgnoreCase) ||
                         clean.Equals("Recents", StringComparison.OrdinalIgnoreCase) ||
                         clean.Equals("Drafts", StringComparison.OrdinalIgnoreCase) ||
                         clean.Equals("Home", StringComparison.OrdinalIgnoreCase);

        var fileText = !rule.ShowFileName
            ? "Designing in Figma"
            : isBrowsing ? "Browsing files" : $"Designing {clean}";
        var details = hasCustomClientId ? fileText : "Figma";
        var state = hasCustomClientId ? "Figma" : fileText;

        return new DetectedActivity(
            RuleId: rule.Id,
            AppName: rule.Name,
            Kind: rule.ActivityType,
            Details: details,
            State: state,
            LargeImage: rule.ImageUrl,
            LargeText: rule.Name,
            SmallImage: rule.SmallImageUrl,
            SmallText: string.Empty,
            ClientId: clientId,
            SourcePid: pid,
            SessionKey: !rule.ShowFileName ? rule.Id : $"{rule.Id}:{(isBrowsing ? "home" : clean)}",
            StatusDisplayType: hasCustomClientId ? 0 : 2);
    }

    private static DetectedActivity ParseClaudeDesktop(AppRule rule, int pid, string title, string clientId)
    {
        var hasCustomClientId = !string.IsNullOrWhiteSpace(rule.ClientId);
        var clean = StripTrailingToken(title, "Claude");
        var isHome = !rule.ShowFileName ||
                     string.IsNullOrWhiteSpace(clean) ||
                     clean.Equals("Claude", StringComparison.OrdinalIgnoreCase) ||
                     clean.Equals("New chat", StringComparison.OrdinalIgnoreCase);

        var details = hasCustomClientId ? (isHome ? "In Claude" : clean) : "Claude";
        var state = hasCustomClientId ? "Claude" : (isHome ? "Active" : clean);

        return new DetectedActivity(
            RuleId: rule.Id,
            AppName: rule.Name,
            Kind: rule.ActivityType,
            Details: details,
            State: state,
            LargeImage: rule.ImageUrl,
            LargeText: rule.Name,
            SmallImage: rule.SmallImageUrl,
            SmallText: string.Empty,
            ClientId: clientId,
            SourcePid: pid,
            SessionKey: $"{rule.Id}:claude",
            StatusDisplayType: hasCustomClientId ? 0 : 2);
    }

    private static DetectedActivity ParseCodexDesktop(AppRule rule, int pid, string title, string clientId)
    {
        var hasCustomClientId = !string.IsNullOrWhiteSpace(rule.ClientId);
        var clean = StripTrailingToken(title, "Codex");
        var isHome = !rule.ShowFileName ||
                     string.IsNullOrWhiteSpace(clean) ||
                     clean.Equals("Codex", StringComparison.OrdinalIgnoreCase);

        var details = hasCustomClientId ? (isHome ? "In Codex" : $"In {clean}") : "Codex";
        var state = hasCustomClientId ? "Codex" : (isHome ? "Active" : $"In {clean}");

        return new DetectedActivity(
            RuleId: rule.Id,
            AppName: rule.Name,
            Kind: rule.ActivityType,
            Details: details,
            State: state,
            LargeImage: rule.ImageUrl,
            LargeText: rule.Name,
            SmallImage: rule.SmallImageUrl,
            SmallText: string.Empty,
            ClientId: clientId,
            SourcePid: pid,
            SessionKey: !rule.ShowFileName ? rule.Id : $"{rule.Id}:{clean}",
            StatusDisplayType: hasCustomClientId ? 0 : 2);
    }

    private static DetectedActivity ParseVisualStudio(AppRule rule, int pid, string title, string clientId)
    {
        var hasCustomClientId = !string.IsNullOrWhiteSpace(rule.ClientId);
        var clean = title;
        foreach (var tag in new[] { " (Administrator)", " (Running)", " (Debugging)" })
        {
            clean = clean.Replace(tag, string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        clean = StripTrailingToken(clean, "Microsoft Visual Studio").Trim();
        var solutionText = !rule.ShowFileName
            ? "Working in Visual Studio"
            : string.IsNullOrWhiteSpace(clean) ? "Idle" : $"In {clean}";
        var details = hasCustomClientId
            ? (!rule.ShowFileName || string.IsNullOrWhiteSpace(clean) ? "In Visual Studio" : $"In {clean}")
            : "Visual Studio";
        var state = hasCustomClientId ? "Visual Studio" : solutionText;

        return new DetectedActivity(
            RuleId: rule.Id,
            AppName: rule.Name,
            Kind: rule.ActivityType,
            Details: details,
            State: state,
            LargeImage: rule.ImageUrl,
            LargeText: rule.Name,
            SmallImage: rule.SmallImageUrl,
            SmallText: string.Empty,
            ClientId: clientId,
            SourcePid: pid,
            SessionKey: !rule.ShowFileName ? rule.Id : $"{rule.Id}:{clean}",
            StatusDisplayType: hasCustomClientId ? 0 : 2);
    }

    private static DetectedActivity ParseJetBrains(AppRule rule, int pid, string title, string clientId)
    {
        var hasCustomClientId = !string.IsNullOrWhiteSpace(rule.ClientId);
        var parts = SeparatorSplitRegex().Split(title)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();

        var project = parts.Count >= 1 ? parts[0] : string.Empty;
        var file = parts.Count >= 2 ? parts[1] : string.Empty;
        if (parts.Count == 1 && LooksLikeFileName(parts[0]))
        {
            file = parts[0];
            project = string.Empty;
        }

        string details;
        string state;
        if (!hasCustomClientId)
        {
            details = rule.Name;
            if (!string.IsNullOrEmpty(project) && rule.ShowFileName && !string.IsNullOrEmpty(file))
            {
                state = $"In {project} - {file}";
            }
            else if (!string.IsNullOrEmpty(project))
            {
                state = $"In {project}";
            }
            else if (rule.ShowFileName && !string.IsNullOrEmpty(file))
            {
                state = $"Editing {file}";
            }
            else
            {
                state = "Idle";
            }
        }
        else
        {
            details = !string.IsNullOrEmpty(project) ? $"In {project}" : $"In {rule.Name}";
            state = rule.ShowFileName && !string.IsNullOrEmpty(file) ? $"Editing {file}" : rule.Name;
        }

        return new DetectedActivity(
            RuleId: rule.Id,
            AppName: rule.Name,
            Kind: rule.ActivityType,
            Details: details,
            State: state,
            LargeImage: rule.ImageUrl,
            LargeText: rule.Name,
            SmallImage: rule.SmallImageUrl,
            SmallText: string.Empty,
            ClientId: clientId,
            SourcePid: pid,
            SessionKey: $"{rule.Id}:{project}",
            StatusDisplayType: hasCustomClientId ? 0 : 2);
    }

    private static DetectedActivity ParseGenericOrTemplate(AppRule rule, int pid, string title, string clientId)
    {
        var hasCustomClientId = !string.IsNullOrWhiteSpace(rule.ClientId);
        var effectiveTitle = rule.ShowFileName ? title : string.Empty;
        string details;
        string state;

        if (!string.IsNullOrWhiteSpace(rule.DetailsTemplate))
        {
            details = ApplyTemplate(rule.DetailsTemplate, rule.Name, string.Empty, string.Empty, effectiveTitle);
            if (string.IsNullOrWhiteSpace(details))
            {
                details = hasCustomClientId ? $"Using {rule.Name}" : rule.Name;
            }

            state = !string.IsNullOrWhiteSpace(rule.StateTemplate)
                ? ApplyTemplate(rule.StateTemplate, rule.Name, string.Empty, string.Empty, effectiveTitle)
                : rule.Name;

            if (!hasCustomClientId && string.Equals(details, state, StringComparison.OrdinalIgnoreCase))
            {
                state = "Active";
            }
        }
        else if (!hasCustomClientId)
        {
            details = rule.Name;
            state = !string.IsNullOrWhiteSpace(rule.StateTemplate)
                ? ApplyTemplate(rule.StateTemplate, rule.Name, string.Empty, string.Empty, effectiveTitle)
                : string.IsNullOrWhiteSpace(effectiveTitle) ? "Active" : effectiveTitle;
        }
        else
        {
            details = string.IsNullOrWhiteSpace(effectiveTitle) ? $"Using {rule.Name}" : effectiveTitle;
            state = !string.IsNullOrWhiteSpace(rule.StateTemplate)
                ? ApplyTemplate(rule.StateTemplate, rule.Name, string.Empty, string.Empty, effectiveTitle)
                : rule.Name;
        }

        return new DetectedActivity(
            RuleId: rule.Id,
            AppName: rule.Name,
            Kind: rule.ActivityType,
            Details: details,
            State: state,
            LargeImage: rule.ImageUrl,
            LargeText: rule.Name,
            SmallImage: rule.SmallImageUrl,
            SmallText: string.Empty,
            ClientId: clientId,
            SourcePid: pid,
            SessionKey: rule.Id,
            StatusDisplayType: hasCustomClientId ? 0 : 2);
    }

    private static DetectedActivity BrowserActivity(
        int pid,
        string appName,
        ActivityKind kind,
        string details,
        string state,
        string iconUrl,
        string clientId,
        string sessionKey,
        long? startUnixOverride = null,
        long? endUnixSeconds = null) =>
        new(
            RuleId: "browser",
            AppName: appName,
            Kind: kind,
            Details: details,
            State: state,
            LargeImage: iconUrl,
            LargeText: appName,
            SmallImage: string.Empty,
            SmallText: string.Empty,
            ClientId: clientId,
            SourcePid: pid,
            SessionKey: sessionKey,
            StatusDisplayType: 1,
            StartUnixOverride: startUnixOverride,
            EndUnixSeconds: endUnixSeconds);

    private static (long? StartUnix, long? EndUnix) ComputeMediaTimestamps(BrowserMediaInfo? media)
    {
        if (media is null ||
            !media.IsPlaying ||
            media.Duration <= TimeSpan.FromSeconds(5) ||
            media.Position < TimeSpan.Zero ||
            media.Position >= media.Duration)
        {
            return (null, null);
        }

        var now = DateTimeOffset.UtcNow;
        var start = (now - media.Position).ToUnixTimeSeconds();
        var end = (now + (media.Duration - media.Position)).ToUnixTimeSeconds();
        return end > start ? (start, end) : (null, null);
    }

    private static (string CleanTitle, string BrowserName, string IconUrl) StripBrowserChrome(string processName, string rawTitle)
    {
        var title = rawTitle?.Trim() ?? string.Empty;
        var browserName = GetBrowserDisplayName(processName);
        var browserIcon = GetBrowserIconUrl(processName);

        foreach (var (suffix, display) in BrowserSuffixes)
        {
            if (title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                title = title[..^suffix.Length].Trim();
                browserName = display;
                break;
            }
        }

        // Edge appends "and N more pages - Profile 1" before "- Microsoft Edge".
        title = EdgeExtraPagesRegex().Replace(title, string.Empty).Trim();

        return (title, browserName, browserIcon);
    }

    private static string GetBrowserDisplayName(string processName) => processName.ToLowerInvariant() switch
    {
        "chrome" => "Google Chrome",
        "msedge" => "Microsoft Edge",
        "firefox" => "Mozilla Firefox",
        "brave" => "Brave",
        "opera" => "Opera",
        "vivaldi" => "Vivaldi",
        "zen" => "Zen Browser",
        "arc" => "Arc",
        "waterfox" => "Waterfox",
        "floorp" => "Floorp",
        _ => "Browser"
    };

    private static string GetBrowserIconUrl(string processName) => processName.ToLowerInvariant() switch
    {
        "chrome" => ConfigStore.Icon("google-chrome.png"),
        "msedge" => ConfigStore.Icon("microsoft-edge.png"),
        "firefox" or "waterfox" or "floorp" => ConfigStore.Icon("firefox.png"),
        "brave" => ConfigStore.Icon("brave.png"),
        "opera" => ConfigStore.Icon("opera.png"),
        "vivaldi" => ConfigStore.Icon("vivaldi.png"),
        "zen" => ConfigStore.Icon("zen-browser.png"),
        _ => ConfigStore.Icon("google-chrome.png")
    };

    private static bool TryExtractSiteTitle(string title, string siteName, out string content)
    {
        content = string.Empty;
        if (string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        if (title.Equals(siteName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var sep in new[] { " - ", " — ", " – ", " | ", " · " })
        {
            var suffix = sep + siteName;
            if (title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                content = title[..^suffix.Length].Trim();
                return true;
            }

            var prefix = siteName + sep;
            if (title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                content = title[prefix.Length..].Trim();
                return true;
            }
        }

        return false;
    }

    private static bool TryStripSiteSuffix(string title, string siteName, out string content)
    {
        content = string.Empty;
        if (string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        if (title.Equals(siteName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var sep in new[] { " - ", " — ", " – ", " | ", " · " })
        {
            var suffix = sep + siteName;
            if (title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                content = title[..^suffix.Length].Trim();
                return true;
            }
        }

        return false;
    }

    private static string StripTrailingToken(string title, string token)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var trimmed = title.Trim();
        if (trimmed.Equals(token, StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        foreach (var sep in new[] { " - ", " — ", " – " })
        {
            var suffix = sep + token;
            if (trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return trimmed[..^suffix.Length].Trim();
            }
        }

        return trimmed;
    }

    private static bool LooksLikeFileName(string? segment)
    {
        if (string.IsNullOrWhiteSpace(segment))
        {
            return false;
        }

        var cleaned = FileStatusSuffixRegex().Replace(segment.Trim(), string.Empty).Trim();
        if (string.IsNullOrEmpty(cleaned))
        {
            return false;
        }

        var ext = Path.GetExtension(cleaned).TrimStart('.');
        if (string.IsNullOrEmpty(ext))
        {
            return false;
        }

        var baseName = cleaned[..^(ext.Length + 1)].Trim();
        return !string.IsNullOrEmpty(baseName) && KnownFileExtensions.Contains(ext);
    }

    private static string StripWorkspaceQualifier(string segment) =>
        WorkspaceQualifierRegex().Replace(segment, string.Empty).Trim();

    private static string ApplyTemplate(string template, string app, string folder, string file, string title) =>
        template
            .Replace("{app}", app ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{folder}", folder ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{file}", file ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{title}", title ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Trim();

    private static string ResolveClientId(string specificClientId, string defaultClientId) =>
        !string.IsNullOrWhiteSpace(specificClientId) ? specificClientId.Trim() : (defaultClientId?.Trim() ?? string.Empty);

    [GeneratedRegex(@"^[●•*]\s+")]
    private static partial Regex DirtyIndicatorRegex();

    [GeneratedRegex(@"\s+[-—–•·|]\s+")]
    private static partial Regex SeparatorSplitRegex();

    [GeneratedRegex(@"\s*[\(\[](?:Administrator|Admin|Elevated)[\)\]]\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex AdminTagRegex();

    [GeneratedRegex(@"\s*\([^)]*\)\s*$")]
    private static partial Regex FileStatusSuffixRegex();

    [GeneratedRegex(@"\s*\[(?:SSH|WSL|Dev Container|Codespaces|Tunnel)[^\]]*\]\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex WorkspaceQualifierRegex();

    [GeneratedRegex(@"\[([^\[\]]+\.blend\d*)\]", RegexOptions.IgnoreCase)]
    private static partial Regex BlenderBracketRegex();

    [GeneratedRegex(@"^(.+?\.blend\d*)\s*[-–—]\s*Blender", RegexOptions.IgnoreCase)]
    private static partial Regex BlenderDashRegex();

    [GeneratedRegex(@"^\(\d+\)\s+")]
    private static partial Regex UnreadPrefixRegex();

    [GeneratedRegex(@"\s+and\s+\d+\s+more\s+pages?(?:\s*-\s*.*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex EdgeExtraPagesRegex();
}
