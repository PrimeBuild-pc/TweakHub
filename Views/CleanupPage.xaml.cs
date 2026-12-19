using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

public partial class CleanupPage : Page
{
    private readonly CleanupService _service = new();
    private readonly Dictionary<CleanupCategory, CategoryRow> _rows;
    private Dictionary<CleanupCategory, CleanupPreview> _previews = [];
    private CleanupScope? _scope;
    private CancellationTokenSource? _scan;
    private DateTime? _analyzedAt;
    private bool _busy;

    public CleanupPage()
    {
        InitializeComponent();
        var preferred = UserDataService.Instance.LoadCleanupPreferences();
        _rows = CleanupService.Categories.ToDictionary(category => category,
            category => new CategoryRow(category) { Selected = preferred.Contains(category) });
        CategoryList.ItemsSource = _rows.Values;
    }

    internal async Task PreviewScriptAsync(string scriptId)
    {
        if (_busy) return;
        if (scriptId == "component-cleanup")
        {
            await RunComponentsAsync(clean: false);
            return;
        }

        foreach (var (category, row) in _rows)
            row.Selected = scriptId == "shader-cache-cleanup"
                ? category == CleanupCategory.ShaderCache
                : category is CleanupCategory.UserTemp or CleanupCategory.WindowsTemp or CleanupCategory.DeliveryOptimization;
        await ScanAsync();
    }

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    private async Task ScanAsync()
    {
        using var source = new CancellationTokenSource();
        _scan = source;
        SetBusy(true);
        var scope = CleanupScope.Current();
        _scope = scope;
        _previews = [];
        foreach (var row in _rows.Values) row.Clear();
        VolumeText.Text = string.Empty;
        StatusText.Text = L.Get("Cleanup:Scanning");
        try
        {
            var volume = await Task.Run(() => scope.FreeSpace(includeAllFixedVolumes: true), source.Token);
            ShowVolume(volume);
            var progress = new Progress<CleanupProgress>(update =>
            {
                if (ReferenceEquals(_scan, source) && !source.IsCancellationRequested)
                    ShowPreview(update.Category, update.Preview);
            });
            var previews = await _service.ScanAsync(scope, progress, source.Token);
            source.Token.ThrowIfCancellationRequested();
            _previews = previews;
            foreach (var (category, preview) in _previews) ShowPreview(category, preview);
            StatusText.Text = L.Get("Cleanup:Review");
        }
        catch (OperationCanceledException)
        {
            foreach (var row in _rows.Values) row.Clear();
            StatusText.Text = L.Get("Cleanup:ScanCanceled");
        }
        catch (Exception ex) { ShowError(ex); }
        finally
        {
            _scan = null;
            SetBusy(false);
        }
    }

    private async void Clean_Click(object sender, RoutedEventArgs e)
    {
        if (_scope is not { } scope) return;
        var selected = SelectedCandidates().ToArray();
        if (selected.Length == 0) return;
        SetBusy(true);
        try
        {
            var names = string.Join(Environment.NewLine, selected.Select(category => _rows[category].Title));
            if (!await AppDialog.ConfirmAsync(Window.GetWindow(this), L.Get("Cleanup:CleanSelected"),
                    L.Format("Cleanup:ConfirmClean", Environment.NewLine + Environment.NewLine, names),
                    L.Get("Cleanup:CleanSelected"), L.Get("UI:Cancel"),
                    DialogKind.Warning)) return;

            StatusText.Text = L.Get("Cleanup:Cleaning");
            var monitorAll = selected.Contains(CleanupCategory.DeliveryOptimization);
            var before = await Task.Run(() => scope.FreeSpace(monitorAll));
            foreach (var category in selected)
            {
                var result = await _service.CleanAsync(scope, category, _previews[category]);
                _rows[category].SetResult(Describe(result));
            }
            ShowVolume(await Task.Run(() => scope.FreeSpace(monitorAll)), before);
            StatusText.Text = L.Get("Cleanup:CleanFinished") + " " + L.Get("Cleanup:NoRestart");
            _previews = [];
        }
        catch (Exception ex)
        {
            _previews = [];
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
            if (before is not null) ShowVolume(await Task.Run(scope.FreeSpaceForComponents), before);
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

    private void Page_Unloaded(object sender, RoutedEventArgs e) => _scan?.Cancel();
    private void CancelScan_Click(object sender, RoutedEventArgs e)
    {
        CancelScanButton.IsEnabled = false;
        _scan?.Cancel();
    }

    private void Category_Changed(object sender, RoutedEventArgs e)
    {
        // Checked/Unchecked may be raised before the two-way binding has updated its source.
        _ = Dispatcher.InvokeAsync(UpdateCleanButton);
    }

    private IEnumerable<CleanupCategory> SelectedCandidates() => _previews.Where(pair =>
        pair.Value.CandidateCount > 0 && _rows[pair.Key].Selected).Select(pair => pair.Key);

    private void SetBusy(bool busy)
    {
        _busy = busy;
        ScanButton.IsEnabled = AnalyzeButton.IsEnabled = SavePreferencesButton.IsEnabled = CategoryList.IsEnabled = !busy;
        CancelScanButton.Visibility = _scan is not null ? Visibility.Visible : Visibility.Collapsed;
        CancelScanButton.IsEnabled = _scan is { IsCancellationRequested: false };
        ComponentsButton.IsEnabled = !busy && HasFreshAnalysis();
        UpdateCleanButton();
    }

    private bool HasFreshAnalysis() => _analyzedAt > DateTime.UtcNow.AddMinutes(-15);
    private void UpdateCleanButton() => CleanButton.IsEnabled = !_busy && SelectedCandidates().Any();

    private void ShowPreview(CleanupCategory category, CleanupPreview preview)
    {
        var estimate = preview.EstimatedBytes is long bytes ? Bytes(bytes) : L.Get("Cleanup:Unknown");
        var summary = L.Format("Cleanup:Preview", preview.CandidateCount, estimate);
        if (category == CleanupCategory.DeliveryOptimization && preview.Cache is not null)
            summary += " " + L.Get("Cleanup:CacheEstimate");
        _rows[category].SetPreview(string.Join(" ", new[] { summary, ExplainCounts(preview.Counts) }.Where(s => s.Length > 0)));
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

    private void ShowVolume(Dictionary<string, long> free, Dictionary<string, long>? before = null)
    {
        var rows = free.OrderBy(item => item.Key).Select(item =>
        {
            var available = L.Format("Cleanup:FreeSpace", item.Key, Bytes(item.Value));
            if (before is null || !before.TryGetValue(item.Key, out var previous)) return available;
            var delta = item.Value - previous;
            return available + " " + L.Format("Cleanup:SpaceChange", delta < 0 ? "−" + Bytes(-delta) : "+" + Bytes(delta));
        });
        VolumeText.Text = free.Count == 0 ? L.Get("Cleanup:NoFreeSpace") : string.Join(Environment.NewLine, rows);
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

    private sealed class CategoryRow(CleanupCategory category) : INotifyPropertyChanged
    {
        private bool _selected;
        public string Title { get; } = L.Get("Cleanup:" + category);
        public string Description { get; } = L.Get("Cleanup:" + category + "Hint");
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

        internal void SetPreview(string message)
        {
            Preview = message;
            PropertyChanged?.Invoke(this, new(nameof(Preview)));
        }

        internal void SetResult(string message)
        {
            Result = message;
            PropertyChanged?.Invoke(this, new(nameof(Result)));
        }

        internal void Clear()
        {
            SetPreview(string.Empty);
            SetResult(string.Empty);
        }
    }
}
