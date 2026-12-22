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
    private const string RestartArgument = "--restart";
    private FileStream? _dataLock;
    private bool _exiting;

    /// <summary>Playbook to run once the elevated restart has opened the main window.</summary>
    public static string? StartupPlaybookId { get; set; }

    /// <summary>Fingerprint of the playbook the user confirmed before the restart; a different one is confirmed again.</summary>
    public static string? StartupPlaybookFingerprint { get; set; }
    internal static string? StartupPlaybookSelection { get; set; }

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
        var restarting = e.Args is [RestartArgument, ..];
        var arguments = restarting ? e.Args[1..] : e.Args;
        try
        {
            // A launched replacement may reach startup before the old process finishes closing.
            _dataLock = await DataDirectoryLock.AcquireAsync(AppDataPath.BasePath,
                restarting ? TimeSpan.FromSeconds(10) : TimeSpan.Zero);
            if (_dataLock is null)
            {
                // Clicking the icon again while TweakHub opens (slow first start) or sits behind other windows.
                if (!restarting && await ActivateRunningInstanceAsync())
                {
                    Shutdown();
                    return;
                }
                ShowStartupFailure("UI:DataDirectoryInUse");
                return;
            }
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

        if (arguments is ["--run-playbook", var playbookId, var fingerprint])
            (StartupPlaybookId, StartupPlaybookFingerprint) = (playbookId, fingerprint);
        else if (restarting && arguments is ["--run-playbook", var selectedId, var selectedFingerprint, var selection])
            (StartupPlaybookId, StartupPlaybookFingerprint, StartupPlaybookSelection) = (selectedId, selectedFingerprint, selection);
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

    /// <summary>Brings the TweakHub that holds the data folder to the front; true when one is running.</summary>
    // shortcut: matches by process name, not data folder; two TweakHub copies with different folders open at once may raise the other one.
    private static async Task<bool> ActivateRunningInstanceAsync()
    {
        // A first start on a slow PC can take seconds before the other instance has a window to raise.
        for (var attempt = 0; attempt < 50; attempt++)
        {
            foreach (var other in Process.GetProcessesByName(Process.GetCurrentProcess().ProcessName))
                using (other)
                {
                    var window = other.Id == Environment.ProcessId ? IntPtr.Zero : other.MainWindowHandle;
                    if (window == IntPtr.Zero) continue;
                    if (IsIconic(window)) ShowWindow(window, 9 /* SW_RESTORE */);
                    SetForegroundWindow(window);
                    return true;
                }
            await Task.Delay(200);
        }
        return false;
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);

    private void ShowStartupFailure(string message)
    {
        L.Initialize(null);
        MessageBox.Show(L.Get(message), "TweakHub", MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, L.MessageBoxOptions);
        Shutdown(-1);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exiting = true;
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
        finally { _dataLock?.Dispose(); }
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

