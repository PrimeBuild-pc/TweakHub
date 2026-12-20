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
    private void Diagnostics_Click(object sender, RoutedEventArgs e) =>
        new Dialogs.DiagnosticsWorkshopWindow(Window.GetWindow(this), initial: "Diagnostics").ShowDialog();

    private readonly DispatcherTimer _timer = new() { Interval = PoolDiagnostics.Interval };
    private readonly Stopwatch _clock = new();
    private readonly List<PoolSample> _samples = [];
    private readonly ObservableCollection<TimelineRow> _rows = [];
    private readonly List<DateTimeOffset> _deviceMarkers = [];
    private CancellationTokenSource? _deviceCapture;
    private PoolPhase _phase;
    private PoolAssessment? _previousAssessment;
    private DateTimeOffset _previousEnd;

    public RepairPage()
    {
        InitializeComponent();
        Timeline.ItemsSource = _rows;
        _timer.Tick += (_, _) => TakeSample();
        Loaded += (_, _) => RefreshOverview();
        Unloaded += (_, _) =>
        {
            Finish();
            _deviceCapture?.Cancel();
        };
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
        if (_deviceCapture is not null || _timer.IsEnabled) return;
        _phase = PoolPhase.Baseline;
        _samples.Clear();
        _rows.Clear();
        Finding.Text = Evidence.Text = Previous.Text = "";
        StartButton.IsEnabled = DeviceStartButton.IsEnabled = false;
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

        StartButton.IsEnabled = DeviceStartButton.IsEnabled = true;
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

    private async void DeviceStart_Click(object sender, RoutedEventArgs e)
    {
        if (_timer.IsEnabled || _deviceCapture is not null) return;
        var started = DateTimeOffset.UtcNow;
        using var cancellation = new CancellationTokenSource();
        _deviceCapture = cancellation;
        _deviceMarkers.Clear();
        StartButton.IsEnabled = DeviceStartButton.IsEnabled = false;
        DeviceMarkButton.IsEnabled = DeviceCancelButton.IsEnabled = true;
        DeviceTimeline.ItemsSource = null;
        DeviceTimeline.Visibility = Visibility.Collapsed;
        DeviceStatus.Text = L.Get("Repair:DeviceCapturing");

        try
        {
            var capture = await DeviceDiagnostics.CaptureAsync(cancellation.Token);
            if (cancellation.IsCancellationRequested)
                DeviceStatus.Text = L.Get("Repair:DeviceCancelled");
            else if (capture is null)
                DeviceStatus.Text = L.Get("Repair:DeviceFailed");
            else
                ShowDeviceCapture(capture, started);
        }
        catch (System.Text.Json.JsonException)
        {
            DeviceStatus.Text = L.Get("Repair:DeviceFailed");
        }
        finally
        {
            _deviceCapture = null;
            StartButton.IsEnabled = DeviceStartButton.IsEnabled = true;
            DeviceMarkButton.IsEnabled = DeviceCancelButton.IsEnabled = false;
        }
    }

    private void DeviceMark_Click(object sender, RoutedEventArgs e)
    {
        if (_deviceCapture is not { IsCancellationRequested: false } || _deviceMarkers.Count >= 30) return;
        _deviceMarkers.Add(DateTimeOffset.Now);
        DeviceStatus.Text = L.Format("Repair:DeviceMarked", _deviceMarkers.Count);
    }

    private void DeviceCancel_Click(object sender, RoutedEventArgs e) => _deviceCapture?.Cancel();

    private void ShowDeviceCapture(DeviceDiagnosticCapture capture, DateTimeOffset started)
    {
        var eventCoverage = capture.EventsReadable
            ? L.Format(capture.EventsTruncated ? "Repair:DeviceEventLimit" : "Repair:DeviceEventCount", capture.Events.Length)
            : L.Get("Repair:DeviceEventUnavailable");
        DeviceStatus.Text = L.Format("Repair:DeviceCoverage", capture.Samples.Length, DeviceDiagnostics.SampleCount, eventCoverage);
        DeviceTimeline.ItemsSource = DeviceDiagnostics.Timeline(capture, _deviceMarkers).Select(row => new
        {
            Time = (row.Time < started ? TimeSpan.Zero : row.Time - started).ToString(@"mm\:ss\.fff", L.Culture),
            Text = row.Interrupts is { } sample
                ? L.Format("Repair:DeviceCounters", sample.Cpu, sample.Dpc, sample.Isr, sample.Interrupts, sample.Queued)
                : row.Event is { } entry
                    ? L.Format("Repair:DeviceEvent", entry.Provider, entry.Id)
                    : L.Get("Repair:Symptom")
        }).ToList();
        DeviceTimeline.Visibility = Visibility.Visible;
    }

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
