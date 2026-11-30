using System.Windows;
using System.Windows.Media.Imaging;
using Presence.UI;

namespace Presence;

public enum InstallPromptResult
{
    Cancel,
    Secondary,
    Primary
}

public partial class InstallPromptDialog : Window
{
    public InstallPromptResult Result { get; private set; } = InstallPromptResult.Cancel;

    public InstallPromptDialog(
        string title,
        string message,
        string primaryLabel,
        string? secondaryLabel = null,
        string cancelLabel = "Cancel",
        string? versionBadge = null,
        bool isDarkTheme = true)
    {
        InitializeComponent();

        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        PrimaryButtonControl.Content = primaryLabel;
        CancelButton.Content = cancelLabel;

        if (!string.IsNullOrWhiteSpace(secondaryLabel))
        {
            SecondaryButtonControl.Content = secondaryLabel;
            SecondaryButtonControl.Visibility = Visibility.Visible;
        }

        if (!string.IsNullOrWhiteSpace(versionBadge))
        {
            VersionBadgeText.Text = versionBadge;
            VersionBadge.Visibility = Visibility.Visible;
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

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        Result = InstallPromptResult.Primary;
        DialogResult = true;
        Close();
    }

    private void Secondary_Click(object sender, RoutedEventArgs e)
    {
        Result = InstallPromptResult.Secondary;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Result = InstallPromptResult.Cancel;
        DialogResult = false;
        Close();
    }
}
