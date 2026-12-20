using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

public partial class CleanupPage : Page
{
    private readonly CleanupService _service = new();
    private readonly Dictionary<CleanupCategory, CategoryRow> _rows;
    private readonly DispatcherTimer _volumeTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private Dictionary<string, long> _spaceChanges = [];
    private Dictionary<CleanupCategory, CleanupPreview> _previews = [];
    private CleanupScope? _scope;
    private CancellationTokenSource? _scan;
    private DateTime? _analyzedAt;
    private bool _busy;
    private bool _refreshingVolumes;

    public CleanupPage()
    {
        InitializeComponent();
        var preferred = UserDataService.Instance.LoadCleanupPreferences();
        _rows = CleanupService.Categories.ToDictionary(category => category,
            category => new CategoryRow(category) { Selected = preferred.Contains(category) });
        CategoryList.ItemsSource = _rows.Values;
        VolumeStatus.Text = L.Get("Cleanup:ReadingDisks");
        StatusText.Text = L.Get("Cleanup:Ready");
        _volumeTimer.Tick += async (_, _) => await RefreshVolumesAsync();
        UpdateSelection();
    }

    internal async Task PreviewScriptAsync(string scriptId)
    {
        if (_busy) return;
        if (scriptId == "component-cleanup")
        {
            ComponentsExpander.IsExpanded = true;
            ComponentsExpander.BringIntoView();
            await RunComponentsAsync(clean: false);
            return;
        }

        SelectCategories(scriptId == "shader-cache-cleanup"
            ? [CleanupCategory.ShaderCache]
            : [CleanupCategory.UserTemp, CleanupCategory.WindowsTemp, CleanupCategory.DeliveryOptimization]);
        await ScanAsync();
    }

    private async void Preset_Click(object sender, RoutedEventArgs e)
    {
        CleanupCategory[] categories = (((Button)sender).Tag as string) switch
        {
            "Temp" => CleanupService.Defaults,
            "Shaders" => [CleanupCategory.ShaderCache],
            "All" => CleanupService.Categories,
            _ => UserDataService.Instance.LoadCleanupPreferences().ToArray()
        };
        SelectCategories(categories);
        if (_previews.Count == 0) await ScanAsync();
    }

    private void SelectCategories(CleanupCategory[] categories)
    {
        foreach (var (category, row) in _rows)
            row.Selected = categories.Contains(category);
        UpdateSelection();
    }

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    private async Task ScanAsync()
    {
        if (_busy) return;
        using var source = new CancellationTokenSource();
        _scan = source;
        _previews = [];
        _spaceChanges.Clear();
        foreach (var row in _rows.Values) row.Clear();
        SetBusy(true);
        StatusText.Text = L.Format("Cleanup:ScanProgress", 0, _rows.Count);
        try
        {
            var scope = CleanupScope.Current();
            _scope = scope;
            var progress = new Progress<CleanupProgress>(update =>
            {
                if (ReferenceEquals(_scan, source) && !source.IsCancellationRequested)
                {
                    _previews[update.Category] = update.Preview;
                    ShowPreviews();
                    StatusText.Text = L.Format("Cleanup:ScanProgress", _previews.Count, _rows.Count);
                }
            });
            var previews = await _service.ScanAsync(scope, progress, source.Token);
            source.Token.ThrowIfCancellationRequested();
            _previews = previews;
            ShowPreviews();
            StatusText.Text = L.Get("Cleanup:Review");
        }
        catch (OperationCanceledException)
        {
            ClearPreviews();
            StatusText.Text = L.Get("Cleanup:ScanCanceled");
        }
        catch (Exception ex)
        {
            ClearPreviews();
            ShowError(ex);
        }
        finally
        {
            _scan = null;
            SetBusy(false);
        }
    }

    private async void Clean_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _scope is not { } scope) return;
        var selected = _previews.Where(pair => _rows[pair.Key].Selected).ToArray();
        var candidates = selected.Where(pair => pair.Value.CandidateCount > 0).ToArray();
        if (candidates.Length == 0) return;
        SetBusy(true);
        try
        {
            var snapshots = selected.Select(pair => pair.Value).ToArray();
            var summaries = selected.Where(pair => pair.Value.CandidateCount > 0 ||
                pair.Value.Counts.Skipped.ContainsKey(CleanupReason.Inaccessible)).Select(pair =>
            {
                var (category, preview) = pair;
                var size = preview.EstimatedBytes is long bytes ? Bytes(bytes) : L.Get("Cleanup:Unknown");
                var summary = $"{_rows[category].Title} · {L.Format("Cleanup:Candidates", preview.CandidateCount)} · {size}";
                if (preview.Counts.Skipped.TryGetValue(CleanupReason.Inaccessible, out var inaccessible))
                {
                    var reason = L.Format("Cleanup:Reason", inaccessible, L.Get("Cleanup:Inaccessible"));
                    summary += "\n" + L.Format("Cleanup:PreviewExcluded", reason);
                }
                return summary;
            });
            var message = string.Join("\n\n", L.Get("Cleanup:ConfirmClean"), SelectionSummary(snapshots),
                string.Join("\n", summaries), L.Get("Cleanup:EstimateHint"));
            if (snapshots.Any(preview => preview.Cache is not null))
                message += "\n" + L.Get("Cleanup:CacheEstimate");

            var items = new ListBox
            {
                ItemsSource = snapshots.SelectMany(preview => preview.Cache is { } cache
                    ? cache.Select(entry => entry.Id)
                    : preview.Roots.SelectMany(root => root.Files).Select(file => file.Path)).ToArray()
            };
            VirtualizingPanel.SetVirtualizationMode(items, VirtualizationMode.Recycling);
            ScrollViewer.SetCanContentScroll(items, true);
            ScrollViewer.SetHorizontalScrollBarVisibility(items, ScrollBarVisibility.Auto);
            AutomationProperties.SetName(items, L.Get("Cleanup:PreviewItems"));
            if (!await AppDialog.ConfirmWithDetailsAsync(Window.GetWindow(this), L.Get("Cleanup:PreviewCleanup"),
                    message, items, L.Get("Cleanup:CleanSelected"))) return;

            StatusText.Text = L.Get("Cleanup:Cleaning");
            ClearPreviews();
            var monitorAll = candidates.Any(pair => pair.Key == CleanupCategory.DeliveryOptimization);
            var before = await Task.Run(() => scope.FreeSpace(monitorAll));
            foreach (var (category, preview) in candidates)
            {
                var result = await _service.CleanAsync(scope, category, preview);
                _rows[category].SetResult(Describe(result));
            }
            ShowVolumes(await Task.Run(CleanupService.ReadVolumes), before);
            StatusText.Text = L.Get("Cleanup:CleanFinished") + " " + L.Get("Cleanup:NoRestart");
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally { SetBusy(false); }
    }

    private async void Analyze_Click(object sender, RoutedEventArgs e) => await RunComponentsAsync(clean: false);

    private async void Components_Click(object sender, RoutedEventArgs e)
    {
        if (!HasFreshAnalysis())
        {
            ComponentStatus.Text = L.Get("Cleanup:AnalyzeAgain");
            SetBusy(false);
            return;
        }
        await RunComponentsAsync(clean: true);
    }

    private async Task RunComponentsAsync(bool clean)
    {
        SetBusy(true);
        try
        {
            if (clean && !await AppDialog.ConfirmAsync(Window.GetWindow(this), L.Get("Cleanup:CleanComponents"),
                    L.Get("Cleanup:ConfirmComponents"), L.Get("Cleanup:CleanComponents"), L.Get("UI:Cancel"), DialogKind.Warning))
                return;
            if (clean) ClearPreviews();
            _analyzedAt = null;
            ComponentStatus.Text = L.Get("Cleanup:Servicing");
            ComponentOutput.Visibility = Visibility.Collapsed;
            var scope = CleanupScope.Current();
            var before = clean ? await Task.Run(scope.FreeSpaceForComponents) : null;
            var report = await _service.RunComponentsAsync(clean);
            ComponentOutput.Text = report.Output;
            ComponentOutput.Visibility = report.Output.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ComponentStatus.Text = L.Get("Cleanup:" + report.Status);
            if (report.Status == CleanupActionStatus.Completed && clean)
                ComponentStatus.Text += ". " + L.Get("Cleanup:NoRestart");
            if (report.Detail is not null)
                ComponentStatus.Text += ". " + L.Get("Cleanup:" + report.Detail);
            if (report.Status == CleanupActionStatus.Completed && (!clean || report.Detail is null))
            {
                if (!clean) _analyzedAt = DateTime.UtcNow;
                var summary = L.Format("Cleanup:AnalysisResult",
                    report.Recommended is bool recommended ? L.Get(recommended ? "UI:Yes" : "UI:No") : L.Get("Cleanup:Unknown"),
                    report.Packages?.ToString(L.Culture) ?? L.Get("Cleanup:Unknown"));
                ComponentStatus.Text = clean ? ComponentStatus.Text + " " + summary : summary;
            }
            if (before is not null) ShowVolumes(await Task.Run(CleanupService.ReadVolumes), before);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            ComponentStatus.Text = L.Get("Cleanup:Unexpected");
        }
        finally { SetBusy(false); }
    }

    private void Storage_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:storagerecommendations") { UseShellExecute = true }); }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            StatusText.Text = L.Get("Cleanup:SettingsUnavailable");
        }
    }

    private void SavePreferences_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            UserDataService.Instance.SaveCleanupPreferences(_rows.Where(pair => pair.Value.Selected).Select(pair => pair.Key));
            StatusText.Text = L.Get("Cleanup:PreferencesSaved");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        _volumeTimer.Start();
        await RefreshVolumesAsync();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        _volumeTimer.Stop();
        _scan?.Cancel();
    }
    private void CancelScan_Click(object sender, RoutedEventArgs e)
    {
        CancelScanButton.IsEnabled = false;
        _scan?.Cancel();
    }

    private void Category_Changed(object sender, RoutedEventArgs e)
    {
        // Checked/Unchecked may be raised before the two-way binding has updated its source.
        _ = Dispatcher.InvokeAsync(UpdateSelection);
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        ScanButton.IsEnabled = AnalyzeButton.IsEnabled = SavePreferencesButton.IsEnabled =
            PresetPanel.IsEnabled = CategoryList.IsEnabled = !busy;
        CancelScanButton.Visibility = _scan is not null ? Visibility.Visible : Visibility.Collapsed;
        CancelScanButton.IsEnabled = _scan is { IsCancellationRequested: false };
        ComponentsButton.IsEnabled = !busy && HasFreshAnalysis();
        UpdateSelection();
    }

    private bool HasFreshAnalysis() => _analyzedAt > DateTime.UtcNow.AddMinutes(-15);
    private void UpdateSelection()
    {
        var selected = _previews.Where(pair => _rows[pair.Key].Selected).Select(pair => pair.Value).ToArray();
        EstimateText.Text = SelectionSummary(selected, _scan is not null && _previews.Count < _rows.Count);
        CleanButton.IsEnabled = !_busy && selected.Any(preview => preview.CandidateCount > 0);
    }

    private static string SelectionSummary(CleanupPreview[] selected, bool scanInProgress = false)
    {
        var known = selected.Select(preview => preview.EstimatedBytes).OfType<long>().ToArray();
        var candidates = selected.Sum(preview => preview.CandidateCount);
        if (known.Length == 0)
            return candidates == 0
                ? L.Format("Cleanup:SelectionSize", "—")
                : L.Format("Cleanup:SelectionSummaryUnknown", candidates);

        var partial = scanInProgress || selected.Any(preview => preview.EstimatedBytes is null ||
            preview.Counts.Skipped.ContainsKey(CleanupReason.Inaccessible));
        return L.Format(partial ? "Cleanup:SelectionPartial" : "Cleanup:SelectionSummary", Bytes(known.Sum()), candidates);
    }

    private void ClearPreviews()
    {
        _previews = [];
        foreach (var row in _rows.Values) row.Clear();
        UpdateSelection();
    }

    private void ShowPreviews()
    {
        var maximum = _previews.Values.Max(preview => preview.EstimatedBytes) ?? 0;
        foreach (var (category, preview) in _previews)
        {
            var detail = ExplainCounts(preview.Counts);
            if (preview.Cache is not null)
                detail = (L.Get("Cleanup:CacheEstimate") + " " + detail).TrimEnd();
            _rows[category].SetPreview(preview, maximum, detail);
        }
        UpdateSelection();
    }

    private static string Describe(CleanupResult result)
    {
        var counts = result.Counts;
        var summary = L.Format("Cleanup:ExecutionResult", L.Get("Cleanup:" + result.Status), counts.Completed,
            counts.Skipped.Values.Sum(), counts.Failed);
        var detail = result.Detail is null ? string.Empty : L.Get("Cleanup:" + result.Detail);
        return string.Join(" ", new[] { summary, ExplainCounts(counts), detail }.Where(s => s.Length > 0));
    }

    private static string ExplainCounts(CleanupCounts counts)
    {
        var reasons = counts.Skipped.Select(item => L.Format("Cleanup:Reason", item.Value, L.Get("Cleanup:" + item.Key)));
        if (counts.Failed > 0) reasons = reasons.Append(L.Format("Cleanup:Reason", counts.Failed, L.Get("Cleanup:Unexpected")));
        return string.Join(" · ", reasons);
    }

    private async Task RefreshVolumesAsync()
    {
        if (_refreshingVolumes || (_busy && _scan is null)) return;
        _refreshingVolumes = true;
        try
        {
            var volumes = await Task.Run(CleanupService.ReadVolumes);
            if (IsLoaded && (!_busy || _scan is not null)) ShowVolumes(volumes);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            VolumeList.ItemsSource = null;
            VolumeStatus.Text = L.Get("Cleanup:NoFreeSpace");
        }
        finally { _refreshingVolumes = false; }
    }

    private void ShowVolumes(IReadOnlyList<CleanupVolume> volumes, Dictionary<string, long>? before = null)
    {
        if (before is not null)
            _spaceChanges = volumes.Where(volume => before.ContainsKey(volume.Name))
                .ToDictionary(volume => volume.Name, volume => volume.Free - before[volume.Name]);

        VolumeList.ItemsSource = volumes.OrderBy(volume => volume.Name).Select(volume =>
        {
            var used = volume.Capacity - volume.Free;
            var summary = L.Format("Cleanup:DiskUsage", Bytes(used), Bytes(volume.Free), Bytes(volume.Capacity));
            var change = _spaceChanges.TryGetValue(volume.Name, out var delta)
                ? L.Format("Cleanup:SpaceChange", (delta < 0 ? "−" : "+") + Bytes(Math.Abs(delta)))
                : string.Empty;
            return new VolumeRow(volume.Name, summary, change, 100.0 * used / volume.Capacity);
        }).ToArray();
        VolumeStatus.Text = volumes.Count == 0 ? L.Get("Cleanup:NoFreeSpace") : string.Empty;
    }

    private static string Bytes(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("N1", L.Culture) + " GiB",
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("N1", L.Culture) + " MiB",
        >= 1L << 10 => (bytes / (double)(1L << 10)).ToString("N1", L.Culture) + " KiB",
        _ => bytes.ToString("N0", L.Culture) + " B"
    };

    private void ShowError(Exception ex)
    {
        Debug.WriteLine(ex);
        StatusText.Text = L.Get("Cleanup:Unexpected");
    }

    private sealed record VolumeRow(string Name, string Summary, string Change, double UsedPercent);

    private sealed class CategoryRow(CleanupCategory category) : INotifyPropertyChanged
    {
        private bool _selected;
        public string Title { get; } = L.Get("Cleanup:" + category);
        public string Description { get; } = L.Get("Cleanup:" + category + "Hint");
        public string Size { get; private set; } = string.Empty;
        public string Count { get; private set; } = string.Empty;
        public bool HasEstimate { get; private set; }
        public double BarValue { get; private set; }
        public string Preview { get; private set; } = string.Empty;
        public string Result { get; private set; } = string.Empty;
        public bool Selected
        {
            get => _selected;
            set
            {
                if (_selected == value) return;
                _selected = value;
                PropertyChanged?.Invoke(this, new(nameof(Selected)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;

        internal void SetPreview(CleanupPreview? preview, long maximum, string details)
        {
            var estimate = preview?.EstimatedBytes;
            Size = preview is null ? string.Empty : estimate is long bytes ? Bytes(bytes) : "—";
            Count = preview is null ? string.Empty : L.Format("Cleanup:Candidates", preview.CandidateCount);
            HasEstimate = estimate.HasValue;
            BarValue = maximum > 0 ? 100.0 * estimate.GetValueOrDefault() / maximum : 0;
            Preview = details;
            PropertyChanged?.Invoke(this, new(null));
        }

        internal void SetResult(string message)
        {
            Result = message;
            PropertyChanged?.Invoke(this, new(nameof(Result)));
        }

        internal void Clear()
        {
            SetPreview(null, 0, string.Empty);
            SetResult(string.Empty);
        }
    }
}
