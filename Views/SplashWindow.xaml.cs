using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Views;

/// <summary>
/// Shows the user that TweakHub is opening and what it reads, then opens the main window.
/// Only what the first page needs is read here; the other sections load when opened.
/// </summary>
public partial class SplashWindow : Window
{
    private sealed class Step(string label, Func<Task> load) : INotifyPropertyChanged
    {
        public string Label { get; } = label;
        public Func<Task> Load { get; } = load;
        public bool IsRunning { get; private set; } = true;
        public bool Failed { get; private set; }
        public string Icon => IsRunning ? string.Empty : Failed ? "" : "";
        public string Elapsed { get; private set; } = string.Empty;
        public event PropertyChangedEventHandler? PropertyChanged;

        public void Finish(bool failed, TimeSpan elapsed)
        {
            IsRunning = false;
            Failed = failed;
            Elapsed = failed ? L.Get("UI:SplashStepFailed") : L.Format("UI:SplashSeconds", elapsed.TotalSeconds.ToString("0.0", L.Culture));
            foreach (var name in new[] { nameof(IsRunning), nameof(Failed), nameof(Icon), nameof(Elapsed) })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    /// <summary>The tweak read started here; the Registry Tweaks page awaits it instead of reading twice.</summary>
    internal static Task? TweakLoad { get; set; }

    // A stuck read must not keep the app closed; the page keeps waiting for it behind its own overlay.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(45);

    public SplashWindow()
    {
        InitializeComponent();
        SubtitleText.Text = L.Get("UI:SplashSubtitle");
        ContentRendered += async (_, _) => await RunAsync();
    }

    private async Task RunAsync()
    {
        MainWindow? main = null;
        Step[] steps =
        [
            new(L.Get("UI:SplashTweaks"), () => TweakLoad = TweakService.Instance.LoadWithStatesAsync()),
            new(L.Get("UI:SplashInterface"), () =>
            {
                main = new MainWindow();
                return Task.CompletedTask;
            })
        ];
        StepsList.ItemsSource = steps;
        Progress.Maximum = steps.Length;

        var clock = Stopwatch.StartNew();
        var deadline = Task.Delay(Timeout);
        // In order: the window is built on this thread, after the read it shows.
        foreach (var step in steps)
        {
            StatusText.Text = L.Format("UI:SplashReading", step.Label);
            // Let the label and the ring render before a step that holds this thread.
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            var started = clock.Elapsed;
            var task = step.Load();
            if (await Task.WhenAny(task, deadline) == deadline) break;
            step.Finish(task.IsFaulted, clock.Elapsed - started);
            Progress.Value += 1;
        }

        main ??= new MainWindow();
        Application.Current.MainWindow = main;
        main.Show();
        Close();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
