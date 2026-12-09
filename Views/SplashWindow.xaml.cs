using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Views;

/// <summary>
/// Shows the user that TweakHub is opening and what it reads, step by step, then opens the main window.
/// Only what the first page needs is read here; the other sections load when opened.
/// </summary>
public partial class SplashWindow : Window
{
    private sealed class Step(string label) : INotifyPropertyChanged
    {
        public string Label { get; } = label;
        public string Detail { get; private set; } = string.Empty;
        public bool IsPending { get; private set; } = true;
        public bool IsRunning { get; private set; }
        public bool Failed { get; private set; }
        public string Icon => IsPending || IsRunning ? string.Empty : Failed ? "" : "";
        public string Elapsed { get; private set; } = string.Empty;
        public event PropertyChangedEventHandler? PropertyChanged;

        public void Start()
        {
            IsPending = false;
            IsRunning = true;
            Changed(nameof(IsPending), nameof(IsRunning));
        }

        public void SetDetail(string detail)
        {
            Detail = detail;
            Changed(nameof(Detail));
        }

        public void Finish(bool failed, TimeSpan elapsed)
        {
            IsPending = IsRunning = false;
            Failed = failed;
            Elapsed = failed ? L.Get("UI:SplashStepFailed") : L.Format("UI:SplashSeconds", elapsed.TotalSeconds.ToString("0.0", L.Culture));
            Changed(nameof(IsPending), nameof(IsRunning), nameof(Failed), nameof(Icon), nameof(Elapsed));
        }

        private void Changed(params string[] names)
        {
            foreach (var name in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    /// <summary>The tweak read started here; the Registry Tweaks page awaits it instead of reading twice.</summary>
    internal static Task? TweakLoad { get; set; }

    /// <summary>How long App.OnStartup took to read the registry backups, shown as a finished step.</summary>
    internal static TimeSpan BackupsRead { get; set; }

    // A stuck read must not keep the app closed; the page reads again whatever did not finish.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(45);

    private readonly TaskCompletionSource _tweaks = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public SplashWindow()
    {
        InitializeComponent();
        SubtitleText.Text = L.Get("UI:SplashSubtitle");
        TweakLoad = _tweaks.Task;
        ContentRendered += async (_, _) => await RunAsync();
    }

    private async Task RunAsync()
    {
        var tweakService = TweakService.Instance;
        PowerTweakStates? power = null;
        HashSet<string>? stopped = null;
        IReadOnlyList<NetworkAdapter>? adapters = null;
        var registryBase = 0.0;

        // Already done by App.OnStartup before this window could open.
        var startup = new Step(L.Get("UI:SplashStartup"));
        var backups = new Step(L.Get("UI:SplashBackups"));
        var steps = new List<(Step Step, Func<Step, Task> Load)>
        {
            (new Step(L.Get("UI:SplashCatalog")), step =>
            {
                if (tweakService.TweakCategories.Count == 0) tweakService.LoadTweaks();
                step.SetDetail(L.Format("UI:SplashCatalogDetail",
                    tweakService.TweakCategories.Sum(category => category.Tweaks.Count), tweakService.TweakCategories.Count));
                return Task.CompletedTask;
            }),
            (new Step(L.Get("UI:SplashPower")), async _ => power = await TweakService.ReadPowerStatesAsync()),
            (new Step(L.Get("UI:SplashServices")), async _ => stopped = await TweakService.ReadStoppedServicesAsync()),
            (new Step(L.Get("UI:SplashNetwork")), async step =>
            {
                adapters = await TweakService.ReadAdaptersAsync();
                step.SetDetail(L.Format("UI:SplashNetworkDetail", adapters.Count));
            }),
            (new Step(L.Get("UI:SplashTweaks")), step =>
            {
                var progress = new Progress<(int Done, int Total)>(value =>
                {
                    step.SetDetail($"· {value.Done}/{value.Total}");
                    if (value.Total > 0) Progress.Value = registryBase + (double)value.Done / value.Total;
                });
                // The tweaks are not shown yet, so their states can be set off the UI thread while the count moves.
                return Task.Run(() => tweakService.ApplyStates(power!, stopped!, adapters!, progress));
            })
        };
        // The registry step is the last read, after the two finished steps and the reads before it.
        registryBase = 2 + steps.Count - 1;
        var ui = new Step(L.Get("UI:SplashInterface"));
        StepsList.ItemsSource = new[] { startup, backups }.Concat(steps.Select(item => item.Step)).Append(ui).ToArray();
        Progress.Maximum = steps.Count + 3;

        var processStart = Process.GetCurrentProcess().StartTime;
        var sinceStart = DateTime.Now - processStart;
        startup.Finish(false, sinceStart - BackupsRead);
        backups.SetDetail(L.Format("UI:SplashBackupsDetail", RegistryService.Instance.BackupCount));
        backups.Finish(false, BackupsRead);
        Progress.Value = 2;

        var deadline = Task.Delay(Timeout);
        var position = 2;
        Exception? failure = null;
        foreach (var (step, load) in steps)
        {
            // After a failed or stuck read the page reads everything again; the remaining reads are skipped.
            if (failure is not null)
            {
                step.Finish(true, TimeSpan.Zero);
                continue;
            }
            var task = await RunStepAsync(step, load, deadline);
            if (task is null) failure = new TimeoutException();
            else if (task.IsFaulted) failure = task.Exception!.GetBaseException();
            Progress.Value = ++position;
        }
        if (failure is null) _tweaks.TrySetResult();
        else _tweaks.TrySetException(failure);

        ui.Start();
        StatusText.Text = L.Format("UI:SplashReading", ui.Label);
        await Dispatcher.Yield(DispatcherPriority.Background);
        var build = Stopwatch.StartNew();
        var main = new MainWindow();
        ui.Finish(false, build.Elapsed);
        Progress.Value = Progress.Maximum;
        Application.Current.MainWindow = main;
        main.Show();
        Close();
    }

    /// <summary>Runs one step and shows its result; null when the startup deadline passed first.</summary>
    private async Task<Task?> RunStepAsync(Step step, Func<Step, Task> load, Task deadline)
    {
        step.Start();
        StatusText.Text = L.Format("UI:SplashReading", step.Label);
        // Let the label and the ring render before a step that holds this thread.
        await Dispatcher.Yield(DispatcherPriority.Background);
        var clock = Stopwatch.StartNew();
        Task task;
        try { task = load(step); }
        catch (Exception ex) { task = Task.FromException(ex); }
        if (await Task.WhenAny(task, deadline) == deadline)
        {
            step.Finish(true, clock.Elapsed);
            return null;
        }
        step.Finish(task.IsFaulted, clock.Elapsed);
        return task;
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
