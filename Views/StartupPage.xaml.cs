using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

/// <summary>Autoruns-style view of everything that starts with Windows: disable, delete with backup, restore.</summary>
public partial class StartupPage : Page
{
    private sealed record EntryDetail(string Label, string Value);

    private static readonly string[] Categories = ["All", "Logon", "Tasks", "ElevatedTasks", "Services", "Drivers", "Explorer", "Hijacks", "Wmi"];
    private SystemTriage? _triage;

    public StartupPage()
    {
        InitializeComponent();
        RenderCategories();
        RenderBackups();
        GamingRestoreButton.IsEnabled = GamingProfileService.Instance.HasChanges;
        Loaded += async (_, _) => { if (_triage is null && ScanButton.IsEnabled) await ScanAsync(elevated: false); };
    }

    private void StartupComparison_Click(object sender, RoutedEventArgs e) =>
        new StartupComparisonWindow(Window.GetWindow(this), _triage?.Elevated ?? false).ShowDialog();

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync(elevated: false);

    private async void ElevatedScan_Click(object sender, RoutedEventArgs e) => await ScanAsync(elevated: true);

    private async Task ScanAsync(bool elevated)
    {
        ScanButton.IsEnabled = ElevatedScanButton.IsEnabled = ExportButton.IsEnabled = false;
        Loading.Show(L.Get("Security:SystemScanning"));
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
            _triage = await Task.Run(() => SystemTriageService.Instance.CollectAsync(elevated, startupOnly: true));
            StatusText.Text = L.Format(_triage.Elevated ? "Security:SystemScannedElevated" : "Security:StartupScannedPartial",
                DateTime.Now.ToString("t", L.Culture));
            RenderCategories();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            ErrorText.Text = L.Format("Security:SystemScanFailed", ex.Message);
            ErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            Loading.Hide();
            ScanButton.IsEnabled = ElevatedScanButton.IsEnabled = true;
            ExportButton.IsEnabled = _triage != null;
        }
    }

    // Only the counts change: rebuilding the items would fire SelectionChanged and refilter the list each time.
    private void RenderCategories()
    {
        if (CategoryBox.Items.Count == 0)
        {
            foreach (var category in Categories) CategoryBox.Items.Add(new ComboBoxItem { Tag = category });
            CategoryBox.SelectedIndex = 0;
        }
        foreach (ComboBoxItem item in CategoryBox.Items)
        {
            var category = (string)item.Tag;
            var count = _triage?.Startup.Count(entry => InCategory(entry, category));
            var text = L.Get($"Security:StartupCategory{category}");
            item.Content = count is null ? text : $"{text} ({count})";
        }
    }

    private static bool InCategory(StartupEntry entry, string category) => category switch
    {
        "All" => true,
        "ElevatedTasks" => entry.IsElevatedTask,
        _ => entry.Category == category
    };

    private void Filter_Changed(object sender, RoutedEventArgs e) => ApplyFilter();

    private void StartupGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EntryDetails is null) return;
        if (StartupGrid.SelectedItem is not StartupEntry entry)
        {
            EntryDetails.ItemsSource = null;
            return;
        }

        (string Key, string Value)[] details =
        [
            ("ColumnSigner", entry.TrustText),
            ("ColumnTrigger", entry.TriggerText),
            ("ColumnUser", entry.User),
            ("ColumnTaskAuthor", entry.Author),
            ("ColumnLastRun", entry.LastRunText),
            ("ColumnNextRun", entry.NextRunText),
            ("ColumnImage", entry.Path),
            ("ColumnCommand", entry.Command),
            ("ColumnLocation", entry.Location),
            ("ColumnFileDate", entry.FileDateText)
        ];
        EntryDetails.ItemsSource = details.Where(detail => !string.IsNullOrWhiteSpace(detail.Value))
            .Select(detail => new EntryDetail(L.Get($"Security:{detail.Key}"), detail.Value));
    }

    /// <summary>Shows only the entries that mention the text.</summary>
    internal void Find(string text) => SearchBox.Text = text;

    private void ApplyFilter()
    {
        if (_triage is null || StartupGrid is null) return;
        var category = (CategoryBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "All";
        var query = SearchBox.Text.Trim();
        StartupGrid.ItemsSource = _triage.Startup
            .Where(entry => InCategory(entry, category))
            .Where(entry => HideMicrosoft.IsChecked != true || !entry.IsMicrosoft)
            .Where(entry => UnsignedOnly.IsChecked != true || entry.Trust is TrustState.Unsigned or TrustState.ScriptHost)
            .Where(entry => MissingOnly.IsChecked != true || entry.IsMissing)
            .Where(entry => query.Length == 0 || new[] { entry.Name, entry.Command, entry.Location, entry.Signer, entry.Path, entry.Trigger, entry.User, entry.Author }
                .Any(field => field.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(entry => Array.IndexOf(Categories, entry.Category))
            .ThenBy(entry => entry.IsMissing || entry.Trust is TrustState.Unsigned or TrustState.ScriptHost ? 0 : 1)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void RenderBackups()
    {
        var backups = SystemTriageService.LoadBackups();
        BackupsGrid.ItemsSource = backups;
        BackupsExpander.Header = L.Format("Security:StartupBackupsTitle", backups.Count);
        System.Windows.Automation.AutomationProperties.SetName(BackupsExpander, (string)BackupsExpander.Header);
    }

    /// <summary>Updates one row in place, keeping the scroll position; an entry from before a rescan is left alone.</summary>
    private void Replace(StartupEntry old, StartupEntry? updated)
    {
        if (_triage is null) return;
        var startup = _triage.Startup.ToList();
        var index = startup.FindIndex(item => ReferenceEquals(item, old));
        if (index < 0) return;
        if (updated is null) startup.RemoveAt(index); else startup[index] = updated;
        _triage = _triage with { Startup = startup };
        if (StartupGrid.ItemsSource is List<StartupEntry> rows && rows.FindIndex(item => ReferenceEquals(item, old)) is var row and >= 0)
        {
            var wasSelected = ReferenceEquals(StartupGrid.SelectedItem, old);
            if (updated is null) rows.RemoveAt(row); else rows[row] = updated;
            StartupGrid.Items.Refresh();
            if (wasSelected) StartupGrid.SelectedItem = updated;
        }
        RenderCategories();
    }

    private async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: StartupEntry entry } button) return;
        button.IsEnabled = false;
        try
        {
            var result = await SystemTriageService.Instance.SetStartupEnabledAsync(entry, !entry.Enabled);
            if (!result.Success)
            {
                await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Security:StartupToggleFailedTitle"),
                    string.IsNullOrWhiteSpace(result.Error) ? result.ExitCode.ToString(L.Culture) : result.Error.Trim());
                return;
            }
            // Update in place: a full rescan takes several seconds.
            Replace(entry, entry with { Enabled = !entry.Enabled });
        }
        finally { button.IsEnabled = true; }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: StartupEntry { CanDelete: true } entry } button) return;
        var owner = Window.GetWindow(this);
        var message = L.Format(entry.Kind switch
        {
            "Service" => "Security:StartupDeleteServiceConfirm",
            "Task" => "Security:StartupDeleteTaskConfirm",
            _ => "Security:StartupDeleteConfirm"
        }, entry.Name);
        if (entry.StoresPassword) message += "\n\n" + L.Get("Security:StartupDeleteTaskPassword");
        if (!await AppDialog.ConfirmAsync(owner, L.Get("Security:StartupDeleteTitle"), message,
                L.Get("Security:StartupDelete"), L.Get("UI:Cancel"), DialogKind.Warning))
            return;
        button.IsEnabled = false;
        try
        {
            await SystemTriageService.Instance.DeleteAsync(entry);
            Replace(entry, null);
            RenderBackups();
            StatusText.Text = L.Format("Security:StartupDeleted", entry.Name);
        }
        catch (InvalidOperationException ex)
        {
            await AppDialog.ShowErrorAsync(owner, L.Get("Security:StartupDeleteFailedTitle"), ex.Message);
        }
        finally { button.IsEnabled = true; }
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: StartupBackup backup } button) return;
        button.IsEnabled = false;
        try
        {
            await SystemTriageService.Instance.RestoreAsync(backup);
            RenderBackups();
            // No row is added: its state and signature are only known after a scan.
            StatusText.Text = L.Format(backup.Kind == "Service" ? "Security:StartupRestoredService" : "Security:StartupRestored", backup.Name);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            button.IsEnabled = true;
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Security:StartupRestoreFailedTitle"), ex.Message);
        }
    }

    private async void JumpToEntry_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: StartupEntry entry }) return;
        try
        {
            switch (entry.Kind)
            {
                case "Folder":
                    Process.Start(new ProcessStartInfo(SystemTools.Explorer, $"/select,\"{System.IO.Path.Combine(entry.Location, entry.Name)}\"") { UseShellExecute = true });
                    break;
                case "Task":
                    Process.Start(new ProcessStartInfo(SystemTools.System32("taskschd.msc")) { UseShellExecute = true });
                    break;
                case "Wmi":
                    await AppDialog.ShowAsync(Window.GetWindow(this), L.Get("Security:OpenFailedTitle"), entry.Location);
                    break;
                default:
                    // Regedit opens at the key it last showed; -m starts a new window even if one is open.
                    var key = entry.Kind is "Service" or "Driver" ? @"HKLM:\SYSTEM\CurrentControlSet\Services\" + entry.Location : entry.Location;
                    var full = key.Replace("HKLM:", "HKEY_LOCAL_MACHINE").Replace("HKCU:", "HKEY_CURRENT_USER");
                    Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Applets\Regedit", "LastKey", @"Computer\" + full);
                    Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "regedit.exe"), "-m")
                        { UseShellExecute = true });
                    break;
            }
        }
        catch (Win32Exception ex)
        {
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Security:OpenFailedTitle"), ex.Message);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SHObjectProperties(IntPtr owner, uint type, string name, string? page);

    private async void Properties_Click(object sender, RoutedEventArgs e)
    {
        const uint ShopFilePath = 2;
        if (sender is FrameworkElement { DataContext: StartupEntry entry } && File.Exists(entry.Path)
            && SHObjectProperties(new WindowInteropHelper(Window.GetWindow(this)).Handle, ShopFilePath, entry.Path, null))
            return;
        await AppDialog.ShowAsync(Window.GetWindow(this), L.Get("Security:OpenFailedTitle"), L.Get("Security:PathUnavailable"));
    }

    private async void AnalyzeFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: StartupEntry entry } && File.Exists(entry.Path)
            && Window.GetWindow(this) is MainWindow main && main.ShowSection("security") is SecurityPage security)
            await security.AnalyzeFileAsync(entry.Path);
        else
            await AppDialog.ShowAsync(Window.GetWindow(this), L.Get("Security:OpenFailedTitle"), L.Get("Security:PathUnavailable"));
    }

    private async void GamingSetup_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        SetGamingBusy(true);
        try
        {
            if (_triage is null) await ScanAsync(elevated: false);
            if (_triage is null) return;
            var services = await OptionalServicesService.Instance.ScanAsync();
            var plan = GamingProfileService.Instance.Plan(_triage.Startup, services);
            var eligible = plan.Where(item => item.Preset is null).ToList();
            if (eligible.Count == 0)
            {
                await AppDialog.ShowAsync(owner, L.Get("Security:GamingResultTitle"),
                    string.Join("\n", new[] { L.Get("Security:GamingNothingToDo") }.Concat(plan.Select(item => GamingLine(item.DisplayName, item.Preset!.Value, item.Reason.Length > 0 ? L.Get($"Security:GamingReason{item.Reason}") : "")))));
                return;
            }
            var message = L.Get("Security:GamingPreviewMessage") + (eligible.Any(item => item.NeedsAdministrator) ? "\n\n" + L.Get("Security:GamingPreviewElevation") : "");
            var chosen = await AppDialog.ChooseAsync(owner, L.Get("Security:GamingPreviewTitle"), message,
                eligible.Select(item => ($"{item.DisplayName}: {item.Impact}", true)));
            if (chosen is null) return;
            Loading.Show(L.Get("Security:GamingSetup"));
            GamingReport report;
            var selected = chosen.Select(index => eligible[index]).Concat(plan.Where(item => item.Preset is not null)).ToList();
            try { report = await GamingProfileService.Instance.ApplyAsync(selected); }
            finally { Loading.Hide(); }
            await ShowGamingReportAsync(owner, "Security:GamingResultTitle", report);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            await AppDialog.ShowErrorAsync(owner, L.Get("Security:GamingSetup"), ex.Message);
        }
        finally { SetGamingBusy(false); }
        await RescanAfterGamingAsync();
    }

    private async void GamingRestore_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        if (!await AppDialog.ConfirmAsync(owner, L.Get("Security:GamingRestoreTitle"), L.Get("Security:GamingRestoreConfirm"))) return;
        SetGamingBusy(true);
        try
        {
            Loading.Show(L.Get("Security:GamingRestore"));
            GamingReport report;
            try { report = await GamingProfileService.Instance.RestoreAsync(); }
            finally { Loading.Hide(); }
            await ShowGamingReportAsync(owner, "Security:GamingRestoreTitle", report);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            await AppDialog.ShowErrorAsync(owner, L.Get("Security:GamingRestoreTitle"), ex.Message);
        }
        finally { SetGamingBusy(false); }
        await RescanAfterGamingAsync();
    }

    private void SetGamingBusy(bool busy)
    {
        GamingSetupButton.IsEnabled = !busy;
        GamingRestoreButton.IsEnabled = !busy && GamingProfileService.Instance.HasChanges;
    }

    private async Task RescanAfterGamingAsync()
    {
        await ScanAsync(elevated: false); // a second administrator prompt for a refresh would be noise
        SetGamingBusy(false);
    }

    private static string GamingLine(string name, GamingOutcome outcome, string detail) =>
        L.Format($"Security:GamingOutcome{outcome}", name) + (detail.Length > 0 ? $" ({detail})" : "");

    private static Task ShowGamingReportAsync(Window? owner, string titleKey, GamingReport report)
    {
        var lines = report.Results.Select(result => GamingLine(result.DisplayName, result.Outcome, result.Detail)).ToList();
        lines.Add(L.Format("Security:GamingProcesses", report.ProcessesBefore, report.ProcessesAfter));
        if (report.Deferred > 0) lines.Add(L.Format("Security:GamingDeferred", report.Deferred));
        return AppDialog.ShowAsync(owner, L.Get(titleKey), string.Join("\n", lines));
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_triage is not null) await CsvExport.SaveAsync(this, $"TweakHub-startup-{DateTime.Now:yyyyMMdd-HHmm}.csv", SystemTriageService.ToCsv(_triage));
    }
}
