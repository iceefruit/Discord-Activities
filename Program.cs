using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using Presence.Core;
using Presence.UI;
using WinForms = System.Windows.Forms;
using WpfApp = System.Windows.Application;

namespace Presence;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        WinForms.Application.ThreadException += OnThreadException;
        WinForms.Application.SetHighDpiMode(WinForms.HighDpiMode.PerMonitorV2);

        var minimizedOnly = HasArg(args, "--minimized");
        var forceOpen = HasArg(args, "--open");
        var waitPid = ParseWaitPid(args);
        var applyUpdateTarget = GetArgValue(args, "--apply-update");
        var cleanupUpdatePath = GetArgValue(args, "--cleanup-update");

        if (!string.IsNullOrWhiteSpace(applyUpdateTarget))
        {
            RunApplyUpdateFlow(applyUpdateTarget, waitPid, openAfter: !minimizedOnly || forceOpen);
            return;
        }

        if (InstallManager.ShouldRunInstallerFlow(args))
        {
            RunDownloadedExeInstallerFlow();
            return;
        }

        WaitForPreviousProcessIfRequested(waitPid);

        if (!string.IsNullOrWhiteSpace(cleanupUpdatePath))
        {
            _ = Task.Run(() => InstallManager.CleanupTempUpdateFileAsync(cleanupUpdatePath));
        }

        using var singleInstanceMutex = new Mutex(true, InstallManager.SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            if (!minimizedOnly || forceOpen)
            {
                InstallManager.SignalRunningInstanceToShow();
            }

            return;
        }

        var startMinimized = minimizedOnly && !forceOpen;
        WinForms.Application.Run(new TrayAppHost(singleInstanceMutex, startMinimized));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunApplyUpdateFlow(string targetExePath, int? waitPid, bool openAfter)
    {
        var isDark = ReadSavedDarkTheme();
        WpfUiHost.EnsureThemeResourcesInitialized(isDark);

        try
        {
            var sourceExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(sourceExe) || !File.Exists(sourceExe))
            {
                return;
            }

            RunProgressInstallDialog(
                title: "Updating Presence",
                versionTag: InstallManager.CurrentVersionTag,
                isDarkTheme: isDark,
                sourceExePath: sourceExe,
                targetExePath: targetExePath,
                targetVersion: InstallManager.CurrentVersion,
                waitPid: waitPid,
                openAfter: openAfter,
                cleanupSelfAfterLaunch: true);
        }
        finally
        {
            WpfApp.Current?.Shutdown();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunDownloadedExeInstallerFlow()
    {
        var isDark = ReadSavedDarkTheme();
        WpfUiHost.EnsureThemeResourcesInitialized(isDark);

        try
        {
            var sourceExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(sourceExe) || !File.Exists(sourceExe))
            {
                return;
            }

            var installed = InstallManager.GetInstalledVersion();
            var incoming = InstallManager.CurrentVersion;

            if (installed is null || incoming > installed)
            {
                var title = installed is null
                    ? "Installing Presence"
                    : $"Updating Presence ({InstallManager.FormatVersionTag(installed)} → {InstallManager.CurrentVersionTag})";

                RunProgressInstallDialog(
                    title: title,
                    versionTag: InstallManager.CurrentVersionTag,
                    isDarkTheme: isDark,
                    sourceExePath: sourceExe,
                    targetExePath: InstallManager.InstalledExePath,
                    targetVersion: incoming,
                    waitPid: null,
                    openAfter: true,
                    cleanupSelfAfterLaunch: false);
                return;
            }

            if (incoming == installed)
            {
                var prompt = new InstallPromptDialog(
                    title: $"Presence {InstallManager.CurrentVersionTag} is already installed",
                    message: $"Presence {InstallManager.CurrentVersionTag} is already installed on this computer.\n\nWould you like to repair the installed files or open the app?",
                    primaryLabel: "Repair Files",
                    secondaryLabel: "Open App",
                    cancelLabel: "Cancel",
                    versionBadge: InstallManager.CurrentVersionTag,
                    isDarkTheme: isDark);

                prompt.ShowDialog();

                if (prompt.Result == InstallPromptResult.Primary)
                {
                    RunProgressInstallDialog(
                        title: "Repairing Presence",
                        versionTag: InstallManager.CurrentVersionTag,
                        isDarkTheme: isDark,
                        sourceExePath: sourceExe,
                        targetExePath: InstallManager.InstalledExePath,
                        targetVersion: incoming,
                        waitPid: null,
                        openAfter: true,
                        cleanupSelfAfterLaunch: false);
                }
                else if (prompt.Result == InstallPromptResult.Secondary)
                {
                    OpenInstalledApp();
                }

                return;
            }

            var installedTag = InstallManager.FormatVersionTag(installed);
            var olderError = new InstallPromptDialog(
                title: "Older version cannot be installed",
                message: $"You opened Presence {InstallManager.CurrentVersionTag}, which is older than your installed version ({installedTag}).\n\nInstalling an older version is blocked to protect your settings and app files.",
                primaryLabel: $"Open Installed {installedTag}",
                secondaryLabel: null,
                cancelLabel: "Close",
                versionBadge: InstallManager.CurrentVersionTag,
                isDarkTheme: isDark);

            olderError.ShowDialog();
            if (olderError.Result == InstallPromptResult.Primary)
            {
                OpenInstalledApp();
            }
        }
        finally
        {
            WpfApp.Current?.Shutdown();
        }
    }

    private static void RunProgressInstallDialog(
        string title,
        string versionTag,
        bool isDarkTheme,
        string sourceExePath,
        string targetExePath,
        Version targetVersion,
        int? waitPid,
        bool openAfter,
        bool cleanupSelfAfterLaunch)
    {
        var window = new UpdateProgressWindow(title, versionTag, isDarkTheme);
        var succeeded = false;
        var started = false;

        window.ContentRendered += async (_, _) =>
        {
            if (started)
            {
                return;
            }

            started = true;
            try
            {
                var progress = new Progress<InstallProgress>(p =>
                    window.UpdateProgress(p.Stage, p.Detail, p.Percent, p.IsIndeterminate));

                await Task.Run(() => InstallManager.InstallOrReplaceAsync(
                    sourceExePath,
                    targetExePath,
                    targetVersion,
                    waitPid,
                    progress));

                succeeded = true;
                await Task.Delay(180);
                window.Close();
            }
            catch (Exception ex)
            {
                CrashLogger.Log("InstallerFlow", ex);
                window.ShowError("Installation Failed", ex.Message);
            }
        };

        window.ShowDialog();

        if (!succeeded || !File.Exists(targetExePath))
        {
            return;
        }

        try
        {
            var psi = new ProcessStartInfo(targetExePath)
            {
                UseShellExecute = false
            };
            psi.ArgumentList.Add(openAfter ? "--open" : "--minimized");
            if (cleanupSelfAfterLaunch)
            {
                psi.ArgumentList.Add("--cleanup-update");
                psi.ArgumentList.Add(sourceExePath);
            }

            Process.Start(psi);
        }
        catch (Exception ex)
        {
            CrashLogger.Log("LaunchAfterInstall", ex);
        }
    }

    private static void OpenInstalledApp()
    {
        if (InstallManager.SignalRunningInstanceToShow())
        {
            return;
        }

        if (!File.Exists(InstallManager.InstalledExePath))
        {
            return;
        }

        try
        {
            var psi = new ProcessStartInfo(InstallManager.InstalledExePath)
            {
                UseShellExecute = false
            };
            psi.ArgumentList.Add("--open");
            Process.Start(psi);
        }
        catch
        {
        }
    }

    private static bool ReadSavedDarkTheme()
    {
        try
        {
            var store = new ConfigStore();
            if (!File.Exists(store.ConfigPath))
            {
                return true;
            }

            return store.Load().DarkTheme;
        }
        catch
        {
            return true;
        }
    }

    private static bool HasArg(string[] args, string flag) =>
        args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

    private static string? GetArgValue(string[] args, string flag)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private static int? ParseWaitPid(string[] args)
    {
        var raw = GetArgValue(args, "--wait-pid");
        return int.TryParse(raw, out var pid) && pid > 0 ? pid : null;
    }

    private static void WaitForPreviousProcessIfRequested(int? waitPid)
    {
        if (waitPid is not > 0)
        {
            return;
        }

        try
        {
            using var proc = Process.GetProcessById(waitPid.Value);
            proc.WaitForExit(3000);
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
    private readonly EventWaitHandle _shutdownWindowEvent;
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly WinForms.Control _marshalControl;
    private readonly ConfigStore _configStore;
    private readonly PresenceService _presenceService;
    private readonly UpdateService _updateService;
    private readonly ForegroundFocusTracker _focusTracker;
    private readonly TrayIcon _trayIcon;

    private AppConfig _config;
    private WpfUiHost? _uiHost;
    private bool _uiInitialized;
    private bool _isPaused;
    private bool _isExiting;
    private bool _justUpdated;

    public TrayAppHost(Mutex singleInstanceMutex, bool startMinimized)
    {
        _singleInstanceMutex = singleInstanceMutex;

        _marshalControl = new WinForms.Control();
        _marshalControl.CreateControl();

        _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, InstallManager.ShowEventName);
        _shutdownWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, InstallManager.ShutdownEventName);
        StartControlEventListener(_showWindowEvent, _shutdownWindowEvent, _shutdownCts.Token);

        _configStore = new ConfigStore();
        _config = _configStore.Load();

        var currentTag = InstallManager.CurrentVersionTag;
        if (!string.IsNullOrWhiteSpace(_config.LastInstalledVersion) &&
            InstallManager.TryParseVersion(_config.LastInstalledVersion, out var previousVersion) &&
            previousVersion < InstallManager.CurrentVersion)
        {
            _justUpdated = true;
        }

        if (!string.Equals(_config.LastInstalledVersion, currentTag, StringComparison.OrdinalIgnoreCase))
        {
            _config.LastInstalledVersion = currentTag;
            _configStore.Save(_config);
        }

        if (_config.StartWithWindows)
        {
            StartupManager.SetEnabled(true);
        }

        _presenceService = new PresenceService(_config);
        _presenceService.SnapshotChanged += OnSnapshotChanged;

        _updateService = new UpdateService(_config, OnUpdateConfigChanged);
        _updateService.StateChanged += state => MarshalToUi(() => OnUpdateStateChanged(state));
        _updateService.DownloadedUpdateReady += (path, release) => MarshalToUi(() => ApplyDownloadedUpdate(path, release));

        var initialForeground = WindowWatcher.GetForegroundWindowInfo();
        if (initialForeground is not null && initialForeground.Hwnd != 0)
        {
            _presenceService.RecordForegroundFocus(initialForeground.Hwnd);
        }

        _focusTracker = new ForegroundFocusTracker(hwnd => _presenceService.RecordForegroundFocus(hwnd));

        _trayIcon = new TrayIcon(_config.DarkTheme, GetSwitchMenuState);
        _trayIcon.OpenRequested += () => MarshalToUi(() => ShowMainWindow());
        _trayIcon.TogglePauseRequested += () => MarshalToUi(TogglePause);
        _trayIcon.SwitchAutoRequested += () => MarshalToUi(() => SwitchToApp(null));
        _trayIcon.SwitchAppRequested += app => MarshalToUi(() => SwitchToApp(app));
        _trayIcon.CheckForUpdatesRequested += () => MarshalToUi(HandleTrayUpdateClick);
        _trayIcon.RestartRequested += () => MarshalToUi(() => ExitApplication(restart: true));
        _trayIcon.ExitRequested += () => MarshalToUi(() => ExitApplication(restart: false));

        _presenceService.Start();
        _updateService.StartBackgroundChecks();
        MemoryTrimmer.TrimDeferred(2500);

        if (!startMinimized)
        {
            MarshalToUi(() => ShowMainWindow());
        }
    }

    private (IReadOnlyList<SwitchableApp> OpenApps, string? PinnedKey) GetSwitchMenuState()
    {
        var openApps = _presenceService.GetOpenSwitchableApps();
        var pinnedKey = _presenceService.PinnedTarget?.Key;
        return (openApps, pinnedKey);
    }

    private void StartControlEventListener(
        EventWaitHandle showEvent,
        EventWaitHandle shutdownEvent,
        CancellationToken ct)
    {
        _ = Task.Run(() =>
        {
            var handles = new WaitHandle[] { showEvent, shutdownEvent, ct.WaitHandle };
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var index = WaitHandle.WaitAny(handles);
                    if (index == 0 && !ct.IsCancellationRequested)
                    {
                        MarshalToUi(() => ShowMainWindow());
                    }
                    else if (index == 1 && !ct.IsCancellationRequested)
                    {
                        MarshalToUi(() => ExitApplication(restart: false));
                        break;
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

    private void OnUpdateConfigChanged(AppConfig updated)
    {
        MarshalToUi(() =>
        {
            _config = updated;
            _configStore.Save(updated);
        });
    }

    private void OnUpdateStateChanged(UpdateState state)
    {
        if (state.Status is UpdateStatus.UpdateAvailable or UpdateStatus.Downloading or UpdateStatus.Installing &&
            state.AvailableRelease is { } release)
        {
            _trayIcon.SetUpdateAvailable(release.TagName);
        }
        else
        {
            _trayIcon.SetUpdateAvailable(null);
        }
    }

    private async void HandleTrayUpdateClick()
    {
        var state = _updateService.CurrentState;
        if (state.Status == UpdateStatus.UpdateAvailable && state.AvailableRelease is not null)
        {
            ShowMainWindow("Settings");
            await _updateService.DownloadAndPrepareUpdateAsync(state.AvailableRelease);
            return;
        }

        await _updateService.CheckForUpdatesAsync(userInitiated: true);
        var after = _updateService.CurrentState;

        if (after.Status == UpdateStatus.UpdateAvailable && after.AvailableRelease is { } rel)
        {
            _trayIcon.ShowNotification("Presence Update Available", $"Version {rel.TagName} is ready to install.");
            ShowMainWindow("Settings");
        }
        else if (after.Status == UpdateStatus.UpToDate)
        {
            _trayIcon.ShowNotification("Presence", $"Presence {InstallManager.CurrentVersionTag} is up to date.");
        }
        else if (after.Status == UpdateStatus.Error)
        {
            _trayIcon.ShowNotification("Update Check Failed", after.DetailMessage);
        }
    }

    private void ApplyDownloadedUpdate(string downloadedExePath, ReleaseInfo release)
    {
        if (_isExiting)
        {
            return;
        }

        try
        {
            var targetExe = InstallManager.GetPreferredExecutablePath() ?? InstallManager.InstalledExePath;
            var openFlag = (_uiHost?.IsWindowOpen == true) ? "--open" : "--minimized";

            var psi = new ProcessStartInfo(downloadedExePath)
            {
                UseShellExecute = false
            };
            psi.ArgumentList.Add("--apply-update");
            psi.ArgumentList.Add(targetExe);
            psi.ArgumentList.Add("--wait-pid");
            psi.ArgumentList.Add(Environment.ProcessId.ToString());
            psi.ArgumentList.Add(openFlag);

            Process.Start(psi);
            ExitApplication(restart: false);
        }
        catch (Exception ex)
        {
            CrashLogger.Log("ApplyDownloadedUpdate", ex);
            _trayIcon.ShowNotification("Update Failed", $"Could not launch installer for {release.TagName}.");
        }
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

    private void ShowMainWindow(string? initialTab = null)
    {
        if (_isExiting)
        {
            return;
        }

        _uiInitialized = true;
        ShowWpfWindow(initialTab);
        _justUpdated = false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ShowWpfWindow(string? initialTab = null)
    {
        _uiHost ??= new WpfUiHost();
        _uiHost.ShowWindow(
            _configStore,
            _config,
            _presenceService,
            _updateService,
            _isPaused,
            _justUpdated,
            onConfigSaved: HandleConfigSaved,
            onTogglePause: TogglePause,
            onThemeChanged: isDark => _trayIcon.SetTheme(isDark),
            onWindowClosed: () => MemoryTrimmer.TrimDeferred(250, collectGc: true),
            initialTab: initialTab);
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
        _updateService.Dispose();
        _focusTracker.Dispose();
        _trayIcon.Dispose();

        if (_uiInitialized)
        {
            ShutdownWpfUi();
        }

        await _presenceService.DisposeAsync();

        _showWindowEvent.Dispose();
        _shutdownWindowEvent.Dispose();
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
            var exePath = InstallManager.GetPreferredExecutablePath() ?? Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                try
                {
                    var psi = new ProcessStartInfo(exePath)
                    {
                        UseShellExecute = false
                    };
                    psi.ArgumentList.Add("--minimized");
                    psi.ArgumentList.Add("--wait-pid");
                    psi.ArgumentList.Add(Environment.ProcessId.ToString());
                    Process.Start(psi);
                }
                catch
                {
                }
            }
        }

        ExitThread();
    }
}
