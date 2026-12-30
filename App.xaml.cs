using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using ModernWpf;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    internal const string RestartArgument = "--restart";
    /// <summary>The uninstaller runs TweakHub with this to undo what would outlive it.</summary>
    internal const string UninstallCleanupArgument = "--uninstall-cleanup";
    private FileStream? _dataLock;
    private RunningInstance? _instance;
    private bool _exiting;

    /// <summary>Playbook to run once the elevated restart has opened the main window.</summary>
    public static string? StartupPlaybookId { get; set; }

    /// <summary>Fingerprint of the playbook the user confirmed before the restart; a different one is confirmed again.</summary>
    public static string? StartupPlaybookFingerprint { get; set; }
    internal static string? StartupPlaybookSelection { get; set; }

    /// <summary>The restore-point choice made in the review; without one the safe answer is to create it.</summary>
    internal static bool StartupPlaybookRestorePoint { get; set; } = true;
    internal const string RestorePointArgument = "restore-point";
    internal const string NoRestorePointArgument = "no-restore-point";

    /// <summary>Starts TweakHub again as administrator and closes this instance; false when UAC is declined.</summary>
    public static bool RestartElevated(params string[] arguments)
    {
        try
        {
            Restart(elevated: true, arguments);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
        return true;
    }

    internal static void Restart(bool elevated = false, params string[] arguments)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true };
        if (elevated) start.Verb = "runas";
        start.ArgumentList.Add(RestartArgument);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start);
        Current.Shutdown();
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        if (e.Args is [UninstallCleanupArgument])
        {
            // The HP charge limit is a SYSTEM task that carries its own script: it would keep running without TweakHub.
            if (Elevation.IsAdministrator) await PowerShellService.Instance.ExecuteScriptAsync(HpChargePause.Remove, true, TimeSpan.FromMinutes(1));
            Shutdown();
            return;
        }
        var restarting = e.Args is [RestartArgument, ..];
        var arguments = restarting || e.Args is [ElevatedLaunch.ElevatedArgument, ..] ? e.Args[1..] : e.Args;
        try
        {
            // A launched replacement may reach startup before the old process finishes closing. Any other copy finds the
            // lock taken when the icon is clicked again: it brings the open window forward, or takes over if that one closes.
            for (var attempt = 0; attempt < 100 && _dataLock is null; attempt++)
            {
                _dataLock = await DataDirectoryLock.AcquireAsync(AppDataPath.BasePath, TimeSpan.Zero);
                if (_dataLock is not null) break;
                if (!restarting && RunningInstance.Activate(AppDataPath.BasePath))
                {
                    Shutdown();
                    return;
                }
                await Task.Delay(100);
            }
            if (_dataLock is null)
            {
                ShowStartupFailure("UI:DataDirectoryInUse");
                return;
            }
            _instance = RunningInstance.Listen(AppDataPath.BasePath, () => Dispatcher.BeginInvoke(BringToFront));
            L.Initialize(UserDataService.Instance.LoadAppearance().Language);
            L.ApplyFlowDirection();
            var backups = Stopwatch.StartNew();
            RegistryService.Instance.Initialize();
            Views.SplashWindow.BackupsRead = backups.Elapsed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TypeInitializationException)
        {
            Debug.WriteLine(ex);
            ShowStartupFailure("UI:DataDirectoryUnavailable");
            return;
        }

        // A TweakHub killed during a latency measurement leaves its kernel trace running.
        if (Elevation.IsAdministrator) _ = Task.Run(LatencyTraceService.StopStale);

        if (arguments is ["--run-playbook", var playbookId, var fingerprint])
            (StartupPlaybookId, StartupPlaybookFingerprint) = (playbookId, fingerprint);
        else if (restarting && arguments is ["--run-playbook", var selectedId, var selectedFingerprint, var selection])
            (StartupPlaybookId, StartupPlaybookFingerprint, StartupPlaybookSelection) = (selectedId, selectedFingerprint, selection);
        else if (restarting && arguments is ["--run-playbook", var reviewedId, var reviewedFingerprint, var reviewedSelection, var restorePoint])
            (StartupPlaybookId, StartupPlaybookFingerprint, StartupPlaybookSelection, StartupPlaybookRestorePoint) =
                (reviewedId, reviewedFingerprint, reviewedSelection, restorePoint != NoRestorePointArgument);
        if (Environment.OSVersion.Version.Build < 22000)
        {
            MessageBox.Show(L.Get("UI:WindowsVersionMessage"), L.Get("UI:WindowsVersionTitle"), MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, L.MessageBoxOptions);
            Shutdown();
            return;
        }

        ThemeService.Instance.PropertyChanged += ThemeService_PropertyChanged;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(Window_Loaded));
        SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;
        SystemParameters.StaticPropertyChanged += SystemParameters_StaticPropertyChanged;
        ThemeManager.Current.ActualAccentColorChanged += SystemAccentColorChanged;
        DispatcherUnhandledException += App_DispatcherUnhandledException;
        base.OnStartup(e);
        // Feedback from the first moment: the main window takes a few seconds to read the tweaks and build.
        new Views.SplashWindow().Show();
    }

    /// <summary>Another copy was started: show this one, with the dialog that is open on top if there is one.</summary>
    private void BringToFront()
    {
        if (_exiting || MainWindow is not { IsLoaded: true } main) return;
        if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
        (Windows.OfType<Window>().LastOrDefault(window => window.IsVisible && window.IsEnabled) ?? main).Activate();
    }

    private void ShowStartupFailure(string message)
    {
        L.Initialize(null);
        MessageBox.Show(L.Get(message), "TweakHub", MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, L.MessageBoxOptions);
        Shutdown(-1);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exiting = true;
        LatencyTraceService.StopActive();
        // A copy started while this one closes must take over, not find it and leave.
        _instance?.Dispose();
        try
        {
            SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
            SystemParameters.StaticPropertyChanged -= SystemParameters_StaticPropertyChanged;
            ThemeManager.Current.ActualAccentColorChanged -= SystemAccentColorChanged;
            if (_dataLock is not null) ThemeService.Instance.PropertyChanged -= ThemeService_PropertyChanged;
        }
        catch
        {
            // Ignore unhook errors
        }
        try { base.OnExit(e); }
        finally
        {
            _dataLock?.Dispose();
        }
    }

    private void SystemEvents_UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        QueueSystemThemeRefresh();
    }

    private void SystemParameters_StaticPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast)) QueueSystemThemeRefresh();
    }

    // Read WPF's system colours after it processes the theme notification.
    private void QueueSystemThemeRefresh() =>
        Dispatcher.InvokeAsync(() =>
        {
            try { ThemeService.Instance.RefreshSystemThemeIfNeeded(); }
            catch { /* Keep the current palette if Windows cannot supply the new one. */ }
        }, DispatcherPriority.Background);

    private void ThemeService_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        foreach (Window window in Windows) ApplyWindows11Style(window);
    }

    private void SystemAccentColorChanged(ThemeManager sender, object args)
    {
        // Let WPF update the system accent shades before rebuilding our brushes.
        Dispatcher.InvokeAsync(() =>
        {
            if (ThemeService.Instance.UseSystemAccent) ThemeService.Instance.RefreshSystemThemeIfNeeded();
        }, DispatcherPriority.Background);
    }

    private static void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is Window window) ApplyWindows11Style(window);
    }

    private static void ApplyWindows11Style(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;

        var darkMode = ThemeService.Instance.IsDark ? 1 : 0;
        var roundedCorners = 2;
        var backdrop = !ThemeService.Instance.TransparencyEnabled || ThemeService.Instance.IsHighContrast ? 1 : window is MainWindow ? 2 : 3;
        DwmSetWindowAttribute(handle, 20, ref darkMode, sizeof(int));
        DwmSetWindowAttribute(handle, 33, ref roundedCorners, sizeof(int));
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
            DwmSetWindowAttribute(handle, 38, ref backdrop, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private void App_DispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        var logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TweakHub", "crash.log");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            File.AppendAllText(logPath, $"{DateTimeOffset.Now:O}{Environment.NewLine}{e.Exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }

        e.Handled = true;
        // Closing while a dialog is open can leave work that fails after Exit; the user is already leaving, so only log it.
        if (_exiting) return;
        MessageBox.Show(L.Format("UI:UnexpectedErrorMessage", e.Exception.Message, logPath), L.Get("UI:UnexpectedErrorTitle"),
            MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, L.MessageBoxOptions);
        Shutdown(-1);
    }

}

