using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Presence.Core;
using Presence.UI;

namespace Presence;

public partial class App : Application
{
    private const string MutexName = @"Local\PresenceDiscordRpcSingleInstance";
    private const string ShowEventName = @"Local\PresenceDiscordRpcShowEvent";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private CancellationTokenSource? _shutdownCts;
    private ConfigStore? _configStore;
    private PresenceService? _presenceService;
    private ForegroundFocusTracker? _focusTracker;
    private TrayIcon? _trayIcon;
    private MainWindow? _mainWindow;
    private AppConfig? _config;
    private bool _isPaused;
    private bool _isQuitting;

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            SignalExistingInstance();
            Shutdown();
            return;
        }

        _shutdownCts = new CancellationTokenSource();
        _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        StartShowWindowListener(_showWindowEvent, _shutdownCts.Token);

        _configStore = new ConfigStore();
        _config = _configStore.Load();
        ThemeManager.ApplyTheme(_config.DarkTheme);

        _presenceService = new PresenceService(_config);
        _presenceService.SnapshotChanged += OnSnapshotChanged;

        var initialForeground = WindowWatcher.GetForegroundWindowInfo();
        if (initialForeground is not null && initialForeground.Hwnd != 0)
        {
            _presenceService.RecordForegroundFocus(initialForeground.Hwnd);
        }

        _focusTracker = new ForegroundFocusTracker(hwnd => _presenceService?.RecordForegroundFocus(hwnd));

        _trayIcon = new TrayIcon(_config.DarkTheme);
        _trayIcon.OpenRequested += () => Dispatcher.Invoke(ShowMainWindow);
        _trayIcon.TogglePauseRequested += () => Dispatcher.Invoke(TogglePause);
        _trayIcon.QuitRequested += () => Dispatcher.Invoke(QuitApplication);

        _mainWindow = new MainWindow(
            _configStore,
            _config,
            _presenceService,
            onConfigSaved: HandleConfigSaved,
            onTogglePause: TogglePause,
            onRequestHideToTray: () => _mainWindow?.Hide(),
            onRequestQuit: QuitApplication);

        ThemeManager.ThemeChanged += OnThemeChanged;

        _presenceService.Start();

        var startMinimized = e.Args.Any(arg =>
            string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase));

        if (!startMinimized)
        {
            _mainWindow.Show();
        }
    }

    private static void SignalExistingInstance()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out var existingEvent))
            {
                using (existingEvent)
                {
                    existingEvent.Set();
                }
            }
        }
        catch
        {
        }
    }

    private void StartShowWindowListener(EventWaitHandle showEvent, CancellationToken ct)
    {
        _ = Task.Run(() =>
        {
            var handles = new WaitHandle[] { showEvent, ct.WaitHandle };
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var index = WaitHandle.WaitAny(handles);
                    if (index == 0 && !ct.IsCancellationRequested)
                    {
                        Dispatcher.BeginInvoke(ShowMainWindow);
                    }
                    else
                    {
                        break;
                    }
                }
                catch
                {
                    break;
                }
            }
        }, ct);
    }

    private void OnSnapshotChanged(PresenceSnapshot snapshot)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var tooltip = snapshot.Activity is not null
                ? $"{snapshot.Activity.AppName}: {snapshot.Activity.Details}"
                : snapshot.StatusText;

            _trayIcon?.UpdateState(snapshot.IsPaused, tooltip);
            _mainWindow?.UpdateSnapshot(snapshot);
        });
    }

    private void OnThemeChanged(bool isDark)
    {
        _trayIcon?.SetTheme(isDark);
        _mainWindow?.UpdateThemeIcon(isDark);
    }

    private void HandleConfigSaved(AppConfig updated)
    {
        _config = updated;
        _configStore?.Save(updated);
        _presenceService?.ReloadConfig(updated);
    }

    private void TogglePause()
    {
        _isPaused = !_isPaused;
        _presenceService?.SetPaused(_isPaused);
        _mainWindow?.SetPausedUi(_isPaused);
    }

    private void ShowMainWindow()
    {
        if (_mainWindow is null)
        {
            return;
        }

        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }

        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }

        _mainWindow.Activate();
    }

    private async void QuitApplication()
    {
        if (_isQuitting)
        {
            return;
        }

        _isQuitting = true;
        ThemeManager.ThemeChanged -= OnThemeChanged;
        _shutdownCts?.Cancel();
        _focusTracker?.Dispose();
        _focusTracker = null;
        _mainWindow?.AllowClose();
        _mainWindow?.Close();

        if (_presenceService is not null)
        {
            await _presenceService.DisposeAsync();
        }

        _trayIcon?.Dispose();
        _showWindowEvent?.Dispose();
        _shutdownCts?.Dispose();
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash("DispatcherUnhandledException", e.Exception);
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            LogCrash("UnhandledException", ex);
        }
    }

    private static void LogCrash(string kind, Exception ex)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Presence");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "crash.log");
            var entry = $"[{DateTimeOffset.Now:O}] {kind}: {ex}{Environment.NewLine}{Environment.NewLine}";
            File.AppendAllText(path, entry);
        }
        catch
        {
        }
    }
}
