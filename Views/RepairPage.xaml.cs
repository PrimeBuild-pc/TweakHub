using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using System.Windows.Threading;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Views;

public partial class RepairPage : Page
{
    private readonly DispatcherTimer _timer = new() { Interval = PoolDiagnostics.Interval };
    private readonly Stopwatch _clock = new();
    private readonly List<PoolSample> _samples = [];
    private readonly ObservableCollection<TimelineRow> _rows = [];
    private PoolPhase _phase;
    private PoolAssessment? _previousAssessment;
    private DateTimeOffset _previousEnd;

    public RepairPage()
    {
        InitializeComponent();
        Timeline.ItemsSource = _rows;
        _timer.Tick += (_, _) => TakeSample();
        Loaded += (_, _) => RefreshOverview();
        Unloaded += (_, _) => Finish();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshOverview();

    private void RefreshOverview()
    {
        var (counters, error) = PoolDiagnostics.Read();
        Overview.Text = counters is { } reading
            ? L.Format("Repair:Snapshot", reading.NonpagedMiB, reading.PagedMiB, reading.AvailableMiB,
                reading.CommitMiB, reading.CommitLimitMiB, reading.CommitPercent)
            : L.Format("Repair:Unavailable", error);
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        _phase = PoolPhase.Baseline;
        _samples.Clear();
        _rows.Clear();
        Finding.Text = Evidence.Text = Previous.Text = "";
        StartButton.IsEnabled = false;
        NextButton.Visibility = MarkButton.Visibility = StopButton.Visibility = Timeline.Visibility = Visibility.Visible;
        _clock.Restart();
        _timer.Start();
        TakeSample();
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (!_timer.IsEnabled || !NextButton.IsEnabled || _phase == PoolPhase.Recovery) return;
        _phase = _phase == PoolPhase.Baseline ? PoolPhase.Workload : PoolPhase.Recovery;
        _timer.Stop();
        _timer.Start();
        TakeSample();
    }

    private void Mark_Click(object sender, RoutedEventArgs e)
    {
        if (!_timer.IsEnabled || _rows.Count >= 720) return;
        AddRow(new(ClockText(_clock.Elapsed), L.Get("Repair:Symptom"), "", "", "", ""));
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => Finish();

    private void TakeSample()
    {
        var elapsed = _clock.Elapsed;
        if (elapsed >= PoolDiagnostics.MaxDuration)
        {
            Finish();
            return;
        }

        var (counters, error) = PoolDiagnostics.Read();
        _samples.Add(new(elapsed, _phase, counters));
        var phase = PhaseLabel(_phase);
        AddRow(counters is { } reading
            ? new(ClockText(elapsed), phase, Number(reading.NonpagedMiB), Number(reading.PagedMiB), Number(reading.AvailableMiB), Number(reading.CommitPercent))
            : new(ClockText(elapsed), phase, L.Format("Repair:Unavailable", error), "–", "–", "–"));

        var elapsedInPhase = elapsed - _samples.First(sample => sample.Phase == _phase).Elapsed;
        var remaining = PoolDiagnostics.MinimumDuration(_phase) - elapsedInPhase;
        NextButton.Visibility = _phase == PoolPhase.Recovery ? Visibility.Collapsed : Visibility.Visible;
        NextButton.Content = L.Get(_phase == PoolPhase.Baseline ? "Repair:BeginLoad" : "Repair:BeginIdle");
        NextButton.IsEnabled = remaining <= TimeSpan.Zero;
        SessionStatus.Text = remaining > TimeSpan.Zero
            ? L.Format("Repair:Minimum", phase, Math.Ceiling(remaining.TotalSeconds))
            : phase;
    }

    private void Finish()
    {
        if (!_timer.IsEnabled) return;
        _timer.Stop();
        _clock.Stop();

        var assessment = PoolDiagnostics.Assess(_samples);
        Finding.Text = FindingText(assessment.Finding);
        var available = _samples.Count(sample => sample.Counters is not null);
        SessionStatus.Text = L.Format("Repair:Coverage", available, _samples.Count);
        Evidence.Text = assessment.BaselineMiB is { } baseline && assessment.RetainedMiB is { } retained
            ? L.Format("Repair:Evidence", baseline, retained)
            : "";

        if (assessment.Finding != PoolFinding.Incomplete)
        {
            Previous.Text = _previousAssessment is { } previous
                ? L.Format("Repair:Previous", _previousEnd.LocalDateTime, FindingText(previous.Finding), previous.RetainedMiB)
                : "";
            _previousAssessment = assessment;
            _previousEnd = DateTimeOffset.Now;
        }

        StartButton.IsEnabled = true;
        NextButton.Visibility = MarkButton.Visibility = StopButton.Visibility = Visibility.Collapsed;
    }

    private void AddRow(TimelineRow row)
    {
        _rows.Add(row);
        Timeline.ScrollIntoView(row);
    }

    private static string ClockText(TimeSpan value) => value.ToString(@"mm\:ss", L.Culture);

    private static string Number(double value) => value.ToString("N1", L.Culture);

    private static string PhaseLabel(PoolPhase phase) => L.Get($"Repair:{phase}");

    private static string FindingText(PoolFinding finding) => L.Get($"Repair:{finding}");

    private void Documentation_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            LinkError.Text = "";
        }
        catch (Win32Exception)
        {
            LinkError.Text = L.Format("Repair:LinkError", e.Uri.AbsoluteUri);
        }
    }

    private sealed record TimelineRow(string Time, string Phase, string Nonpaged, string Paged, string Available, string Commit);
}
