using Presence.Core;
using Xunit;

namespace Presence.Tests;

public class TitleParserTests
{
    private static ForegroundWindowInfo MakeWin(string proc, string title, int pid = 100) =>
        new(0, pid, proc, string.Empty, title);

    [Fact]
    public void VsCode_DefaultSingleId_ShowsAppInDetailsAndFolderFileInState()
    {
        var rule = ConfigStore.CreateDefaultRules().First(r => r.Id == "vscode");
        var act = TitleParser.ParseRuleActivity(
            rule,
            MakeWin("Code", "● MainWindow.xaml.cs - Discord RDP - Visual Studio Code"),
            "1576874609507049613");

        Assert.Equal(2, act.StatusDisplayType);
        Assert.Equal("Visual Studio Code", act.Details);
        Assert.Equal("In Discord RDP - MainWindow.xaml.cs", act.State);
        Assert.Equal("vscode:Discord RDP", act.SessionKey);
    }

    [Fact]
    public void VsCode_PerAppClientId_UsesStatusDisplayTypeZero()
    {
        var rule = ConfigStore.CreateDefaultRules().First(r => r.Id == "vscode");
        rule.ClientId = "999999999999999999";
        var act = TitleParser.ParseRuleActivity(
            rule,
            MakeWin("Code", "MainWindow.xaml.cs - Discord RDP - Visual Studio Code"),
            "1576874609507049613");

        Assert.Equal(0, act.StatusDisplayType);
        Assert.Equal("In Discord RDP", act.Details);
        Assert.Equal("Editing MainWindow.xaml.cs", act.State);
    }

    [Fact]
    public void VsCode_FolderOnlyAndHideFilename_AndSshQualifier()
    {
        var rule = ConfigStore.CreateDefaultRules().First(r => r.Id == "vscode");
        rule.ShowFileName = false;

        var act = TitleParser.ParseRuleActivity(
            rule,
            MakeWin("Code", "server.ts - api-service [SSH: dev] - Visual Studio Code"),
            "1576874609507049613");

        Assert.Equal("Visual Studio Code", act.Details);
        Assert.Equal("In api-service", act.State);

        var folderOnly = TitleParser.ParseRuleActivity(
            rule,
            MakeWin("Code", "my-repo - Visual Studio Code"),
            "1576874609507049613");
        Assert.Equal("Visual Studio Code", folderOnly.Details);
        Assert.Equal("In my-repo", folderOnly.State);
    }

    [Fact]
    public void Antigravity_ExtractsFolderAndFile()
    {
        var rule = ConfigStore.CreateDefaultRules().First(r => r.Id == "antigravity");

        var withFile = TitleParser.ParseRuleActivity(
            rule,
            MakeWin("Antigravity", "App.xaml.cs - my-project - Antigravity"),
            "1576874609507049613");
        Assert.Equal(2, withFile.StatusDisplayType);
        Assert.Equal("Antigravity", withFile.Details);
        Assert.Equal("In my-project - App.xaml.cs", withFile.State);

        var folderOnly = TitleParser.ParseRuleActivity(
            rule,
            MakeWin("Antigravity", "my-project - Antigravity"),
            "1576874609507049613");
        Assert.Equal("Antigravity", folderOnly.Details);
        Assert.Equal("In my-project", folderOnly.State);

        var middleAppWithFile = TitleParser.ParseRuleActivity(
            rule,
            MakeWin("Antigravity", "Discord RDP - Antigravity - Discord Rich Presence App"),
            "1576874609507049613");
        Assert.Equal("Antigravity", middleAppWithFile.Details);
        Assert.Equal("In Discord RDP - Discord Rich Presence App", middleAppWithFile.State);

        rule.ShowFileName = false;
        var middleAppHidden = TitleParser.ParseRuleActivity(
            rule,
            MakeWin("Antigravity", "Discord RDP - Antigravity - Discord Rich Presence App"),
            "1576874609507049613");
        Assert.Equal("Antigravity", middleAppHidden.Details);
        Assert.Equal("In Discord RDP", middleAppHidden.State);

        var middleFileHidden = TitleParser.ParseRuleActivity(
            rule,
            MakeWin("Antigravity", "Discord RDP - Antigravity - MainWindow.xaml.cs"),
            "1576874609507049613");
        Assert.Equal("In Discord RDP", middleFileHidden.State);
    }

    [Fact]
    public void BlenderFigmaClaude_HideFileWhenShowFileNameIsFalse()
    {
        var rules = ConfigStore.CreateDefaultRules();

        var blender = rules.First(r => r.Id == "blender");
        blender.ShowFileName = false;
        var blenderAct = TitleParser.ParseRuleActivity(blender, MakeWin("blender", @"Blender* [C:\art\donut.blend]"), "1576874609507049613");
        Assert.Equal("Blender", blenderAct.Details);
        Assert.Equal("Working in Blender", blenderAct.State);

        var figma = rules.First(r => r.Id == "figma");
        figma.ShowFileName = false;
        var figmaAct = TitleParser.ParseRuleActivity(figma, MakeWin("Figma", "Landing Page – Figma"), "1576874609507049613");
        Assert.Equal("Figma", figmaAct.Details);
        Assert.Equal("Designing in Figma", figmaAct.State);

        var claude = rules.First(r => r.Id == "claude-desktop");
        claude.ShowFileName = false;
        var claudeAct = TitleParser.ParseRuleActivity(claude, MakeWin("Claude", "Secret Chat - Claude"), "1576874609507049613");
        Assert.Equal("Claude", claudeAct.Details);
        Assert.Equal("Active", claudeAct.State);
    }

    [Theory]
    [InlineData(@"Blender* [C:\art\donut.blend]", "Working on donut.blend")]
    [InlineData("character.blend - Blender 4.2", "Working on character.blend")]
    [InlineData("Blender", "Working on a new scene")]
    public void Blender_ExtractsSceneFile(string title, string expectedState)
    {
        var rule = ConfigStore.CreateDefaultRules().First(r => r.Id == "blender");
        var act = TitleParser.ParseRuleActivity(rule, MakeWin("blender", title), "1576874609507049613");

        Assert.Equal(2, act.StatusDisplayType);
        Assert.Equal("Blender", act.Details);
        Assert.Equal(expectedState, act.State);
    }

    [Theory]
    [InlineData("Landing Page – Figma", "Designing Landing Page")]
    [InlineData("Figma", "Browsing files")]
    [InlineData("Recents – Figma", "Browsing files")]
    public void Figma_ExtractsDesignFile(string title, string expectedState)
    {
        var rule = ConfigStore.CreateDefaultRules().First(r => r.Id == "figma");
        var act = TitleParser.ParseRuleActivity(rule, MakeWin("Figma", title), "1576874609507049613");

        Assert.Equal(2, act.StatusDisplayType);
        Assert.Equal("Figma", act.Details);
        Assert.Equal(expectedState, act.State);
    }

    [Fact]
    public void ClaudeAndCodexDesktop_ParseTitlesCleanly()
    {
        var rules = ConfigStore.CreateDefaultRules();
        var claude = rules.First(r => r.Id == "claude-desktop");
        var codex = rules.First(r => r.Id == "codex-desktop");

        var claudeAct = TitleParser.ParseRuleActivity(claude, MakeWin("Claude", "Refactor IPC client - Claude"), "1576874609507049613");
        Assert.Equal(2, claudeAct.StatusDisplayType);
        Assert.Equal("Claude", claudeAct.Details);
        Assert.Equal("Refactor IPC client", claudeAct.State);

        var codexAct = TitleParser.ParseRuleActivity(codex, MakeWin("Codex", "api-gateway - Codex"), "1576874609507049613");
        Assert.Equal(2, codexAct.StatusDisplayType);
        Assert.Equal("Codex", codexAct.Details);
        Assert.Equal("In api-gateway", codexAct.State);
    }

    [Fact]
    public void CliActivity_IncludesFolderName()
    {
        var rules = ConfigStore.CreateDefaultRules();
        var claudeCode = rules.First(r => r.Id == "claude-code");
        var codexCli = rules.First(r => r.Id == "codex-cli");

        var act1 = TitleParser.BuildCliActivity(claudeCode, 200, "my-app", "1576874609507049613");
        Assert.Equal(2, act1.StatusDisplayType);
        Assert.Equal("Claude Code", act1.Details);
        Assert.Equal("In my-app", act1.State);

        var act2 = TitleParser.BuildCliActivity(codexCli, 201, "backend", "1576874609507049613");
        Assert.Equal(2, act2.StatusDisplayType);
        Assert.Equal("Codex CLI", act2.Details);
        Assert.Equal("In backend", act2.State);
    }

    [Fact]
    public void Browser_ParsesStreamingWithStateStatusDisplayAndRespectsPrivacyFlags()
    {
        var settings = new BrowserSettings { Enabled = true, ShowVideoTitles = true, ShowPageTitles = false };

        var yt = TitleParser.ParseBrowserActivity(
            MakeWin("chrome", "(3) Building a Synth - YouTube - Google Chrome"),
            settings,
            "1576874609507049613");
        Assert.Equal(ActivityKind.Watching, yt.Kind);
        Assert.Equal(1, yt.StatusDisplayType);
        Assert.Equal("Building a Synth", yt.Details);
        Assert.Equal("YouTube", yt.State);

        var ytHome = TitleParser.ParseBrowserActivity(
            MakeWin("chrome", "YouTube - Google Chrome"),
            settings,
            "1576874609507049613");
        Assert.Equal("Browsing YouTube", ytHome.Details);
        Assert.Equal("YouTube", ytHome.State);

        var ytPwaPrefix = TitleParser.ParseBrowserActivity(
            MakeWin("chrome", "YouTube - My Video"),
            settings,
            "1576874609507049613");
        Assert.Equal("My Video", ytPwaPrefix.Details);
        Assert.Equal("YouTube", ytPwaPrefix.State);

        var media = new BrowserMediaInfo(
            "I Cook Dinner But My Budget Doubles Every Day",
            "Joshua Weissman",
            true,
            TimeSpan.FromMinutes(25) + TimeSpan.FromSeconds(11),
            TimeSpan.FromMinutes(35) + TimeSpan.FromSeconds(7));

        var ytPwaMedia = TitleParser.ParseBrowserActivity(
            MakeWin("chrome", "YouTube"),
            settings,
            "1576874609507049613",
            media);
        Assert.Equal(ActivityKind.Watching, ytPwaMedia.Kind);
        Assert.Equal("I Cook Dinner But My Budget Doubles Every Day", ytPwaMedia.Details);
        Assert.Equal("YouTube", ytPwaMedia.State);
        Assert.NotNull(ytPwaMedia.StartUnixOverride);
        Assert.NotNull(ytPwaMedia.EndUnixSeconds);
        Assert.Equal(35 * 60 + 7, (int)(ytPwaMedia.EndUnixSeconds!.Value - ytPwaMedia.StartUnixOverride!.Value));

        var twitch = TitleParser.ParseBrowserActivity(
            MakeWin("firefox", "coding stream - Twitch — Mozilla Firefox"),
            settings,
            "1576874609507049613");
        Assert.Equal(ActivityKind.Watching, twitch.Kind);
        Assert.Equal(1, twitch.StatusDisplayType);
        Assert.Equal("coding stream", twitch.Details);
        Assert.Equal("Twitch", twitch.State);

        var netflix = TitleParser.ParseBrowserActivity(
            MakeWin("msedge", "Dark - Netflix and 4 more pages - Personal - Microsoft Edge"),
            settings,
            "1576874609507049613");
        Assert.Equal(ActivityKind.Watching, netflix.Kind);
        Assert.Equal("Netflix", netflix.State);

        var spotify = TitleParser.ParseBrowserActivity(
            MakeWin("chrome", "Track Name - Spotify - Google Chrome"),
            settings,
            "1576874609507049613");
        Assert.Equal(ActivityKind.Listening, spotify.Kind);
        Assert.Equal(1, spotify.StatusDisplayType);
        Assert.Equal("Track Name", spotify.Details);
        Assert.Equal("Spotify", spotify.State);

        var searchHidden = TitleParser.ParseBrowserActivity(
            MakeWin("chrome", "c# named pipes - Google Search - Google Chrome"),
            settings,
            "1576874609507049613");
        Assert.Equal(ActivityKind.Watching, searchHidden.Kind);
        Assert.Equal("Searching the web", searchHidden.Details);

        var genericHidden = TitleParser.ParseBrowserActivity(
            MakeWin("chrome", "Private Bank Portal - Google Chrome"),
            settings,
            "1576874609507049613");
        Assert.Equal(ActivityKind.Watching, genericHidden.Kind);
        Assert.Equal("Browsing the web", genericHidden.Details);

        settings.ShowPageTitles = true;
        var searchShown = TitleParser.ParseBrowserActivity(
            MakeWin("chrome", "c# named pipes - Google Search - Google Chrome"),
            settings,
            "1576874609507049613");
        Assert.Equal("c# named pipes - Google Search", searchShown.Details);
    }

    [Theory]
    [InlineData("New Tab - Google Chrome (Incognito)", true)]
    [InlineData("Mozilla Firefox Private Browsing", true)]
    [InlineData("New Tab - InPrivate - Microsoft Edge", true)]
    [InlineData("New Incognito Tab", true)]
    [InlineData("YouTube - Google Chrome", false)]
    public void IncognitoTitleDetection_FlagsPrivateWindowsOnly(string title, bool expected)
    {
        Assert.Equal(expected, IncognitoDetector.IsPrivateTitle(title));
    }

    [Theory]
    [InlineData("Incognito", true)]
    [InlineData("Incognito (2)", true)]
    [InlineData("InPrivate", true)]
    [InlineData("Private", true)]
    [InlineData("Private Repo - GitHub", false)]
    [InlineData("My Private Video", false)]
    public void IncognitoButtonName_FlagsChromeButtonsNotPageTitles(string name, bool expected)
    {
        Assert.Equal(expected, IncognitoDetector.IsIncognitoChromeButtonName(name));
    }

    [Fact]
    public void CustomTemplate_ReplacesPlaceholders()
    {
        var rule = new AppRule
        {
            Id = "custom",
            Name = "Aseprite",
            Parser = ParserMode.Template,
            DetailsTemplate = "Drawing in {app}",
            StateTemplate = "{title}"
        };

        var act = TitleParser.ParseRuleActivity(rule, MakeWin("Aseprite", "hero.aseprite"), "1576874609507049613");
        Assert.Equal(2, act.StatusDisplayType);
        Assert.Equal("Drawing in Aseprite", act.Details);
        Assert.Equal("hero.aseprite", act.State);
    }

    [Theory]
    [InlineData("MainWindow.xaml.cs - Antigravity", true, "Editing MainWindow.xaml.cs")]
    [InlineData("MainWindow.xaml.cs - Antigravity", false, "Idle")]
    [InlineData("Antigravity - MainWindow.xaml.cs", true, "Editing MainWindow.xaml.cs")]
    [InlineData("Antigravity - MainWindow.xaml.cs", false, "Idle")]
    [InlineData("MainWindow.xaml.cs (Working Tree) - Antigravity", false, "Idle")]
    public void VsCodeLike_StandaloneFile_RespectsShowFileName(string title, bool showFileName, string expectedState)
    {
        var rule = ConfigStore.CreateDefaultRules().First(r => r.Id == "antigravity");
        rule.ShowFileName = showFileName;

        var act = TitleParser.ParseRuleActivity(rule, MakeWin("Antigravity", title), "1576874609507049613");
        Assert.Equal("Antigravity", act.Details);
        Assert.Equal(expectedState, act.State);
    }

    [Theory]
    [InlineData("Discord RDP - MainWindow.xaml.cs - Antigravity", true, "In Discord RDP - MainWindow.xaml.cs")]
    [InlineData("Discord RDP - MainWindow.xaml.cs - Antigravity", false, "In Discord RDP")]
    [InlineData("MainWindow.xaml.cs - Antigravity - Discord RDP", false, "In Discord RDP")]
    [InlineData("MainWindow.xaml.cs • Discord RDP • Antigravity", false, "In Discord RDP")]
    [InlineData("Discord RDP - Antigravity (Administrator) - MainWindow.xaml.cs", false, "In Discord RDP")]
    [InlineData("Presence.Tests - Antigravity", false, "In Presence.Tests")]
    public void VsCodeLike_FolderAndFileVariants_HideFileButKeepFolder(string title, bool showFileName, string expectedState)
    {
        var rule = ConfigStore.CreateDefaultRules().First(r => r.Id == "antigravity");
        rule.ShowFileName = showFileName;

        var act = TitleParser.ParseRuleActivity(rule, MakeWin("Antigravity", title), "1576874609507049613");
        Assert.Equal("Antigravity", act.Details);
        Assert.Equal(expectedState, act.State);
    }

    [Fact]
    public void VsCodeLike_TemplateWithFileToken_OmitsFileWhenShowFileNameIsFalse()
    {
        var rule = ConfigStore.CreateDefaultRules().First(r => r.Id == "antigravity");
        rule.StateTemplate = "In {folder} {file}";
        rule.ShowFileName = false;

        var act = TitleParser.ParseRuleActivity(
            rule,
            MakeWin("Antigravity", "MainWindow.xaml.cs - Discord RDP - Antigravity"),
            "1576874609507049613");

        Assert.Equal("In Discord RDP", act.State);
    }

    [Fact]
    public void GenericRules_HideTitleWhenShowFileNameIsFalse()
    {
        var rules = ConfigStore.CreateDefaultRules();

        var unity = rules.First(r => r.Id == "unity");
        unity.ShowFileName = false;
        var unityAct = TitleParser.ParseRuleActivity(unity, MakeWin("Unity", "SampleScene.unity - MyGame - Unity"), "1576874609507049613");
        Assert.Equal("Unity", unityAct.Details);
        Assert.Equal("Unity Editor", unityAct.State);

        var obsidian = rules.First(r => r.Id == "obsidian");
        obsidian.ShowFileName = false;
        var obsidianAct = TitleParser.ParseRuleActivity(obsidian, MakeWin("Obsidian", "Secret Note - Vault - Obsidian"), "1576874609507049613");
        Assert.Equal("Obsidian", obsidianAct.Details);
        Assert.Equal("Active", obsidianAct.State);
    }
}
