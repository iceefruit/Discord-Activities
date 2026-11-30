using System.IO;
using System.Windows;
using Presence.Core;
using Presence.UI;
using Xunit;

namespace Presence.Tests;

public class MainViewModelTests
{
    private static MainViewModel CreateViewModel(
        AppConfig? config = null,
        Action<AppConfig>? onSaved = null,
        Action? onTogglePause = null)
    {
        var cfg = config ?? ConfigStore.CreateDefaultConfig();
        var tempPath = Path.Combine(Path.GetTempPath(), $"presence-vm-{Guid.NewGuid():N}.json");
        var store = new ConfigStore(tempPath);
        var snapshot = new PresenceSnapshot(
            null,
            DiscordConnectionState.Disconnected,
            "No supported app active",
            false,
            false,
            DateTimeOffset.UtcNow);

        return new MainViewModel(
            store,
            cfg,
            snapshot,
            onSaved ?? (_ => { }),
            onTogglePause ?? (() => { }),
            useDebounce: false);
    }

    [Fact]
    public void Filtering_BySearchQueryAndCategory_UpdatesFilteredAppsReactively()
    {
        var cfg = ConfigStore.CreateDefaultConfig();
        cfg.Apps.Add(new AppRule
        {
            Id = "my-custom",
            Name = "Custom Render Tool",
            Category = AppCategory.Custom,
            ProcessNames = ["render"]
        });

        var vm = CreateViewModel(cfg);
        Assert.Equal(cfg.Apps.Count, vm.FilteredApps.Count);

        vm.CategoryFilter = "CLI";
        Assert.All(vm.FilteredApps, item => Assert.Equal(AppCategory.Cli, item.Category));
        Assert.True(vm.FilteredApps.Count >= 3);

        vm.SearchQuery = "claude";
        var cliMatch = Assert.Single(vm.FilteredApps);
        Assert.Equal("claude-code", cliMatch.Id);

        vm.CategoryFilter = "All";
        Assert.Equal(2, vm.FilteredApps.Count);

        vm.CategoryFilter = "Custom";
        vm.SearchQuery = string.Empty;
        var customMatch = Assert.Single(vm.FilteredApps);
        Assert.Equal("my-custom", customMatch.Id);
    }

    [Fact]
    public void Sliders_PollIntervalAndOpacity_UpdateConfigAndReadouts()
    {
        var cfg = ConfigStore.CreateDefaultConfig();
        var saveCount = 0;
        var vm = CreateViewModel(cfg, onSaved: _ => saveCount++);

        vm.PollIntervalSeconds = 4.5;
        Assert.Equal(4500, cfg.PollIntervalMs);
        Assert.Equal("4.5 s", vm.PollIntervalLabel);

        vm.WindowOpacityPercent = 85;
        Assert.Equal(0.85, cfg.WindowOpacity, precision: 2);
        Assert.Equal(0.85, vm.WindowOpacityValue, precision: 2);
        Assert.Equal("85%", vm.WindowOpacityLabel);
        Assert.True(saveCount >= 2);
    }

    [Fact]
    public void RuleToggle_UpdatesModelAndTriggersSave()
    {
        var cfg = ConfigStore.CreateDefaultConfig();
        var saved = false;
        var vm = CreateViewModel(cfg, onSaved: _ => saved = true);

        var first = vm.FilteredApps.First();
        var initial = first.Enabled;
        first.Enabled = !initial;

        Assert.Equal(!initial, cfg.Apps.First(a => a.Id == first.Id).Enabled);
        Assert.True(saved);
    }

    [Fact]
    public void UpdateSnapshot_SetsActiveRuleAndClearsWhenPausedOrIdle()
    {
        var cfg = ConfigStore.CreateDefaultConfig();
        var vm = CreateViewModel(cfg);

        var active = new DetectedActivity(
            "vscode",
            "Visual Studio Code",
            ActivityKind.Watching,
            "Editing MainWindow.xaml",
            "Workspace: Discord RDP",
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            "123",
            42,
            "vscode:42");

        vm.UpdateSnapshot(new PresenceSnapshot(
            active,
            DiscordConnectionState.Connected,
            "Connected",
            false,
            false,
            DateTimeOffset.UtcNow));

        Assert.True(vm.IsConnected);
        Assert.Equal("LIVE", vm.PreviewBadgeText);
        Assert.Equal("Watching Editing MainWindow.xaml", vm.PreviewHeader);
        Assert.True(vm.FilteredApps.First(a => a.Id == "vscode").IsActiveRule);
        Assert.False(vm.FilteredApps.First(a => a.Id == "blender").IsActiveRule);

        vm.UpdateSnapshot(new PresenceSnapshot(
            null,
            DiscordConnectionState.Disconnected,
            "Paused",
            true,
            false,
            DateTimeOffset.UtcNow));

        Assert.False(vm.IsConnected);
        Assert.Equal("PAUSED", vm.PreviewBadgeText);
        Assert.Equal("Resume", vm.PauseButtonLabel);
        Assert.All(vm.FilteredApps, r => Assert.False(r.IsActiveRule));
    }

    [Fact]
    public void BrowserToggle_UpdatesTabLabelAndFooterVisibility()
    {
        var cfg = ConfigStore.CreateDefaultConfig();
        var vm = CreateViewModel(cfg);

        Assert.False(vm.BrowserEnabled);
        Assert.Equal("Browser · Off", vm.BrowserTabLabel);
        Assert.True(vm.ShowBrowserOffBar);

        vm.EnableBrowserCommand.Execute(null);

        Assert.True(vm.BrowserEnabled);
        Assert.Equal("Browser · On", vm.BrowserTabLabel);
        Assert.False(vm.ShowBrowserOffBar);
    }

    [Fact]
    public void MonochromeResourceDictionaries_ParseCleanly()
    {
        Exception? threadEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }

                var dark = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Presence;component/Themes/DarkTheme.xaml", UriKind.Absolute)
                };
                var light = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Presence;component/Themes/LightTheme.xaml", UriKind.Absolute)
                };
                var controls = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Presence;component/Themes/Controls.xaml", UriKind.Absolute)
                };

                Assert.True(dark.Contains("BgCanvas"));
                Assert.True(light.Contains("BgCanvas"));
                Assert.True(controls.Contains("MinimalSlider"));
                Assert.True(controls.Contains("MinimalSwitch"));
                Assert.True(controls.Contains("PrimaryButton"));

                var merged = Application.Current!.Resources.MergedDictionaries;
                merged.Clear();
                merged.Add(dark);
                merged.Add(controls);

                var cfg = ConfigStore.CreateDefaultConfig();
                var store = new ConfigStore(Path.Combine(Path.GetTempPath(), $"presence-win-{Guid.NewGuid():N}.json"));
                var service = new PresenceService(cfg);

                var mainWindow = new MainWindow(
                    store,
                    cfg,
                    service,
                    _ => { },
                    () => { },
                    () => { },
                    () => { });

                var editDialog = new EditAppDialog(null);
                var confirmDialog = new ConfirmDialog("Confirm", "Proceed?", "Ok");

                ThemeManager.ApplyTheme(false);
                ThemeManager.ApplyTheme(true);

                mainWindow.AllowClose();
                mainWindow.Close();
                editDialog.Close();
                confirmDialog.Close();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(threadEx);
    }
}
