using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Forms.Integration;
using System.Windows.Threading;
using Presence.Core;

namespace Presence.UI;

internal sealed class WpfUiHost
{
    private const string ControlsThemePath = "/Presence;component/UI/Themes/Controls.xaml";

    private MainWindow? _mainWindow;
    private bool _appInitialized;
    private Action<bool>? _onThemeChanged;
    private Action<bool>? _themeChangedHandler;

    public bool IsWindowOpen => _mainWindow is not null && _mainWindow.IsVisible;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void EnsureThemeResourcesInitialized(bool isDarkTheme)
    {
        Application.ResourceAssembly ??= typeof(WpfUiHost).Assembly;

        var app = Application.Current;
        if (app is null)
        {
            app = new Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown
            };
        }
        else
        {
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }

        app.DispatcherUnhandledException -= OnDispatcherUnhandledException;
        app.DispatcherUnhandledException += OnDispatcherUnhandledException;

        var merged = app.Resources.MergedDictionaries;
        var hasControls = merged.Any(d =>
            d.Source?.OriginalString?.EndsWith("UI/Themes/Controls.xaml", StringComparison.OrdinalIgnoreCase) == true);
        if (!hasControls)
        {
            merged.Add(new ResourceDictionary { Source = new Uri(ControlsThemePath, UriKind.Relative) });
        }

        ThemeManager.ApplyTheme(isDarkTheme);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void ShowWindow(
        ConfigStore configStore,
        AppConfig config,
        PresenceService presenceService,
        UpdateService updateService,
        bool isPaused,
        bool showJustUpdatedBanner,
        Action<AppConfig> onConfigSaved,
        Action onTogglePause,
        Action<bool> onThemeChanged,
        Action onWindowClosed,
        string? initialTab = null)
    {
        EnsureApplicationInitialized(config.DarkTheme, onThemeChanged);

        if (_mainWindow is null)
        {
            _mainWindow = new MainWindow(
                configStore,
                config,
                presenceService,
                onConfigSaved,
                onTogglePause,
                updateService,
                showJustUpdatedBanner);

            _mainWindow.SetPausedUi(isPaused);
            ElementHost.EnableModelessKeyboardInterop(_mainWindow);
            _mainWindow.Closed += (_, _) =>
            {
                _mainWindow = null;
                onWindowClosed();
            };

            _mainWindow.Show();
        }
        else
        {
            if (!_mainWindow.IsVisible)
            {
                _mainWindow.Show();
            }

            if (_mainWindow.WindowState == WindowState.Minimized)
            {
                _mainWindow.WindowState = WindowState.Normal;
            }
        }

        if (!string.IsNullOrWhiteSpace(initialTab))
        {
            _mainWindow.SelectTab(initialTab);
        }

        _mainWindow.Activate();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void UpdateSnapshot(PresenceSnapshot snapshot)
    {
        _mainWindow?.UpdateSnapshot(snapshot);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void SetPaused(bool isPaused)
    {
        _mainWindow?.SetPausedUi(isPaused);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void ShutdownIfInitialized()
    {
        if (!_appInitialized)
        {
            return;
        }

        if (_themeChangedHandler is not null)
        {
            ThemeManager.ThemeChanged -= _themeChangedHandler;
            _themeChangedHandler = null;
        }

        if (_mainWindow is not null)
        {
            _mainWindow.Close();
            _mainWindow = null;
        }

        Application.Current?.Shutdown();
        _appInitialized = false;
    }

    private void EnsureApplicationInitialized(bool isDarkTheme, Action<bool> onThemeChanged)
    {
        _onThemeChanged = onThemeChanged;

        if (_appInitialized)
        {
            return;
        }

        EnsureThemeResourcesInitialized(isDarkTheme);

        _themeChangedHandler = isDark =>
        {
            _mainWindow?.UpdateThemeIcon(isDark);
            _onThemeChanged?.Invoke(isDark);
        };
        ThemeManager.ThemeChanged += _themeChangedHandler;

        _appInitialized = true;
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        CrashLogger.Log("DispatcherUnhandledException", e.Exception);
    }
}
