using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using Presence.Core;
using Presence.UI;
using WinForms = System.Windows.Forms;

namespace Presence;

internal static class Program
{
    private const string MutexName = @"Local\PresenceDiscordRpcSingleInstance";
    private const string ShowEventName = @"Local\PresenceDiscordRpcShowEvent";

    [STAThread]
    private static void Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        WinForms.Application.ThreadException += OnThreadException;

        WaitForPreviousProcessIfRequested(args);

        using var singleInstanceMutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            var minimizedOnly = args.Any(arg =>
                string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase));
            if (!minimizedOnly)
            {
                SignalExistingInstance();
            }

            return;
        }

        WinForms.Application.SetHighDpiMode(WinForms.HighDpiMode.PerMonitorV2);
        WinForms.Application.Run(new TrayAppHost(singleInstanceMutex, ShowEventName));
    }

    private static void WaitForPreviousProcessIfRequested(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (!string.Equals(args[i], "--wait-pid", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (int.TryParse(args[i + 1], out var pid) && pid > 0)
            {
                try
                {
                    using var proc = Process.GetProcessById(pid);
                    proc.WaitForExit(3000);
                }
                catch
                {
                }
            }

            break;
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

    private static void OnThreadException(object sender, ThreadExceptionEventArgs e)
    {
        CrashLogger.Log("ThreadException", e.Exception);
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            CrashLogger.Log("UnhandledException", ex);
        }
    }
}

internal sealed class TrayAppHost : WinForms.ApplicationContext
{
    private readonly Mutex _singleInstanceMutex;
    private readonly EventWaitHandle _showWindowEvent;
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly WinForms.Control _marshalControl;
    private readonly ConfigStore _configStore;
    private readonly PresenceService _presenceService;
    private readonly ForegroundFocusTracker _focusTracker;
    private readonly TrayIcon _trayIcon;

    private AppConfig _config;
    private WpfUiHost? _uiHost;
    private bool _uiInitialized;
    private bool _isPaused;
    private bool _isExiting;

    public TrayAppHost(Mutex singleInstanceMutex, string showEventName)
    {
        _singleInstanceMutex = singleInstanceMutex;

        _marshalControl = new WinForms.Control();
        _marshalControl.CreateControl();

        _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, showEventName);
        StartShowWindowListener(_showWindowEvent, _shutdownCts.Token);

        _configStore = new ConfigStore();
        _config = _configStore.Load();

        if (_config.StartWithWindows)
        {
            StartupManager.SetEnabled(true);
        }

        _presenceService = new PresenceService(_config);
        _presenceService.SnapshotChanged += OnSnapshotChanged;

        var initialForeground = WindowWatcher.GetForegroundWindowInfo();
        if (initialForeground is not null && initialForeground.Hwnd != 0)
        {
            _presenceService.RecordForegroundFocus(initialForeground.Hwnd);
        }

        _focusTracker = new ForegroundFocusTracker(hwnd => _presenceService.RecordForegroundFocus(hwnd));

        _trayIcon = new TrayIcon(_config.DarkTheme, GetSwitchMenuState);
        _trayIcon.OpenRequested += () => MarshalToUi(ShowMainWindow);
        _trayIcon.TogglePauseRequested += () => MarshalToUi(TogglePause);
        _trayIcon.SwitchAutoRequested += () => MarshalToUi(() => SwitchToApp(null));
        _trayIcon.SwitchAppRequested += app => MarshalToUi(() => SwitchToApp(app));
        _trayIcon.RestartRequested += () => MarshalToUi(() => ExitApplication(restart: true));
        _trayIcon.ExitRequested += () => MarshalToUi(() => ExitApplication(restart: false));

        _presenceService.Start();
        MemoryTrimmer.TrimDeferred(2500);
    }

    private (IReadOnlyList<SwitchableApp> OpenApps, string? PinnedKey) GetSwitchMenuState()
    {
        var openApps = _presenceService.GetOpenSwitchableApps();
        var pinnedKey = _presenceService.PinnedTarget?.Key;
        return (openApps, pinnedKey);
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
                        MarshalToUi(ShowMainWindow);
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

    private void MarshalToUi(Action action)
    {
        if (_isExiting || _marshalControl.IsDisposed || !_marshalControl.IsHandleCreated)
        {
            return;
        }

        try
        {
            _marshalControl.BeginInvoke(action);
        }
        catch
        {
        }
    }

    private void OnSnapshotChanged(PresenceSnapshot snapshot)
    {
        MarshalToUi(() =>
        {
            var tooltip = snapshot.Activity is not null
                ? $"{snapshot.Activity.AppName}: {snapshot.Activity.Details}"
                : snapshot.StatusText;

            _trayIcon.UpdateState(snapshot.IsPaused, tooltip);

            if (_uiInitialized)
            {
                UpdateUiSnapshot(snapshot);
            }
        });
    }

    private void HandleConfigSaved(AppConfig updated)
    {
        _config = updated;
        _configStore.Save(updated);
        _presenceService.ReloadConfig(updated);
    }

    private void TogglePause() => SetPaused(!_isPaused);

    private void SetPaused(bool paused)
    {
        if (_isPaused == paused)
        {
            return;
        }

        _isPaused = paused;
        _presenceService.SetPaused(_isPaused);

        if (_uiInitialized)
        {
            UpdateUiPaused(_isPaused);
        }
    }

    private void SwitchToApp(SwitchableApp? target)
    {
        if (target is not null && _isPaused)
        {
            SetPaused(false);
        }

        _presenceService.SetPinnedTarget(target);
    }

    private void ShowMainWindow()
    {
        if (_isExiting)
        {
            return;
        }

        _uiInitialized = true;
        ShowWpfWindow();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ShowWpfWindow()
    {
        _uiHost ??= new WpfUiHost();
        _uiHost.ShowWindow(
            _configStore,
            _config,
            _presenceService,
            _isPaused,
            onConfigSaved: HandleConfigSaved,
            onTogglePause: TogglePause,
            onThemeChanged: isDark => _trayIcon.SetTheme(isDark),
            onWindowClosed: () => MemoryTrimmer.TrimDeferred(250, collectGc: true));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void UpdateUiSnapshot(PresenceSnapshot snapshot)
    {
        _uiHost?.UpdateSnapshot(snapshot);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void UpdateUiPaused(bool isPaused)
    {
        _uiHost?.SetPaused(isPaused);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ShutdownWpfUi()
    {
        _uiHost?.ShutdownIfInitialized();
        _uiHost = null;
    }

    private async void ExitApplication(bool restart)
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        _shutdownCts.Cancel();
        _focusTracker.Dispose();
        _trayIcon.Dispose();

        if (_uiInitialized)
        {
            ShutdownWpfUi();
        }

        await _presenceService.DisposeAsync();

        _showWindowEvent.Dispose();
        _shutdownCts.Dispose();
        _marshalControl.Dispose();

        try
        {
            _singleInstanceMutex.ReleaseMutex();
        }
        catch
        {
        }

        _singleInstanceMutex.Dispose();

        if (restart)
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(exePath)
                    {
                        Arguments = $"--minimized --wait-pid {Environment.ProcessId}",
                        UseShellExecute = true
                    });
                }
                catch
                {
                }
            }
        }

        ExitThread();
    }
}
