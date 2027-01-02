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
    private static readonly (RepairSymptom Symptom, string Glyph)[] Symptoms =
    [
        (RepairSymptom.Games, "\uE7FC"), (RepairSymptom.Crashes, "\uE7BA"), (RepairSymptom.Dropouts, "\uE88E"),
        (RepairSymptom.Slow, "\uE823"), (RepairSymptom.Broken, "\uE90F"), (RepairSymptom.Network, "\uE774"),
        (RepairSymptom.Update, "\uE895"), (RepairSymptom.Features, "\uE749"), (RepairSymptom.General, "\uE9D9")
    ];

    private readonly ObservableCollection<CheckRow> _checks = [];
    private RepairSymptom? _symptom;
    private CancellationTokenSource? _check;
    private RepairFinding[]? _findings;
    private bool _checkAfterAction;

    private void Diagnostics_Click(object sender, RoutedEventArgs e) =>
        new Dialogs.DiagnosticsWorkshopWindow(Window.GetWindow(this), initial: "Diagnostics").ShowDialog();

    private readonly DispatcherTimer _timer = new() { Interval = PoolDiagnostics.Interval };
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Stopwatch _clock = new();
    private readonly Stopwatch _deviceClock = new();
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
        SymptomCards.ItemsSource = Symptoms.Select(entry => new SymptomRow
        {
            Symptom = entry.Symptom,
            Glyph = entry.Glyph,
            Name = L.Get($"Repair:Symptom_{entry.Symptom}"),
            Hint = L.Get($"Repair:Symptom_{entry.Symptom}_Hint")
        }).ToArray();
        CheckList.ItemsSource = _checks;
        Timeline.ItemsSource = _rows;
        _timer.Tick += (_, _) => TakeSample();
        _clockTimer.Tick += (_, _) => ShowElapsed();
        ShowRecordings();
        Unloaded += (_, _) =>
        {
            _check?.Cancel();
            Finish();
            _deviceCapture?.Cancel();
        };
    }

    private async void Symptom_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not RepairSymptom symptom) return;
        _symptom = symptom;
        _findings = null;
        _checkAfterAction = false;
        SymptomTitle.Text = L.Get($"Repair:Symptom_{symptom}");
        Landing.Visibility = ResultCard.Visibility = FindingsCard.Visibility = ActionsCard.Visibility = Visibility.Collapsed;
        Flow.Visibility = Visibility.Visible;
        ShowRecordings();
        Scroller.ScrollToTop();
        BackButton.Focus();
        await RunCheckAsync();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        _check?.Cancel();
        _symptom = null;
        Flow.Visibility = Visibility.Collapsed;
        Landing.Visibility = Visibility.Visible;
        ShowRecordings();
        Scroller.ScrollToTop();
    }

    private void CancelCheck_Click(object sender, RoutedEventArgs e) => _check?.Cancel();

    private async void CheckAgain_Click(object sender, RoutedEventArgs e) => await RunCheckAsync();

    private async Task RunCheckAsync()
    {
        if (_symptom is not { } symptom) return;
        _check?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _check = cancellation;
        var checks = RepairRules.Checks(symptom);
        _checks.Clear();
        foreach (var check in checks) _checks.Add(new() { Check = check, Name = L.Get($"Repair:Check_{check}"), Glyph = "\uE823" });
        CheckProgress.Maximum = checks.Length;
        CheckProgress.Value = 0;
        CheckCard.Visibility = CheckProgress.Visibility = CheckList.Visibility = CancelCheckButton.Visibility = Visibility.Visible;
        RetryButton.Visibility = FindingsCard.Visibility = ActionsCard.Visibility = Visibility.Collapsed;
        CheckAgainButton.IsEnabled = false;
        ShowStep(_checkAfterAction ? Step4 : Step1);
        Announce(CheckStatus, L.Get("Repair:Checking"));

        try
        {
            var progress = new Progress<RepairCheck>(done =>
            {
                if (_check != cancellation) return;
                for (var i = 0; i < _checks.Count; i++)
                    if (_checks[i].Check == done) _checks[i] = new() { Check = done, Name = _checks[i].Name, Glyph = "\uE915" }; // neutral: read or not, the findings say which
                CheckProgress.Value++;
            });
            var facts = await RepairCollector.CollectAsync(checks, ((IProgress<RepairCheck>)progress).Report, cancellation.Token);
            if (_check == cancellation) ShowFindings(symptom, RepairRules.Evaluate(symptom, facts));
        }
        catch (OperationCanceledException)
        {
            if (_check != cancellation) return;
            CheckProgress.Visibility = CheckList.Visibility = CancelCheckButton.Visibility = Visibility.Collapsed;
            RetryButton.Visibility = Visibility.Visible;
            Announce(CheckStatus, L.Get("Repair:CheckCancelled"));
        }
        finally
        {
            if (_check == cancellation)
            {
                _check = null;
                CheckAgainButton.IsEnabled = true;
            }
        }
    }

    internal void ShowFindings(RepairSymptom symptom, RepairFinding[] findings)
    {
        CheckCard.Visibility = Visibility.Collapsed;
        if (_checkAfterAction && _findings is { } before)
        {
            var changes = RepairRules.Changes(before, findings).Select(change => L.Format("Repair:Change",
                L.Get($"Repair:Check_{change.Check}"), L.Get($"Repair:State_{change.Before}"), L.Get($"Repair:State_{change.After}"))).ToArray();
            Changes.Text = changes.Length == 0 ? L.Get("Repair:NoChanges") : string.Join(Environment.NewLine, changes);
        }
        _findings = findings;

        FindingList.ItemsSource = findings.OrderBy(finding => finding.State switch
        {
            FindingState.Confirmed => 0, FindingState.Suspected => 1, FindingState.NotChecked => 2, _ => 3
        }).Select(Row).ToArray();
        var issues = findings.Count(finding => finding.State is FindingState.Confirmed or FindingState.Suspected);
        var missed = findings.Count(finding => finding.State == FindingState.NotChecked);
        var summary = issues > 0 ? L.Format("Repair:SummaryIssues", issues) : L.Get("Repair:SummaryNone");
        if (missed > 0) summary += " " + L.Format("Repair:SummaryNotChecked", missed);
        FindingsCard.Visibility = Visibility.Visible;
        Announce(Summary, summary);

        ActionList.ItemsSource = RepairRules.Actions(symptom, findings).Select((action, index) => Row(action, index + 1)).ToArray();
        ActionsCard.Visibility = Visibility.Visible;
        ShowStep(_checkAfterAction ? Step4 : Step2);
    }

    private static FindingRow Row(RepairFinding finding)
    {
        var title = L.Get($"Repair:Check_{finding.Check}");
        return new()
        {
            // CheckIconStyle: "Passed" is a tick, "Failed" a warning badge, weight 3 a red one.
            Status = finding.State switch { FindingState.NoIssue => "Passed", FindingState.NotChecked => "", _ => "Failed" },
            Weight = finding.State == FindingState.Confirmed ? 3 : 1,
            Title = title,
            State = L.Get($"Repair:State_{finding.State}"),
            Explanation = L.Format($"Repair:Find_{finding.Key}", finding.Args),
            When = finding.Last is { } last ? L.Format("Repair:LastSeen", finding.Count, last.LocalDateTime) : "",
            Evidence = string.Join(Environment.NewLine, finding.Evidence),
            EvidenceName = $"{L.Get("Repair:Details")}: {title}",
            EvidenceVisibility = finding.Evidence.Length > 0 ? Visibility.Visible : Visibility.Collapsed
        };
    }

    private static ActionRow Row(RepairAction action, int number)
    {
        var script = action.Kind == RepairActionKind.Script;
        var key = action.Id.Replace('-', '_');
        var name = script ? L.Get($"Scripts:{key}_Name") : L.Get($"Repair:Act_{key}");
        var meta = new List<string>();
        if (script)
        {
            var (administrator, minutes, _) = BuiltInScripts.All[action.Id];
            meta.Add(L.Get(action.Supported ? "Repair:Supported" : "Repair:Attempt"));
            meta.Add(L.Get(administrator ? "Repair:Admin" : "Repair:NoAdmin"));
            if (action.Restart) meta.Add(L.Get("Repair:NeedsRestart"));
            meta.Add(L.Format("Repair:Duration", minutes));
            meta.Add(L.Get($"Repair:Undo_{action.Undo}"));
        }
        else
        {
            if (action.Supported) meta.Add(L.Get("Repair:Supported"));
            meta.Add(L.Get("Repair:Undo_NothingChanges"));
        }
        // Advice and restart have nothing to undo.
        if (action.Kind is RepairActionKind.Restart or RepairActionKind.Advice) meta.RemoveAt(meta.Count - 1);
        var button = action.Kind switch
        {
            RepairActionKind.Section => L.Get("Repair:Open"),
            RepairActionKind.Recording => L.Get("Repair:ShowRecording"),
            RepairActionKind.Script => L.Get("Repair:Run"),
            _ => ""
        };
        return new()
        {
            Action = action,
            Number = $"{number}.",
            Name = name,
            What = script ? L.Get($"Scripts:{key}_Description") : L.Get($"Repair:Act_{key}_What"),
            Meta = string.Join(" · ", meta),
            ButtonText = button,
            ButtonName = $"{button} {name}",
            ButtonVisibility = button.Length > 0 ? Visibility.Visible : Visibility.Collapsed
        };
    }

    private async void Action_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not RepairAction action) return;
        switch (action.Kind)
        {
            case RepairActionKind.Section when action.Id == "diagnostics":
                Diagnostics_Click(sender, e);
                break;
            case RepairActionKind.Section:
                (Window.GetWindow(this) as MainWindow)?.ShowSection(action.Id);
                break;
            case RepairActionKind.Recording:
                Recordings.IsExpanded = true;
                Recordings.UpdateLayout();
                (action.Id == "memory" ? MemoryRecorder : DeviceRecorder).BringIntoView();
                (action.Id == "memory" ? StartButton : DeviceStartButton).Focus();
                break;
            case RepairActionKind.Script:
                // Nothing may leave or restart this flow meanwhile: the result belongs to the symptom that started it.
                ActionsCard.IsEnabled = BackButton.IsEnabled = ResultCard.IsEnabled = false;
                // Disabling drops keyboard focus: give it back to this button, or to "Check again" after a run.
                var next = (UIElement)sender;
                try
                {
                    if (await AutomatedScriptsPage.RunBuiltInAsync(Window.GetWindow(this), action.Id) is not { } succeeded) return;
                    ShowActionResult(L.Get($"Scripts:{action.Id.Replace('-', '_')}_Name"), succeeded);
                    next = CheckAgainButton;
                }
                finally
                {
                    ActionsCard.IsEnabled = BackButton.IsEnabled = ResultCard.IsEnabled = true;
                    next.Focus();
                }
                break;
        }
    }

    internal void ShowActionResult(string name, bool succeeded)
    {
        _checkAfterAction = true;
        Changes.Text = "";
        ResultCard.Visibility = Visibility.Visible;
        ShowStep(Step4);
        Announce(ActionResult, L.Format(succeeded ? "Repair:AfterSuccess" : "Repair:AfterFailure", name));
        ResultCard.BringIntoView();
    }

    private void ShowStep(TextBlock current)
    {
        foreach (var step in new[] { Step1, Step2, Step3, Step4 })
            step.FontWeight = step == current ? FontWeights.Bold : FontWeights.Normal;
    }

    private static void Announce(TextBlock target, string text)
    {
        target.Text = text;
        System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(target)
            .RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    /// <summary>One expander for both recorders: everything on the landing page, only what helps inside a symptom.</summary>
    private void ShowRecordings()
    {
        var memory = _symptom is null or RepairSymptom.Games or RepairSymptom.Slow or RepairSymptom.General || _timer.IsEnabled;
        var device = _symptom is null or RepairSymptom.Games or RepairSymptom.Dropouts or RepairSymptom.General || _deviceCapture is not null;
        MemoryRecorder.Visibility = memory ? Visibility.Visible : Visibility.Collapsed;
        DeviceRecorder.Visibility = device ? Visibility.Visible : Visibility.Collapsed;
        Recordings.Visibility = memory || device ? Visibility.Visible : Visibility.Collapsed;
        Recordings.Header = L.Get(_symptom is null ? "Repair:Recordings" : "Repair:RecordingsHere");
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_deviceCapture is not null || _timer.IsEnabled) return;
        _phase = PoolPhase.Baseline;
        _samples.Clear();
        _rows.Clear();
        Finding.Text = Evidence.Text = PagedFinding.Text = Previous.Text = "";
        StartButton.IsEnabled = DeviceStartButton.IsEnabled = false;
        NextButton.Visibility = MarkButton.Visibility = StopButton.Visibility = Timeline.Visibility = Visibility.Visible;
        _clock.Restart();
        _timer.Start();
        _clockTimer.Start();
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

        NextButton.Visibility = _phase == PoolPhase.Recovery ? Visibility.Collapsed : Visibility.Visible;
        NextButton.Content = L.Get(_phase == PoolPhase.Baseline ? "Repair:BeginLoad" : "Repair:BeginIdle");
        ShowElapsed();
    }

    private TimeSpan PhaseRemaining() => PoolDiagnostics.MinimumDuration(_phase)
        - (_clock.Elapsed - _samples.First(sample => sample.Phase == _phase).Elapsed);

    private void ShowElapsed()
    {
        if (_timer.IsEnabled)
        {
            var remaining = PhaseRemaining();
            var waiting = remaining > TimeSpan.Zero;
            NextButton.IsEnabled = !waiting;
            SessionStatus.Text = waiting
                ? L.Format("Repair:Elapsed", PhaseLabel(_phase), ClockText(_clock.Elapsed), Math.Ceiling(remaining.TotalSeconds))
                : L.Format("Repair:ElapsedReady", PhaseLabel(_phase), ClockText(_clock.Elapsed));
            // The last phase has no "next": finishing becomes the main button once it is long enough.
            StopButton.Style = (Style)FindResource(_phase == PoolPhase.Recovery && !waiting ? "ModernButtonStyle" : "SecondaryButtonStyle");
            var current = _phase switch { PoolPhase.Baseline => MemoryStep1, PoolPhase.Workload => MemoryStep2, _ => MemoryStep3 };
            foreach (var step in new[] { MemoryStep1, MemoryStep2, MemoryStep3 })
                step.FontWeight = step == current ? FontWeights.Bold : FontWeights.Normal;
        }
        if (_deviceCapture is not null)
            DeviceElapsed.Text = L.Format("Repair:DeviceElapsed", ClockText(_deviceClock.Elapsed), ClockText(DeviceDiagnostics.Timeout));
    }

    private void Finish()
    {
        if (!_timer.IsEnabled) return;
        _timer.Stop();
        _clock.Stop();
        if (_deviceCapture is null) _clockTimer.Stop();
        foreach (var step in new[] { MemoryStep1, MemoryStep2, MemoryStep3 }) step.FontWeight = FontWeights.Normal;

        var assessment = PoolDiagnostics.Assess(_samples);
        Finding.Text = FindingText(assessment.Finding);
        var paged = PoolDiagnostics.Assess(_samples, paged: true);
        PagedFinding.Text = paged.RetainedMiB is { } pagedChange ? L.Format($"Repair:Paged{paged.Finding}", pagedChange) : "";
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
        ShowRecordings();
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
        DeviceMarkButton.Visibility = DeviceCancelButton.Visibility = Visibility.Visible;
        DeviceStartButton.Visibility = Visibility.Collapsed;
        DeviceStep2.FontWeight = FontWeights.Bold;
        _deviceClock.Restart();
        _clockTimer.Start();
        ShowElapsed();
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
            DeviceMarkButton.Visibility = DeviceCancelButton.Visibility = Visibility.Collapsed;
            DeviceStartButton.Visibility = Visibility.Visible;
            DeviceStep2.FontWeight = FontWeights.Normal;
            DeviceElapsed.Text = "";
            if (!_timer.IsEnabled) _clockTimer.Stop();
            ShowRecordings();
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
        DeviceTimeline.ItemsSource = DeviceDiagnostics.Timeline(capture, _deviceMarkers).Select(row => new CaptureRow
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

    // List rows are classes, not records or anonymous types: WPF reuses the automation peer of an equal item,
    // so a repeated result vanishes from screen readers. ToString is what they announce.
    private sealed class SymptomRow
    {
        public required RepairSymptom Symptom { get; init; }
        public required string Glyph { get; init; }
        public required string Name { get; init; }
        public required string Hint { get; init; }
        public override string ToString() => Name;
    }

    private sealed class CheckRow
    {
        public required RepairCheck Check { get; init; }
        public required string Name { get; init; }
        public required string Glyph { get; init; }
        public override string ToString() => Name;
    }

    private sealed class FindingRow
    {
        public required string Status { get; init; }
        public required int Weight { get; init; }
        public required string Title { get; init; }
        public required string State { get; init; }
        public required string Explanation { get; init; }
        public required string When { get; init; }
        public required string Evidence { get; init; }
        public required string EvidenceName { get; init; }
        public required Visibility EvidenceVisibility { get; init; }
        public override string ToString() => $"{Title}: {State}";
    }

    private sealed class ActionRow
    {
        public required RepairAction Action { get; init; }
        public required string Number { get; init; }
        public required string Name { get; init; }
        public required string What { get; init; }
        public required string Meta { get; init; }
        public required string ButtonText { get; init; }
        public required string ButtonName { get; init; }
        public required Visibility ButtonVisibility { get; init; }
        public override string ToString() => Name;
    }

    private sealed class CaptureRow
    {
        public required string Time { get; init; }
        public required string Text { get; init; }
        public override string ToString() => $"{Time} {Text}";
    }

    private sealed record TimelineRow(string Time, string Phase, string Nonpaged, string Paged, string Available, string Commit)
    {
        public override string ToString() => $"{Time} {Phase}: {Nonpaged}, {Paged}, {Available}, {Commit}";
    }
}
