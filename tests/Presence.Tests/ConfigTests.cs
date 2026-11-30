using System.IO;
using Presence.Core;
using Xunit;

namespace Presence.Tests;

public class ConfigTests
{
    [Fact]
    public void DefaultConfig_HasBuiltInClientIdBrowserDisabledAndExpectedApps()
    {
        var cfg = ConfigStore.CreateDefaultConfig();

        Assert.Equal(ConfigStore.CurrentConfigVersion, cfg.ConfigVersion);
        Assert.Equal(ConfigStore.BuiltInDefaultClientId, cfg.DefaultClientId);
        Assert.False(cfg.Browser.Enabled);
        Assert.True(cfg.KeepLastWhenIdleOrDiscord);
        Assert.True(cfg.DarkTheme);
        Assert.Equal(1.0, cfg.WindowOpacity);

        var ids = cfg.Apps.Select(a => a.Id).ToHashSet();
        Assert.Contains("vscode", ids);
        Assert.Contains("antigravity", ids);
        Assert.Contains("claude-desktop", ids);
        Assert.Contains("codex-desktop", ids);
        Assert.Contains("blender", ids);
        Assert.Contains("figma", ids);
        Assert.Contains("claude-code", ids);
        Assert.Contains("codex-cli", ids);

        foreach (var id in new[] { "antigravity", "cursor", "windsurf", "visualstudio", "jetbrains", "blender", "figma" })
        {
            var rule = cfg.Apps.First(a => a.Id == id);
            Assert.Equal(ActivityKind.Watching, rule.ActivityType);
            Assert.DoesNotContain("/code.png", rule.ImageUrl, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ConfigStore_RoundTripsJson_AndMigratesV1Config()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"presence-test-{Guid.NewGuid():N}.json");
        try
        {
            var store = new ConfigStore(tempFile);
            var cfg = ConfigStore.CreateDefaultConfig();
            cfg.ConfigVersion = 1;
            cfg.DefaultClientId = string.Empty;
            cfg.Browser.Enabled = true;

            var antigravity = cfg.Apps.First(a => a.Id == "antigravity");
            antigravity.ImageUrl = ConfigStore.Icon("code.png");
            antigravity.ActivityType = ActivityKind.Playing;

            store.Save(cfg);
            var migrated = store.Load();
            Assert.Equal(ConfigStore.CurrentConfigVersion, migrated.ConfigVersion);
            Assert.Equal(ConfigStore.BuiltInDefaultClientId, migrated.DefaultClientId);
            Assert.True(migrated.Browser.Enabled);

            var migratedAntigravity = migrated.Apps.First(a => a.Id == "antigravity");
            Assert.Equal(ActivityKind.Watching, migratedAntigravity.ActivityType);
            Assert.DoesNotContain("/code.png", migratedAntigravity.ImageUrl, StringComparison.OrdinalIgnoreCase);

            migrated.DefaultClientId = "999888777";
            store.Save(migrated);
            var customLoaded = store.Load();
            Assert.Equal("999888777", customLoaded.DefaultClientId);
            Assert.Equal(cfg.Apps.Count, customLoaded.Apps.Count);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void ConfigStore_ClampsWindowOpacity_AndPersistsThemePreference()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"presence-opacity-{Guid.NewGuid():N}.json");
        try
        {
            var store = new ConfigStore(tempFile);
            var cfg = ConfigStore.CreateDefaultConfig();
            cfg.DarkTheme = false;
            cfg.WindowOpacity = 0.25;
            store.Save(cfg);

            var clampedLow = store.Load();
            Assert.False(clampedLow.DarkTheme);
            Assert.Equal(0.70, clampedLow.WindowOpacity, precision: 2);

            clampedLow.WindowOpacity = 0;
            store.Save(clampedLow);
            var zeroReset = store.Load();
            Assert.Equal(1.0, zeroReset.WindowOpacity, precision: 2);

            zeroReset.WindowOpacity = 1.8;
            store.Save(zeroReset);
            var clampedHigh = store.Load();
            Assert.Equal(1.0, clampedHigh.WindowOpacity, precision: 2);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }
}
