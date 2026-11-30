using System.Windows;
using System.Windows.Media.Imaging;
using Presence.UI;

namespace Presence;

public partial class UpdateProgressWindow : Window
{
    private readonly Action? _onCancel;
    private bool _isErrorMode;

    public UpdateProgressWindow(
        string title,
        string versionTag,
        bool isDarkTheme,
        bool canCancel = false,
        Action? onCancel = null)
    {
        InitializeComponent();

        _onCancel = onCancel;
        Title = title;
        HeaderTitleText.Text = title;
        VersionText.Text = versionTag;

        if (canCancel)
        {
            FooterBorder.Visibility = Visibility.Visible;
            ActionButton.Content = "Cancel";
        }

        var iconUri = new Uri(
            isDarkTheme
                ? "pack://application:,,,/Assets/app.ico"
                : "pack://application:,,,/Assets/app-light.ico",
            UriKind.Absolute);
        Icon = BitmapFrame.Create(iconUri);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowChromeHelper.ApplyNativeCorners(this);
    }

    public void UpdateProgress(string status, string detail, double percent, bool isIndeterminate = false)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => UpdateProgress(status, detail, percent, isIndeterminate));
            return;
        }

        if (_isErrorMode)
        {
            return;
        }

        StatusText.Text = status;
        DetailText.Text = detail;
        ProgressBarControl.IsIndeterminate = isIndeterminate;
        if (!isIndeterminate)
        {
            ProgressBarControl.Value = Math.Clamp(percent, 0.0, 100.0);
        }
    }

    public void ShowError(string title, string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => ShowError(title, message));
            return;
        }

        _isErrorMode = true;
        HeaderTitleText.Text = title;
        StatusText.Text = title;
        DetailText.Text = message;
        ProgressBarControl.Visibility = Visibility.Collapsed;
        FooterBorder.Visibility = Visibility.Visible;
        ActionButton.Content = "Close";
        ActionButton.Style = (Style)FindResource("PrimaryButton");
    }

    private void ActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isErrorMode)
        {
            Close();
            return;
        }

        ActionButton.IsEnabled = false;
        StatusText.Text = "Cancelling...";
        _onCancel?.Invoke();
    }
}
