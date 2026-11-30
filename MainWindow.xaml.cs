using System.ComponentModel;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Presence.Core;
using Presence.UI;

namespace Presence;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly Action _onRequestHideToTray;
    private readonly Action _onRequestQuit;
    private readonly AppConfig _config;
    private readonly DispatcherTimer _elapsedTimer;
    private bool _allowClose;

    public MainWindow(
        ConfigStore configStore,
        AppConfig config,
        PresenceService presenceService,
        Action<AppConfig> onConfigSaved,
        Action onTogglePause,
        Action onRequestHideToTray,
        Action onRequestQuit)
    {
        InitializeComponent();

        _config = config;
        _onRequestHideToTray = onRequestHideToTray;
        _onRequestQuit = onRequestQuit;

        _vm = new MainViewModel(
            configStore,
            config,
            presenceService.CurrentSnapshot,
            onConfigSaved,
            onTogglePause,
            openEditDialog: OpenEditRuleDialog,
            confirmAction: ShowConfirmDialog);

        _vm.PropertyChanged += OnViewModelPropertyChanged;
        DataContext = _vm;
        UpdateThemeIcon(config.DarkTheme);

        _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _elapsedTimer.Tick += (_, _) => _vm.RefreshElapsed();
        _elapsedTimer.Start();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowChromeHelper.ApplyNativeCorners(this);
        WindowChromeHelper.ApplyOpacity(this, _vm.WindowOpacityValue);
    }

    public void AllowClose() => _allowClose = true;

    public void SetPausedUi(bool isPaused) => _vm.SetPaused(isPaused);

    public void UpdateSnapshot(PresenceSnapshot snapshot) => _vm.UpdateSnapshot(snapshot);

    public void UpdateThemeIcon(bool isDark)
    {
        var uri = new Uri(
            isDark
                ? "pack://application:,,,/Assets/app.ico"
                : "pack://application:,,,/Assets/app-light.ico",
            UriKind.Absolute);
        Icon = BitmapFrame.Create(uri);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.WindowOpacityValue))
        {
            WindowChromeHelper.ApplyOpacity(this, _vm.WindowOpacityValue);
        }
    }

    private AppRule? OpenEditRuleDialog(AppRule? existing)
    {
        var dlg = new EditAppDialog(existing) { Owner = this };
        return dlg.ShowDialog() == true ? dlg.ResultRule : null;
    }

    private bool ShowConfirmDialog(string title, string message, string confirmLabel)
    {
        var dlg = new ConfirmDialog(title, message, confirmLabel) { Owner = this };
        return dlg.ShowDialog() == true;
    }

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void CloseWindow_Click(object sender, RoutedEventArgs e) =>
        Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _vm.FlushPendingSave();

        if (_allowClose)
        {
            _elapsedTimer.Stop();
            return;
        }

        if (_config.MinimizeToTray)
        {
            e.Cancel = true;
            _onRequestHideToTray();
        }
        else
        {
            e.Cancel = true;
            _onRequestQuit();
        }
    }
}
