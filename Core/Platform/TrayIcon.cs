using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Presence.Core;

public sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly WinForms.ToolStripMenuItem _pauseItem;
    private readonly WinForms.ToolStripMenuItem _switchItem;
    private readonly WinForms.ToolStripMenuItem _updateItem;
    private readonly Func<(IReadOnlyList<SwitchableApp> OpenApps, string? PinnedKey)> _getSwitchMenuState;
    private Drawing.Icon _icon;

    public event Action? OpenRequested;
    public event Action? TogglePauseRequested;
    public event Action? SwitchAutoRequested;
    public event Action<SwitchableApp>? SwitchAppRequested;
    public event Action? CheckForUpdatesRequested;
    public event Action? RestartRequested;
    public event Action? ExitRequested;

    public TrayIcon(
        bool isDarkTheme,
        Func<(IReadOnlyList<SwitchableApp> OpenApps, string? PinnedKey)> getSwitchMenuState)
    {
        _getSwitchMenuState = getSwitchMenuState ?? throw new ArgumentNullException(nameof(getSwitchMenuState));
        _icon = LoadTrayIcon(isDarkTheme);

        _menu = new WinForms.ContextMenuStrip
        {
            RenderMode = WinForms.ToolStripRenderMode.System,
            ShowImageMargin = false,
            ShowCheckMargin = false
        };

        _pauseItem = new WinForms.ToolStripMenuItem("Pause");
        _pauseItem.Click += (_, _) => TogglePauseRequested?.Invoke();

        _switchItem = new WinForms.ToolStripMenuItem("Switch");
        if (_switchItem.DropDown is WinForms.ToolStripDropDownMenu dropDown)
        {
            dropDown.RenderMode = WinForms.ToolStripRenderMode.System;
            dropDown.ShowImageMargin = false;
            dropDown.ShowCheckMargin = true;
        }
        _switchItem.DropDownOpening += (_, _) => PopulateSwitchMenu();

        _updateItem = new WinForms.ToolStripMenuItem("Check for Updates");
        _updateItem.Click += (_, _) => CheckForUpdatesRequested?.Invoke();

        var restartItem = new WinForms.ToolStripMenuItem("Restart");
        restartItem.Click += (_, _) => RestartRequested?.Invoke();

        var exitItem = new WinForms.ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _menu.Items.Add(_pauseItem);
        _menu.Items.Add(_switchItem);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add(_updateItem);
        _menu.Items.Add(restartItem);
        _menu.Items.Add(exitItem);
        _menu.Opening += (_, _) => PopulateSwitchMenu();

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _icon,
            Text = "Presence",
            ContextMenuStrip = _menu,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => OpenRequested?.Invoke();
        PopulateSwitchMenu();
    }

    public void UpdateState(bool isPaused, string tooltip)
    {
        _pauseItem.Text = isPaused ? "Resume" : "Pause";
        var text = string.IsNullOrWhiteSpace(tooltip) ? "Presence" : $"Presence - {tooltip}";
        _notifyIcon.Text = text.Length > 63 ? text[..63] : text;
    }

    public void SetTheme(bool isDarkTheme)
    {
        var nextIcon = LoadTrayIcon(isDarkTheme);
        var previousIcon = _icon;
        _icon = nextIcon;
        _notifyIcon.Icon = _icon;
        previousIcon.Dispose();
    }

    public void SetUpdateAvailable(string? versionTag)
    {
        _updateItem.Text = string.IsNullOrWhiteSpace(versionTag)
            ? "Check for Updates"
            : $"Update to {versionTag}";
    }

    public void ShowNotification(string title, string message)
    {
        try
        {
            _notifyIcon.ShowBalloonTip(3500, title, message, WinForms.ToolTipIcon.None);
        }
        catch
        {
        }
    }

    private void PopulateSwitchMenu()
    {
        var items = _switchItem.DropDownItems;
        while (items.Count > 0)
        {
            var old = items[0];
            items.RemoveAt(0);
            old.Dispose();
        }

        IReadOnlyList<SwitchableApp> openApps;
        string? pinnedKey;
        try
        {
            (openApps, pinnedKey) = _getSwitchMenuState();
        }
        catch
        {
            openApps = Array.Empty<SwitchableApp>();
            pinnedKey = null;
        }

        var autoItem = new WinForms.ToolStripMenuItem("Auto")
        {
            Checked = string.IsNullOrEmpty(pinnedKey)
        };
        autoItem.Click += (_, _) => SwitchAutoRequested?.Invoke();
        items.Add(autoItem);

        items.Add(new WinForms.ToolStripSeparator());

        if (openApps.Count == 0)
        {
            var emptyItem = new WinForms.ToolStripMenuItem("No supported apps open")
            {
                Enabled = false
            };
            items.Add(emptyItem);
        }
        else
        {
            foreach (var app in openApps)
            {
                var captured = app;
                var appItem = new WinForms.ToolStripMenuItem(app.DisplayName)
                {
                    Checked = string.Equals(app.Key, pinnedKey, StringComparison.Ordinal)
                };
                appItem.Click += (_, _) => SwitchAppRequested?.Invoke(captured);
                items.Add(appItem);
            }
        }

        items.Add(new WinForms.ToolStripSeparator());

        var customItem = new WinForms.ToolStripMenuItem("Custom");
        customItem.Click += (_, _) => OpenRequested?.Invoke();
        items.Add(customItem);
    }

    private static Drawing.Icon LoadTrayIcon(bool isDarkTheme)
    {
        var resourceName = isDarkTheme
            ? "Presence.Assets.app.ico"
            : "Presence.Assets.app-light.ico";

        using var stream = typeof(TrayIcon).Assembly.GetManifestResourceStream(resourceName);
        if (stream is not null)
        {
            return new Drawing.Icon(stream, new Drawing.Size(32, 32));
        }

        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(processPath))
        {
            var associated = Drawing.Icon.ExtractAssociatedIcon(processPath);
            if (associated is not null)
            {
                return associated;
            }
        }

        return (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _icon.Dispose();
    }
}
