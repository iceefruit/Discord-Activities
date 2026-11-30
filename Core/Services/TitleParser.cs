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

    private static readonly string[] SiteSeparators = [" - ", " — ", " – ", " | ", " · "];
    private static readonly string[] DashSeparators = [" - ", " — ", " – "];
    private static readonly string[] VisualStudioTags = [" (Administrator)", " (Running)", " (Debugging)"];

    private sealed record MediaSite(
        string Name,
        string IdleDetails,
        string HiddenDetails,
        ActivityKind Kind,
        string IconUrl,
        string SessionPrefix);

    private static readonly MediaSite[] MediaSites =
    [
        new("YouTube Music", "Browsing YouTube Music", "Listening to music", ActivityKind.Listening, ConfigStore.Icon("youtube-music.png"), "ytmusic"),
        new("YouTube", "Browsing YouTube", "Watching a video", ActivityKind.Watching, ConfigStore.YouTubeSquareIconUrl, "youtube"),
        new("Twitch", "Browsing Twitch", "Watching a stream", ActivityKind.Watching, ConfigStore.Icon("twitch.png"), "twitch"),
        new("Netflix", "Browsing Netflix", "Watching Netflix", ActivityKind.Watching, ConfigStore.Icon("netflix.png"), "netflix"),
        new("Prime Video", "Browsing Prime Video", "Watching Prime Video", ActivityKind.Watching, ConfigStore.Icon("prime-video.png"), "prime"),
        new("Disney+", "Browsing Disney+", "Watching Disney+", ActivityKind.Watching, ConfigStore.Icon("disney-plus.png"), "disney"),
        new("Crunchyroll", "Browsing Crunchyroll", "Watching anime", ActivityKind.Watching, ConfigStore.Icon("crunchyroll.png"), "crunchyroll"),
        new("SoundCloud", "Browsing SoundCloud", "Listening on SoundCloud", ActivityKind.Listening, ConfigStore.Icon("soundcloud.png"), "soundcloud")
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
            ParserMode.Spotify => ParseSpotify(rule, win.Pid, title, clientId),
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

        return CreateRuleActivity(rule, pid, details, state, clientId, $"{rule.Id}:{folderName}", statusDisplayType);
    }

    public static DetectedActivity BuildSteamGameActivity(
        SteamGameEntry game,
        SteamSettings settings,
        int libraryTotalCount,
        string defaultClientId,
        int sourcePid)
    {
        var clientId = ResolveClientId(settings.ClientId, defaultClientId);
        var hasCustomClientId = !string.IsNullOrWhiteSpace(settings.ClientId);

        var largeImage = settings.ShowGameArtwork && !string.IsNullOrWhiteSpace(game.HeaderImageUrl)
            ? game.HeaderImageUrl
            : ConfigStore.SteamIconUrl;
        var smallImage = settings.ShowGameArtwork ? ConfigStore.SteamIconUrl : string.Empty;
        var smallText = settings.ShowGameArtwork ? "Steam" : string.Empty;

        var details = hasCustomClientId ? $"Playing {game.Name}" : game.Name;
        var state = settings.ShowLibraryCount && libraryTotalCount > 0
            ? $"On Steam · {libraryTotalCount:N0} games"
            : "Playing on Steam";

        return new DetectedActivity(
            RuleId: $"steam:{game.AppId}",
            AppName: game.Name,
            Kind: ActivityKind.Playing,
            Details: details,
            State: state,
            LargeImage: largeImage,
            LargeText: game.Name,
            SmallImage: smallImage,
            SmallText: smallText,
            ClientId: clientId,
            SourcePid: sourcePid,
            SessionKey: $"steam:game:{game.AppId}",
            StatusDisplayType: hasCustomClientId ? 0 : 2);
    }

    public static DetectedActivity BuildSteamBrowsingActivity(
        ForegroundWindowInfo win,
        SteamSettings settings,
        int libraryTotalCount,
        string defaultClientId)
    {
        var clientId = ResolveClientId(settings.ClientId, defaultClientId);
        var hasCustomClientId = !string.IsNullOrWhiteSpace(settings.ClientId);

        var details = hasCustomClientId ? "Browsing Steam" : "Steam";
        var state = settings.ShowLibraryCount && libraryTotalCount > 0
            ? $"{libraryTotalCount:N0} games in library"
            : "Browsing Steam";

        return new DetectedActivity(
            RuleId: "steam:client",
            AppName: "Steam",
            Kind: ActivityKind.Watching,
            Details: details,
            State: state,
            LargeImage: ConfigStore.SteamIconUrl,
            LargeText: "Steam",
            SmallImage: string.Empty,
            SmallText: string.Empty,
            ClientId: clientId,
            SourcePid: win.Pid,
            SessionKey: "steam:client",
            StatusDisplayType: hasCustomClientId ? 0 : 2);
    }

    public static DetectedActivity ParseBrowserActivity(
        ForegroundWindowInfo win,
        BrowserSettings settings,
        string defaultClientId,
        BrowserMediaInfo? media = null,
        BrowserTabContext? tabContext = null)
    {
        var clientId = ResolveClientId(settings.ClientId, defaultClientId);
        var (cleanTitle, browserName, browserIcon) = StripBrowserChrome(win.ProcessName, win.Title);
        cleanTitle = UnreadPrefixRegex().Replace(cleanTitle, string.Empty).Trim();

        var url = tabContext?.Url;
        if (string.IsNullOrWhiteSpace(cleanTitle) && !string.IsNullOrWhiteSpace(tabContext?.Title))
        {
            cleanTitle = UnreadPrefixRegex().Replace(tabContext.Title.Trim(), string.Empty).Trim();
        }

        var effectiveMedia = AdjustExtensionPlaybackPosition(media, tabContext);

        if (WebsiteCatalog.IsInternalBrowserPage(url, cleanTitle))
        {
            return BrowserActivity(win.Pid, browserName, ActivityKind.Watching, "Browsing", browserName,
                browserIcon, clientId, $"browser:{browserName}");
        }

        // 1. Search engines (Google Search, Bing, DuckDuckGo, Brave, Yahoo, Ecosia, YouTube Search)
        var search = WebsiteCatalog.TryParseSearchQuery(url, cleanTitle);
        if (search is not null)
        {
            var searchDetails = settings.ShowSearchQueries && !string.IsNullOrWhiteSpace(search.Query)
                ? $"Searching: {search.Query}"
                : "Searching the web";
            var searchSession = settings.ShowSearchQueries && !string.IsNullOrWhiteSpace(search.Query)
                ? $"browser:{search.SessionPrefix}:{search.Query}"
                : $"browser:{search.SessionPrefix}";

            return BrowserActivity(
                win.Pid,
                search.EngineName,
                ActivityKind.Watching,
                searchDetails,
                search.EngineName,
                search.IconUrl,
                clientId,
                searchSession);
        }

        // 2. Netflix (with show, episode label/name, description, and accurate pause/seek timer)
        if (IsNetflixContext(url, cleanTitle))
        {
            return BuildNetflixActivity(win.Pid, settings, clientId, cleanTitle, url, effectiveMedia);
        }

        // 3. Media sites (YouTube, YouTube Music, Twitch, Prime Video, Disney+, Crunchyroll, SoundCloud)
        var resolvedSite = WebsiteCatalog.ResolveWebsite(url, cleanTitle, tabContext?.FavIconUrl);
        foreach (var site in MediaSites)
        {
            var matchesByTitle = TryExtractSiteTitle(cleanTitle, site.Name, out var extracted);
            var matchesBySite = resolvedSite is not null &&
                                string.Equals(resolvedSite.Name, site.Name, StringComparison.OrdinalIgnoreCase);

            if (!matchesByTitle && !matchesBySite)
            {
                continue;
            }

            return BuildMediaSiteActivity(
                win.Pid,
                settings,
                clientId,
                site,
                cleanTitle,
                extracted,
                url,
                effectiveMedia);
        }

        // 4. Spotify Web Player
        if (TryExtractSiteTitle(cleanTitle, "Spotify", out var spotifyTitle) ||
            cleanTitle.Contains("Spotify – Web Player", StringComparison.OrdinalIgnoreCase) ||
            (resolvedSite is not null && resolvedSite.Name.Equals("Spotify", StringComparison.OrdinalIgnoreCase)))
        {
            var spotifySite = new MediaSite(
                "Spotify",
                "Listening on Spotify",
                "Listening on Spotify",
                ActivityKind.Listening,
                ConfigStore.Icon("spotify.png"),
                "spotify");
            var titlePart = !string.IsNullOrEmpty(spotifyTitle) &&
                            !cleanTitle.StartsWith("Spotify – Web Player", StringComparison.OrdinalIgnoreCase)
                ? spotifyTitle
                : string.Empty;

            return BuildMediaSiteActivity(
                win.Pid,
                settings,
                clientId,
                spotifySite,
                cleanTitle,
                titlePart,
                url,
                effectiveMedia);
        }

        // 5. Any known or arbitrary website (Canva, ChatGPT, GitHub, Figma, Monkeytype, etc.)
        if (resolvedSite is not null)
        {
            var pageTitle = WebsiteCatalog.StripSiteNameFromTitle(cleanTitle, resolvedSite.Name);
            var details = settings.ShowPageTitles &&
                          !string.IsNullOrWhiteSpace(pageTitle) &&
                          !pageTitle.Equals(resolvedSite.Name, StringComparison.OrdinalIgnoreCase)
                ? pageTitle
                : $"Browsing {resolvedSite.Name}";

            return BrowserActivity(
                win.Pid,
                resolvedSite.Name,
                resolvedSite.Kind,
                details,
                resolvedSite.Name,
                resolvedSite.IconUrl,
                clientId,
                $"browser:site:{resolvedSite.HostKey}");
        }

        var genericDetails = settings.ShowPageTitles && !string.IsNullOrWhiteSpace(cleanTitle)
            ? cleanTitle
            : "Browsing the web";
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
                    file = parts[0];
                    folder = StripWorkspaceQualifier(afterApp);
                }
                else if (appIdx >= 2 && LooksLikeFileName(parts[0]) && !LooksLikeFileName(afterApp))
                {
                    file = parts[0];
                    folder = StripWorkspaceQualifier(parts[appIdx - 1]);
                }
                else
                {
                    folder = StripWorkspaceQualifier(parts[appIdx - 1]);
                    file = afterApp;
                }
            }
            else if (appIdx == 0)
            {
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

        return CreateRuleActivity(rule, pid, details, state, clientId, $"{rule.Id}:{folder}", statusDisplayType);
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

        return CreateRuleActivity(rule, pid, details, state, clientId,
            rule.ShowFileName ? $"{rule.Id}:{file}" : rule.Id,
            hasCustomClientId ? 0 : 2);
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

        return CreateRuleActivity(rule, pid, details, state, clientId,
            !rule.ShowFileName ? rule.Id : $"{rule.Id}:{(isBrowsing ? "home" : clean)}",
            hasCustomClientId ? 0 : 2);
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

        return CreateRuleActivity(rule, pid, details, state, clientId, $"{rule.Id}:claude", hasCustomClientId ? 0 : 2);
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

        return CreateRuleActivity(rule, pid, details, state, clientId,
            !rule.ShowFileName ? rule.Id : $"{rule.Id}:{clean}",
            hasCustomClientId ? 0 : 2);
    }

    private static DetectedActivity ParseVisualStudio(AppRule rule, int pid, string title, string clientId)
    {
        var hasCustomClientId = !string.IsNullOrWhiteSpace(rule.ClientId);
        var clean = title;
        foreach (var tag in VisualStudioTags)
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

        return CreateRuleActivity(rule, pid, details, state, clientId,
            !rule.ShowFileName ? rule.Id : $"{rule.Id}:{clean}",
            hasCustomClientId ? 0 : 2);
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

        return CreateRuleActivity(rule, pid, details, state, clientId, $"{rule.Id}:{project}", hasCustomClientId ? 0 : 2);
    }

    private static DetectedActivity ParseSpotify(AppRule rule, int pid, string title, string clientId)
    {
        var hasCustomClientId = !string.IsNullOrWhiteSpace(rule.ClientId);
        var clean = title.Trim();
        var isIdle = string.IsNullOrWhiteSpace(clean) ||
                     clean.Equals("Spotify", StringComparison.OrdinalIgnoreCase) ||
                     clean.Equals("Spotify Free", StringComparison.OrdinalIgnoreCase) ||
                     clean.Equals("Spotify Premium", StringComparison.OrdinalIgnoreCase);

        if (!rule.ShowFileName || isIdle)
        {
            var idleDetails = hasCustomClientId ? "Listening on Spotify" : rule.Name;
            var idleState = hasCustomClientId ? rule.Name : "Listening on Spotify";
            return CreateRuleActivity(rule, pid, idleDetails, idleState, clientId, rule.Id, hasCustomClientId ? 0 : 2);
        }

        string track = clean;
        string artist = string.Empty;
        foreach (var sep in DashSeparators)
        {
            var idx = clean.IndexOf(sep, StringComparison.Ordinal);
            if (idx > 0 && idx + sep.Length < clean.Length)
            {
                artist = clean[..idx].Trim();
                track = clean[(idx + sep.Length)..].Trim();
                break;
            }
        }

        var details = track;
        var state = !string.IsNullOrWhiteSpace(artist) ? $"by {artist}" : "Spotify";
        var statusDisplayType = hasCustomClientId ? 0 : 2;
        return CreateRuleActivity(rule, pid, details, state, clientId, $"{rule.Id}:{clean}", statusDisplayType);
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

        return CreateRuleActivity(rule, pid, details, state, clientId, rule.Id, hasCustomClientId ? 0 : 2);
    }

    private static DetectedActivity CreateRuleActivity(
        AppRule rule,
        int pid,
        string details,
        string state,
        string clientId,
        string sessionKey,
        int statusDisplayType) =>
        new(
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
            SessionKey: sessionKey,
            StatusDisplayType: statusDisplayType);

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
        long? endUnixSeconds = null,
        int statusDisplayType = 1,
        string largeText = "",
        string smallImage = "",
        string smallText = "",
        bool suppressTimestamps = false,
        bool isMediaPaused = false,
        TimeSpan? mediaPosition = null,
        TimeSpan? mediaDuration = null) =>
        new(
            RuleId: "browser",
            AppName: appName,
            Kind: kind,
            Details: details,
            State: state,
            LargeImage: iconUrl,
            LargeText: string.IsNullOrWhiteSpace(largeText) ? appName : largeText,
            SmallImage: smallImage,
            SmallText: smallText,
            ClientId: clientId,
            SourcePid: pid,
            SessionKey: sessionKey,
            StatusDisplayType: statusDisplayType,
            StartUnixOverride: startUnixOverride,
            EndUnixSeconds: endUnixSeconds,
            SuppressTimestamps: suppressTimestamps,
            IsMediaPaused: isMediaPaused,
            MediaPosition: mediaPosition,
            MediaDuration: mediaDuration);

    private static bool IsNetflixContext(string? url, string cleanTitle)
    {
        if (WebsiteCatalog.TryCreateHttpUri(url, out var uri))
        {
            var host = uri.Host.ToLowerInvariant();
            if (host == "netflix.com" || host.EndsWith(".netflix.com", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return TryExtractSiteTitle(cleanTitle, "Netflix", out _);
    }

    private static DetectedActivity BuildNetflixActivity(
        int pid,
        BrowserSettings settings,
        string clientId,
        string cleanTitle,
        string? url,
        BrowserMediaInfo? media)
    {
        var netflixIcon = ConfigStore.Icon("netflix.png");
        var isWatchPage = !string.IsNullOrWhiteSpace(url) &&
                          url.Contains("/watch/", StringComparison.OrdinalIgnoreCase);

        TryExtractSiteTitle(cleanTitle, "Netflix", out var titleContent);
        var hasTitleContent = !string.IsNullOrWhiteSpace(titleContent) &&
                              !titleContent.Equals("Netflix", StringComparison.OrdinalIgnoreCase) &&
                              !titleContent.Equals("Home", StringComparison.OrdinalIgnoreCase);
        var hasWatchMedia = media is not null &&
                            (!string.IsNullOrWhiteSpace(media.ShowTitle) ||
                             (!string.IsNullOrWhiteSpace(media.Title) &&
                              !media.Title.Equals("Netflix", StringComparison.OrdinalIgnoreCase) &&
                              media.Duration > TimeSpan.FromSeconds(5)));

        if (!isWatchPage && !hasTitleContent && !hasWatchMedia)
        {
            return BrowserActivity(pid, "Netflix", ActivityKind.Watching, "Browsing Netflix", "Netflix",
                netflixIcon, clientId, "browser:netflix:browse");
        }

        if (!settings.ShowVideoTitles)
        {
            return BrowserActivity(pid, "Netflix", ActivityKind.Watching, "Watching Netflix", "Netflix",
                netflixIcon, clientId, "browser:netflix:watching");
        }

        var showTitle = media?.ShowTitle?.Trim() ?? string.Empty;
        var epLabel = media?.EpisodeLabel?.Trim() ?? string.Empty;
        var epTitle = media?.Title?.Trim() ?? string.Empty;
        var description = NormalizeInlineText(media?.Description);

        if (string.IsNullOrEmpty(showTitle) && hasTitleContent)
        {
            showTitle = titleContent;
        }

        if (string.IsNullOrEmpty(epTitle) && hasTitleContent && !string.Equals(titleContent, showTitle, StringComparison.OrdinalIgnoreCase))
        {
            epTitle = titleContent;
        }

        if (string.IsNullOrEmpty(showTitle) && !string.IsNullOrEmpty(media?.Artist))
        {
            showTitle = media.Artist.Trim();
        }

        var episodeSegment = string.IsNullOrEmpty(epLabel)
            ? epTitle
            : string.IsNullOrEmpty(epTitle) || epTitle.Equals(showTitle, StringComparison.OrdinalIgnoreCase)
                ? epLabel
                : $"{epLabel} {epTitle}";

        string headerLine;
        if (!string.IsNullOrEmpty(showTitle) &&
            !string.IsNullOrEmpty(episodeSegment) &&
            !episodeSegment.Equals(showTitle, StringComparison.OrdinalIgnoreCase))
        {
            headerLine = $"{showTitle} — {episodeSegment}";
        }
        else if (!string.IsNullOrEmpty(showTitle))
        {
            headerLine = showTitle;
        }
        else if (!string.IsNullOrEmpty(episodeSegment))
        {
            headerLine = episodeSegment;
        }
        else
        {
            headerLine = "Watching Netflix";
        }

        if (media is not null && !media.IsPlaying)
        {
            var progress = FormatProgress(media.Position, media.Duration);
            var pausedLabel = string.IsNullOrEmpty(progress) ? "Paused" : $"Paused ({progress})";
            var state = !string.IsNullOrEmpty(description)
                ? $"{pausedLabel} · {description}"
                : $"Netflix · {pausedLabel}";
            var largeText = !string.IsNullOrEmpty(description) ? description : "Netflix";

            return BrowserActivity(
                pid,
                "Netflix",
                ActivityKind.Watching,
                headerLine,
                state,
                netflixIcon,
                clientId,
                $"browser:netflix:{headerLine}",
                statusDisplayType: 2,
                largeText: largeText,
                smallImage: ConfigStore.PauseBadgeIconUrl,
                smallText: string.IsNullOrEmpty(progress) ? "Paused" : $"Paused at {progress}",
                suppressTimestamps: true,
                isMediaPaused: true,
                mediaPosition: media.Position,
                mediaDuration: media.Duration);
        }

        var (startUnix, endUnix) = ComputeMediaTimestamps(media);
        var playingState = !string.IsNullOrEmpty(description) ? description : "Netflix";

        return BrowserActivity(
            pid,
            "Netflix",
            ActivityKind.Watching,
            headerLine,
            playingState,
            netflixIcon,
            clientId,
            $"browser:netflix:{headerLine}",
            startUnixOverride: startUnix,
            endUnixSeconds: endUnix,
            statusDisplayType: 2,
            largeText: "Netflix",
            smallImage: media is not null ? ConfigStore.PlayBadgeIconUrl : string.Empty,
            smallText: media is not null ? "Playing on Netflix" : string.Empty);
    }

    private static DetectedActivity BuildMediaSiteActivity(
        int pid,
        BrowserSettings settings,
        string clientId,
        MediaSite site,
        string cleanTitle,
        string extractedTitle,
        string? url,
        BrowserMediaInfo? media)
    {
        var isBrowsePage = IsKnownMediaBrowsePage(site.Name, url, cleanTitle, extractedTitle);
        if (isBrowsePage)
        {
            return BrowserActivity(
                pid,
                site.Name,
                site.Kind,
                site.IdleDetails,
                site.Name,
                site.IconUrl,
                clientId,
                $"browser:{site.SessionPrefix}:idle");
        }

        var mediaTitle = settings.ShowVideoTitles && media is not null && !string.IsNullOrWhiteSpace(media.Title)
            ? media.Title.Trim()
            : string.Empty;

        var resolved = !string.IsNullOrEmpty(extractedTitle) ? extractedTitle : mediaTitle;
        if (string.IsNullOrEmpty(resolved))
        {
            return BrowserActivity(
                pid,
                site.Name,
                site.Kind,
                site.IdleDetails,
                site.Name,
                site.IconUrl,
                clientId,
                $"browser:{site.SessionPrefix}:idle");
        }

        var details = settings.ShowVideoTitles ? resolved : site.HiddenDetails;
        var largeText = media is not null && !string.IsNullOrWhiteSpace(media.Artist)
            ? media.Artist.Trim()
            : site.Name;

        if (media is not null && !media.IsPlaying)
        {
            var progress = media.IsLive ? "Live" : FormatProgress(media.Position, media.Duration);
            var pausedState = string.IsNullOrEmpty(progress)
                ? $"{site.Name} · Paused"
                : $"{site.Name} · Paused ({progress})";

            return BrowserActivity(
                pid,
                site.Name,
                site.Kind,
                details,
                pausedState,
                site.IconUrl,
                clientId,
                $"browser:{site.SessionPrefix}:{details}",
                largeText: largeText,
                smallImage: ConfigStore.PauseBadgeIconUrl,
                smallText: string.IsNullOrEmpty(progress) ? "Paused" : $"Paused at {progress}",
                suppressTimestamps: true,
                isMediaPaused: true,
                mediaPosition: media.Position,
                mediaDuration: media.Duration);
        }

        var (mediaStart, mediaEnd) = media is { IsLive: true }
            ? (null, null)
            : ComputeMediaTimestamps(media);

        return BrowserActivity(
            pid,
            site.Name,
            site.Kind,
            details,
            site.Name,
            site.IconUrl,
            clientId,
            $"browser:{site.SessionPrefix}:{details}",
            startUnixOverride: mediaStart,
            endUnixSeconds: mediaEnd,
            largeText: largeText,
            smallImage: media is not null ? ConfigStore.PlayBadgeIconUrl : string.Empty,
            smallText: media is not null ? (media.IsLive ? "Live" : "Playing") : string.Empty);
    }

    private static bool IsKnownMediaBrowsePage(string siteName, string? url, string cleanTitle, string extractedTitle)
    {
        if (WebsiteCatalog.TryCreateHttpUri(url, out var uri))
        {
            var path = uri.AbsolutePath.TrimEnd('/');
            if (siteName.Equals("YouTube", StringComparison.OrdinalIgnoreCase))
            {
                return !path.StartsWith("/watch", StringComparison.OrdinalIgnoreCase) &&
                       !path.StartsWith("/shorts", StringComparison.OrdinalIgnoreCase) &&
                       !path.StartsWith("/live", StringComparison.OrdinalIgnoreCase);
            }

            if (siteName.Equals("YouTube Music", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrEmpty(path))
            {
                return string.IsNullOrEmpty(extractedTitle);
            }
        }

        return string.IsNullOrEmpty(extractedTitle) &&
               cleanTitle.Equals(siteName, StringComparison.OrdinalIgnoreCase);
    }

    private static BrowserMediaInfo? AdjustExtensionPlaybackPosition(BrowserMediaInfo? media, BrowserTabContext? tabContext)
    {
        if (media is null ||
            tabContext is null ||
            !media.IsPlaying ||
            !string.Equals(media.Source, "extension", StringComparison.OrdinalIgnoreCase))
        {
            return media;
        }

        var elapsed = DateTimeOffset.UtcNow - tabContext.UpdatedUtc;
        if (elapsed <= TimeSpan.Zero || elapsed >= TimeSpan.FromHours(12))
        {
            return media;
        }

        var rate = media.PlaybackRate > 0 ? media.PlaybackRate : 1.0;
        var adjusted = media.Position + TimeSpan.FromSeconds(elapsed.TotalSeconds * rate);
        if (media.Duration > TimeSpan.Zero && adjusted > media.Duration)
        {
            adjusted = media.Duration;
        }

        return media with { Position = adjusted };
    }

    public static string FormatTime(TimeSpan t)
    {
        if (t < TimeSpan.Zero)
        {
            t = TimeSpan.Zero;
        }

        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:D2}:{t.Seconds:D2}"
            : $"{t.Minutes:D2}:{t.Seconds:D2}";
    }

    public static string FormatProgress(TimeSpan pos, TimeSpan dur)
    {
        if (pos <= TimeSpan.Zero && dur <= TimeSpan.FromSeconds(5))
        {
            return string.Empty;
        }

        return dur > TimeSpan.FromSeconds(5)
            ? $"{FormatTime(pos)} / {FormatTime(dur)}"
            : FormatTime(pos);
    }

    private static string NormalizeInlineText(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : MultiSpaceRegex().Replace(value.Trim(), " ");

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

    private static bool TryExtractSiteTitle(string title, string siteName, out string content, bool matchPrefix = true)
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

        foreach (var sep in SiteSeparators)
        {
            var suffix = sep + siteName;
            if (title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                content = title[..^suffix.Length].Trim();
                return true;
            }

            if (matchPrefix)
            {
                var prefix = siteName + sep;
                if (title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    content = title[prefix.Length..].Trim();
                    return true;
                }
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

        foreach (var sep in DashSeparators)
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

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();
}
