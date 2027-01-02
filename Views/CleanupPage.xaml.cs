using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

public partial class CleanupPage : Page
{
    // Windows rows keep the order of the service; everything else follows, largest first.
    private static readonly string[] Order = ["UserTemp", "WindowsTemp", "WindowsUpdate", "DeliveryOptimization", "RecycleBin", "WindowsOld"];

    private readonly CleanupService _service = new();
    private readonly List<Row> _rows = [];
    private IReadOnlyList<CleanupVolume> _volumes = [];
    private Dictionary<string, bool> _saved = [];
    private CleanupScope? _scope;
    private CancellationTokenSource? _scan;
    private CancellationTokenSource? _duplicates;
    private Task? _scanTask;
    private DateTime? _analyzedAt;
    private bool _busy;

    public CleanupPage()
    {
        InitializeComponent();
        // The page exists from Windows 11 on; earlier builds would only open the Settings home.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) RecommendationsButton.Visibility = Visibility.Collapsed;
    }

    private bool Working => _busy || _scan is not null || _duplicates is not null;

    internal async Task PreviewScriptAsync(string scriptId)
    {
        if (scriptId == "component-cleanup")
        {
            if (_busy) return;
            ComponentsExpander.IsExpanded = true;
            ComponentsExpander.BringIntoView();
            await RunComponentsAsync(clean: false);
            return;
        }

        await EnsureScanAsync();
        if (_busy) return;
        var shaders = scriptId == "shader-cache-cleanup";
        SelectOnly(shaders
            ? ["ShaderCache"]
            : [nameof(CleanupCategory.UserTemp), nameof(CleanupCategory.WindowsTemp), nameof(CleanupCategory.DeliveryOptimization)]);
        (shaders ? (FrameworkElement)ShaderCard : SummaryCard).BringIntoView();
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e) => await EnsureScanAsync();

    /// <summary>One scan when the page is first shown; coming back keeps the results.</summary>
    private Task EnsureScanAsync() => _scanTask ??= ScanAsync();

    private async void Rescan_Click(object sender, RoutedEventArgs e)
    {
        if (Working) return;
        ResultCard.Visibility = Visibility.Collapsed;
        await (_scanTask = ScanAsync());
    }

    private async Task ScanAsync()
    {
        using var source = new CancellationTokenSource();
        _scan = source;
        _rows.Clear();
        DuplicatesStatus.Text = string.Empty;
        _saved = CleanupSelection.Load(CleanupSelection.DefaultPath);
        ShowRows();
        var failed = false;
        try
        {
            _volumes = await Task.Run(CleanupService.ReadVolumes);
            var scope = CleanupScope.Current();
            _scope = scope;
            ShowSummary();
            var pending = new CleanupScanner(_service, scope).Scans().Select(scan => scan(source.Token)).ToArray();
            await foreach (var done in Task.WhenEach(pending))
            {
                try
                {
                    var items = await done;
                    _rows.AddRange(items.Select(NewRow));
                    ShowRows();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Debug.WriteLine(ex);
                    failed = true;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            failed = true;
        }
        finally
        {
            _scan = null;
            StatusText.Text = source.IsCancellationRequested ? L.Get("Cleanup:ScanCanceled")
                : failed ? L.Get("Cleanup:ScanFailed") : string.Empty;
            ShowRows();
        }
    }

    private async void Duplicates_Click(object sender, RoutedEventArgs e)
    {
        if (Working || _scope is not { } scope) return;
        using var source = new CancellationTokenSource();
        _duplicates = source;
        _rows.RemoveAll(row => row.IsDuplicate);
        DuplicatesStatus.Text = L.Get("Cleanup:FindingDuplicates");
        ShowRows();
        try
        {
            var items = await new CleanupScanner(_service, scope).DuplicatesAsync(source.Token);
            _rows.AddRange(items.Select(NewRow));
            DuplicatesStatus.Text = items.Count == 0 ? L.Get("Cleanup:NoDuplicates") : string.Empty;
        }
        catch (OperationCanceledException) { DuplicatesStatus.Text = L.Get("Cleanup:ScanCanceled"); }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            DuplicatesStatus.Text = L.Get("Cleanup:ScanFailed");
        }
        finally
        {
            _duplicates = null;
            ShowRows();
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _scan?.Cancel();
        _duplicates?.Cancel();
    }

    // ----- Display -----

    private Row NewRow(CleanupItem item) =>
        new(item, CleanupSelection.Initial(item, _saved), ShowSummary, Remember);

    private void Remember(Row row)
    {
        if (!CleanupSelection.Remembers(row.Item)) return;
        _saved[row.Item.Id] = row.Selected == true;
        CleanupSelection.Save(CleanupSelection.DefaultPath, _saved);
    }

    private void ShowRows()
    {
        var ordered = _rows.OrderBy(row => Array.IndexOf(Order, row.Item.Id) is var index and >= 0 ? index : Order.Length)
            .ThenByDescending(row => row.Item.Bytes).ToArray();
        ShowGroup(CleanupGroup.Safe, SafeList, SafeEmpty, null);
        ShowGroup(CleanupGroup.Games, GamesList, GamesEmpty, null);
        ShowGroup(CleanupGroup.Browsers, BrowserList, BrowserEmpty, BrowserSection);
        ShowGroup(CleanupGroup.Developer, DeveloperList, DeveloperEmpty, DeveloperSection);
        Sync(ReviewList, ordered.Where(row => row.Item.Group == CleanupGroup.Review));
        ShowSummary();

        void ShowGroup(CleanupGroup group, ItemsControl list, TextBlock empty, FrameworkElement? section)
        {
            var rows = ordered.Where(row => row.Item.Group == group).ToArray();
            Sync(list, rows.Where(row => !row.IsEmpty));
            var nothing = rows.Where(row => row.IsEmpty).Select(row => row.Title).ToArray();
            empty.Text = nothing.Length == 0 ? string.Empty : L.Format("Cleanup:NothingToClean", string.Join(", ", nothing));
            if (section is not null) section.Visibility = rows.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // Updated in place: a row given a new container keeps serving its old, detached one to screen readers.
    private static void Sync(ItemsControl list, IEnumerable<Row> ordered)
    {
        if (list.ItemsSource is not ObservableCollection<Row> shown) list.ItemsSource = shown = [];
        var rows = ordered.ToList();
        foreach (var gone in shown.Except(rows).ToArray()) shown.Remove(gone);
        // Sorting is stable as rows arrive, so the ones already shown never need to move.
        for (var index = 0; index < rows.Count; index++)
            if (!shown.Contains(rows[index])) shown.Insert(index, rows[index]);
    }

    /// <summary>Bars, sentence, button and enabled state: everything that follows the selection.</summary>
    private void ShowSummary()
    {
        var system = Path.GetPathRoot(_scope?.Windows) ?? @"C:\";
        var freeable = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var (drive, bytes) in _rows.SelectMany(row => row.Freeable(system)))
            freeable[drive] = freeable.GetValueOrDefault(drive) + bytes;

        DiskList.ItemsSource = _volumes.OrderBy(volume => volume.Name).Select(volume =>
        {
            var used = volume.Capacity - volume.Free;
            var freed = Math.Min(freeable.GetValueOrDefault(volume.Name), used);
            return new Disk(volume.Name,
                L.Format("Cleanup:DiskLine", Bytes(used), Bytes(freed), Bytes(volume.Free)),
                new(used - freed, GridUnitType.Star), new(freed, GridUnitType.Star), new(volume.Free, GridUnitType.Star));
        }).ToArray();

        var safe = _rows.Where(row => row.Item.Preselected && row.Item.Clean is not null).Sum(row => row.Item.Bytes ?? 0);
        HeadlineText.Text = _scan is not null ? L.Get("Cleanup:Scanning")
            : safe > 0 ? L.Format("Cleanup:FreeSentence", Bytes(safe)) : L.Get("Cleanup:NothingImportant");

        var chosen = _rows.Where(row => row.HasChoice).ToArray();
        CleanButton.Content = L.Format("Cleanup:CleanSelectedSize", Bytes(chosen.Sum(row => row.SelectedBytes)));
        CleanButton.IsEnabled = !Working && chosen.Length > 0;
        ShaderButton.IsEnabled = !Working && _rows.Any(row => row.Item.Id == "ShaderCache" && row.Enabled);
        RescanButton.IsEnabled = DuplicatesButton.IsEnabled = AnalyzeButton.IsEnabled = !Working;
        ComponentsButton.IsEnabled = !Working && HasFreshAnalysis();
        Groups.IsEnabled = !_busy;
        CancelButton.Visibility = _scan is not null || _duplicates is not null ? Visibility.Visible : Visibility.Collapsed;
        if (!_busy) Progress.Visibility = _scan is not null || _duplicates is not null ? Visibility.Visible : Visibility.Collapsed;
        Progress.IsIndeterminate = !_busy && Progress.Visibility == Visibility.Visible;
    }

    private void SelectOnly(string[] ids)
    {
        // A script's preview is not the user's preference: Choose does not remember it.
        foreach (var row in _rows) row.Choose(ids.Contains(row.Item.Id));
        ShowSummary();
    }

    // ----- Removal -----

    private async void Clean_Click(object sender, RoutedEventArgs e) =>
        await CleanAsync(_rows.Where(row => row.HasChoice).ToArray());

    private async void Shader_Click(object sender, RoutedEventArgs e) =>
        await CleanAsync(_rows.Where(row => row.Item.Id == "ShaderCache" && row.Enabled).ToArray());

    private async Task CleanAsync(Row[] rows)
    {
        if (Working || rows.Length == 0 || _scope is not { } scope) return;
        _busy = true;
        ShowSummary();
        try
        {
            // The Recycle Bin is emptied first, or files recycled in this same run would be lost for good.
            var jobs = rows.OrderByDescending(row => row.Item.Id == "RecycleBin")
                .Select(row => (Row: row, Entries: row.Chosen)).ToArray();
            if (!await ConfirmAsync(jobs)) return;

            ResultCard.Visibility = Visibility.Collapsed;
            Progress.IsIndeterminate = false;
            Progress.Visibility = Visibility.Visible;
            Progress.Maximum = jobs.Length;
            var before = await Task.Run(() => scope.FreeSpace(includeAllFixedVolumes: true));
            var results = new List<(Row Row, CleanupResult Result)>();
            foreach (var (row, entries) in jobs)
            {
                Progress.Value = results.Count;
                StatusText.Text = L.Format("Cleanup:CleaningItem", row.Title);
                try { results.Add((row, await row.Item.Clean!(entries))); }
                catch (Exception ex)
                {
                    Debug.WriteLine(ex);
                    results.Add((row, new(CleanupActionStatus.Failed, new() { Failed = 1 })));
                }
            }
            var after = await Task.Run(() => scope.FreeSpace(includeAllFixedVolumes: true));
            ResultText.Text = Describe(results, VolumeChanges(before, after));
            ResultCard.Visibility = Visibility.Visible;
            ResultCard.BringIntoView();
            _busy = false;
            await (_scanTask = ScanAsync());
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            StatusText.Text = L.Get("Cleanup:Unexpected");
        }
        finally
        {
            _busy = false;
            ShowSummary();
        }
    }

    private Task<bool> ConfirmAsync((Row Row, IReadOnlyList<CleanupEntry> Entries)[] jobs)
    {
        long Total(bool recycled) => jobs.Where(job => job.Row.Item.Recycles == recycled).Sum(job => job.Row.SelectedBytes);
        var message = L.Format("Cleanup:ConfirmSummary", Bytes(Total(false)), Bytes(Total(true)));
        var lines = jobs.SelectMany(job => new[]
        {
            $"{job.Row.Title} · {Bytes(job.Row.SelectedBytes)} · " +
            L.Get(job.Row.Item.Recycles ? "Cleanup:ToRecycleBin" : "Cleanup:Permanent")
        }.Concat(job.Entries.Select(entry => "    " + entry.Label.Replace("\n", " · ")))
            .Concat(job.Row.Item.Unlisted > 0 ? ["    " + L.Format("Cleanup:MoreFiles", job.Row.Item.Unlisted)] : []));

        var list = new ListBox { ItemsSource = lines.ToArray() };
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(list, true);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        AutomationProperties.SetName(list, L.Get("Cleanup:PreviewItems"));
        return AppDialog.ConfirmWithDetailsAsync(Window.GetWindow(this), L.Get("Cleanup:PreviewCleanup"),
            message, list, L.Get("Cleanup:CleanSelected"));
    }

    private static (string Drive, long Change)[] VolumeChanges(Dictionary<string, long> before, Dictionary<string, long> after) =>
        after.Where(volume => before.ContainsKey(volume.Key))
            .Select(volume => (volume.Key, volume.Value - before[volume.Key])).OrderBy(volume => volume.Key).ToArray();

    private static string Describe(IReadOnlyList<(Row Row, CleanupResult Result)> results, (string Drive, long Change)[] volumes)
    {
        var lines = new List<string> { L.Format("Cleanup:ResultFreed", Bytes(Math.Max(0, volumes.Sum(volume => volume.Change)))) };
        // One line per disk only says more than the total when there is more than one disk.
        if (volumes.Length > 1)
            lines.AddRange(volumes.Where(volume => Math.Abs(volume.Change) >= 1 << 20).Select(volume => L.Format(
                "Cleanup:VolumeChange", "\u200E" + volume.Drive, "\u200E" + (volume.Change < 0 ? "−" : "+") + Bytes(Math.Abs(volume.Change)))));
        var recycled = results.Where(item => item.Row.Item.Recycles).Sum(item => item.Result.Counts.Bytes);
        if (recycled > 0) lines.Add(L.Format("Cleanup:ResultRecycled", Bytes(recycled)));
        foreach (var (row, result) in results)
        {
            var reasons = result.Counts.Skipped
                .Select(item => L.Format("Cleanup:Reason", item.Value, L.Get("Cleanup:" + item.Key))).ToList();
            if (result.Counts.Failed > 0)
                reasons.Add(L.Format("Cleanup:Reason", result.Counts.Failed, L.Get("Cleanup:CouldNotRemove")));
            if (result.Detail is not null) reasons.Add(L.Get("Cleanup:" + result.Detail));
            if (reasons.Count > 0) lines.Add(L.Format("Cleanup:ResultSkipped", row.Title, string.Join(" · ", reasons)));
        }
        return string.Join(Environment.NewLine, lines);
    }

    // ----- Component store -----

    private async void Analyze_Click(object sender, RoutedEventArgs e) => await RunComponentsAsync(clean: false);

    private async void Components_Click(object sender, RoutedEventArgs e)
    {
        if (!HasFreshAnalysis())
        {
            ComponentStatus.Text = L.Get("Cleanup:AnalyzeAgain");
            ShowSummary();
            return;
        }
        await RunComponentsAsync(clean: true);
    }

    private async Task RunComponentsAsync(bool clean)
    {
        _busy = true;
        ShowSummary();
        try
        {
            if (clean && !await AppDialog.ConfirmAsync(Window.GetWindow(this), L.Get("Cleanup:CleanComponents"),
                    L.Get("Cleanup:ConfirmComponents"), L.Get("Cleanup:CleanComponents"), L.Get("UI:Cancel"), DialogKind.Warning))
                return;
            _analyzedAt = null;
            ComponentStatus.Text = L.Get("Cleanup:Servicing");
            ComponentOutput.Visibility = Visibility.Collapsed;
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
            if (clean) _volumes = await Task.Run(CleanupService.ReadVolumes);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            ComponentStatus.Text = L.Get("Cleanup:Unexpected");
        }
        finally
        {
            _busy = false;
            ShowSummary();
        }
    }

    private bool HasFreshAnalysis() => _analyzedAt > DateTime.UtcNow.AddMinutes(-15);

    // ----- Links -----

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is Row { Item.SettingsUri: { } uri }) OpenSettings(uri);
    }

    private void Recommendations_Click(object sender, RoutedEventArgs e) => OpenSettings("ms-settings:storagerecommendations");

    private void OpenSettings(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            StatusText.Text = L.Get("Cleanup:SettingsUnavailable");
        }
    }

    private void Tool_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main && main.ShowSection("tools") is ExternalToolsPage tools)
            tools.ShowTool((string)((Button)sender).Content);
    }

    // Left-to-right marks keep "1.5 GB" from turning into "GB 1.5" in right-to-left languages.
    internal static string Bytes(long bytes) => L.Culture.TextInfo.IsRightToLeft ? "\u200E" + Size(bytes) + "\u200E" : Size(bytes);

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("N1", L.Culture) + " GB",
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("N1", L.Culture) + " MB",
        >= 1L << 10 => (bytes / (double)(1L << 10)).ToString("N1", L.Culture) + " KB",
        _ => bytes.ToString("N0", L.Culture) + " B"
    };

    private sealed record Disk(string Name, string Summary, GridLength Used, GridLength Freeable, GridLength Free);

    private sealed class Row : INotifyPropertyChanged
    {
        private readonly Action _changed;
        private readonly Action<Row> _remember;
        private bool _selected;
        private string? _warning;

        internal Row(CleanupItem item, bool selected, Action changed, Action<Row> remember)
        {
            Item = item;
            _changed = changed;
            _remember = remember;
            _selected = selected;
            Entries = item.Entries.Select(entry => new EntryRow(this, entry)).ToArray();
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        internal CleanupItem Item { get; }
        internal bool IsDuplicate => Item.Id.StartsWith("duplicate:", StringComparison.Ordinal);
        internal bool IsEmpty => Item.Bytes == 0 && Item.Note is null && Item.SettingsUri is null;

        public string Title => Item.Name;
        public string Hint => Item.Hint;
        public string Note => _warning ?? Item.Note ?? string.Empty;
        public string Size => Item.Bytes is long bytes ? Bytes(bytes) : "—";
        public string AccessibleName => $"{Title}, {Size}";
        public bool Enabled => Item.Clean is not null;
        public bool HasSettings => Item.SettingsUri is not null;
        public bool HasEntries => Entries.Count > 0;
        public string ListHeader => L.Format("Cleanup:ShowFiles",
            Item.Unlisted > 0 ? $"{Entries.Count}+" : Entries.Count.ToString());
        public bool IsExpanded { get; set; }
        public IReadOnlyList<EntryRow> Entries { get; }

        /// <summary>Null when only some entries are chosen.</summary>
        public bool? Selected
        {
            get
            {
                if (!Item.PickEntries) return _selected;
                var chosen = Entries.Count(entry => entry.Selected);
                return chosen == 0 ? false : chosen == Entries.Count ? true : null;
            }
            set
            {
                if (!Enabled) return;
                Choose(value == true);
                _remember(this);
            }
        }

        internal void Choose(bool value)
        {
            if (!Enabled) return;
            if (Item.PickEntries)
            {
                // The first duplicate is the oldest: "all" means every other copy.
                for (var index = 0; index < Entries.Count; index++)
                    Entries[index].Set(value && !(IsDuplicate && index == 0));
            }
            else _selected = value;
            Refresh();
        }

        internal IReadOnlyList<CleanupEntry> Chosen =>
            Item.PickEntries ? Entries.Where(entry => entry.Selected).Select(entry => entry.Entry).ToArray() : Item.Entries;

        internal bool HasChoice => Enabled && Selected != false;

        internal long SelectedBytes => Item.PickEntries
            ? Entries.Where(entry => entry.Selected).Sum(entry => entry.Entry.Bytes)
            : _selected ? Item.Bytes ?? 0 : 0;

        /// <summary>Space the selection gives back, per drive. Recycled files free nothing yet.</summary>
        internal IEnumerable<(string Drive, long Bytes)> Freeable(string system)
        {
            if (!HasChoice || Item.Recycles) return [];
            if (Item.PickEntries)
                return Chosen.Select(entry => (Path.GetPathRoot(entry.Label) ?? system, entry.Bytes));
            return Item.Drives.Count == 0 ? [(system, SelectedBytes)] : Item.Drives.Select(drive => (drive.Key, drive.Value));
        }

        internal bool KeepsOne(EntryRow changed) =>
            IsDuplicate && Entries.All(entry => entry == changed || entry.Selected);

        internal void Warn(string? warning)
        {
            _warning = warning;
            PropertyChanged?.Invoke(this, new(nameof(Note)));
        }

        internal void Refresh()
        {
            PropertyChanged?.Invoke(this, new(nameof(Selected)));
            _changed();
        }
    }

    private sealed class EntryRow(Row owner, CleanupEntry entry) : INotifyPropertyChanged
    {
        private bool _selected;

        public event PropertyChangedEventHandler? PropertyChanged;

        internal CleanupEntry Entry => entry;
        public string Label => entry.Label;
        public string Size => Bytes(entry.Bytes);
        public bool CanPick => owner.Item.PickEntries;
        public bool Enabled => owner.Enabled;
        public Visibility PathVisibility => CanPick ? Visibility.Collapsed : Visibility.Visible;

        public bool Selected
        {
            get => _selected;
            set
            {
                if (value && owner.KeepsOne(this))
                {
                    owner.Warn(L.Get("Cleanup:KeepOneCopy"));
                    PropertyChanged?.Invoke(this, new(nameof(Selected)));
                    return;
                }
                owner.Warn(null);
                Set(value);
                owner.Refresh();
            }
        }

        internal void Set(bool value)
        {
            _selected = value;
            PropertyChanged?.Invoke(this, new(nameof(Selected)));
        }
    }
}
