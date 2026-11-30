using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Presence.Core;

public sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ToolStripMenuItem _pauseItem;
    private readonly Drawing.Icon _icon;

    public event Action? OpenRequested;
    public event Action? TogglePauseRequested;
    public event Action? QuitRequested;

    public TrayIcon()
    {
        _icon = CreateTrayIcon();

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

    private static Drawing.Icon CreateTrayIcon()
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using var g = Drawing.Graphics.FromImage(bmp);
        g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Drawing.Color.Transparent);

        using var bgBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(9, 9, 11));
        using var borderPen = new Drawing.Pen(Drawing.Color.FromArgb(250, 250, 250), 2f);
        g.FillEllipse(bgBrush, 2, 2, 28, 28);
        g.DrawEllipse(borderPen, 2, 2, 28, 28);

        using var dotBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(250, 250, 250));
        g.FillEllipse(dotBrush, 11, 11, 10, 10);

        return Drawing.Icon.FromHandle(bmp.GetHicon());
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon.Dispose();
    }
}
