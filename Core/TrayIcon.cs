using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Presence.Core;

public sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ToolStripMenuItem _pauseItem;
    private Drawing.Icon _icon;

    public event Action? OpenRequested;
    public event Action? TogglePauseRequested;
    public event Action? QuitRequested;

    public TrayIcon(bool isDarkTheme = true)
    {
        _icon = LoadTrayIcon(isDarkTheme);

        var menu = new WinForms.ContextMenuStrip();
        var openItem = new WinForms.ToolStripMenuItem("Open Presence");
        openItem.Click += (_, _) => OpenRequested?.Invoke();

        _pauseItem = new WinForms.ToolStripMenuItem("Pause");
        _pauseItem.Click += (_, _) => TogglePauseRequested?.Invoke();

        var quitItem = new WinForms.ToolStripMenuItem("Quit");
        quitItem.Click += (_, _) => QuitRequested?.Invoke();

        menu.Items.Add(openItem);
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(quitItem);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _icon,
            Text = "Presence",
            ContextMenuStrip = menu,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => OpenRequested?.Invoke();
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
        _icon.Dispose();
    }
}
