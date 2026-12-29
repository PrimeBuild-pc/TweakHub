using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using ModernWpf.Controls;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

public partial class BatteryPage : System.Windows.Controls.Page
{
    private sealed record TileItem(string Label, string Value);

    private sealed record FindingItem(string Title, string Text, string Glyph, Brush Brush);

    private sealed record SaverItem(BatterySaverState State)
    {
        public string Name => State.Saver.Name;
        public string Description => State.Saver.Description;
        public string Command => $"powercfg /setdcvalueindex SCHEME_CURRENT {State.Saver.Subgroup} {State.Saver.Setting} {State.Saver.Value}";
        public bool Active => State.Active;
        // Without a backup there is no earlier value to go back to: Windows or the manufacturer already set it this way.
        public bool CanToggle => State.HasBackup || !State.Active && !State.Blocked;
        public string Note => State.Blocked && !State.Active ? L.Get("Battery:NeedsHibernation")
            : State.Active && !State.HasBackup ? L.Get("Battery:AlreadySet") : string.Empty;
    }

    private readonly DispatcherTimer _live = new() { Interval = TimeSpan.FromSeconds(5) };
    private BatteryReport? _report;
    private ChargeLimitState? _limit;
    private bool _updating;
    private bool _loaded;

    public BatteryPage()
    {
        InitializeComponent();
        _live.Tick += (_, _) => RefreshLive();
        Unloaded += (_, _) => _live.Stop();
        Loaded += async (_, _) =>
        {
            RefreshLive();
            _live.Start();
            RefreshSavers();
            if (_loaded)
            {
                ShowFindings(); // Other sections change the settings the advice is about.
                return;
            }
            _loaded = true;
            LoadReminder();
            ReportStatus.Text = L.Get("Battery:Reading");
            LimitStatus.Text = L.Get("Battery:Reading");
            await Task.WhenAll(LoadReportAsync(), LoadLimitAsync(elevated: false));
            ShowFindings();
        };
    }

    // Health

    private void RefreshLive()
    {
        if (PowerPlanService.ReadBattery() is not { } battery)
        {
            LiveText.Text = L.Get("Battery:Unknown");
            return;
        }
        var watts = 0.0;
        try { watts = (Windows.Devices.Power.Battery.AggregateBattery.GetReport().ChargeRateInMilliwatts ?? 0) / 1000.0; }
        catch (Exception ex) { Debug.WriteLine(ex); } // The level alone is still worth showing.
        LiveText.Text = watts switch
        {
            > 0 => L.Format("Battery:LiveCharging", battery.Percent, watts),
            < 0 => L.Format("Battery:LiveDischarging", battery.Percent, -watts),
            _ => L.Format(battery.PluggedIn ? "Battery:LivePluggedIn" : "Battery:LiveOnBattery", battery.Percent)
        };
    }

    private async Task LoadReportAsync()
    {
        _report = await BatteryReport.CreateAsync();
        ReportStatus.Text = _report is null ? L.Get("Battery:ReportUnavailable") : string.Empty;
        ReportButton.IsEnabled = _report is not null;
        if (_report is not { } report) return;
        var unknown = L.Get("Battery:Unknown");
        Tiles.ItemsSource = new TileItem[]
        {
            new(L.Get("Battery:Health"), L.Format("Battery:UnitPercent", report.Health)),
            new(L.Get("Battery:ColumnFull"), L.Format("Battery:UnitWh", report.FullCapacity / 1000.0)),
            new(L.Get("Battery:Cycles"), report.Cycles?.ToString(L.Culture) ?? unknown),
            new(L.Get("Battery:Runtime"), report.RuntimeHours is { } hours ? BatteryReportDocument.Hours(hours) : unknown),
            new(L.Get("Battery:Consumption"), report.ActiveWatts is { } watts ? L.Format("Battery:UnitWatts", watts) : unknown),
            new(L.Get("Battery:StandbyLoss"), report.StandbyPercentPerHour is { } standby ? L.Format("Battery:UnitPercentHour", standby) : unknown)
        };
    }

    private IReadOnlyList<BatteryFinding> CurrentFindings() =>
        _report?.Findings(BatteryReport.ReadSettings(), _limit?.Current?.Limits == true) ?? [];

    private void ShowFindings()
    {
        var findings = CurrentFindings();
        FindingList.ItemsSource = findings.Select(finding => new FindingItem(finding.Title, finding.Text,
            finding.Level switch { BatteryFindingLevel.Good => "\uE73E", BatteryFindingLevel.Info => "\uE946", _ => "\uE7BA" },
            (Brush)FindResource(finding.Level switch
            {
                BatteryFindingLevel.Good => "SuccessBrush",
                BatteryFindingLevel.Info => "InfoBrush",
                BatteryFindingLevel.Warning => "WarningBrush",
                _ => "DangerBrush"
            }))).ToList();
        HibernationButton.Visibility = findings.Any(finding => finding.Id == "HibernationOff") ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Report_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = L.Get("Battery:PdfFilter"),
            FileName = $"TweakHub-battery-{DateTime.Now:yyyy-MM-dd}.pdf",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        ReportButton.IsEnabled = false;
        ReportStatus.Text = L.Get("Battery:CreatingReport");
        try
        {
            // Fresh data: the page may have been open for hours.
            var report = await BatteryReport.CreateAsync() ?? _report!;
            _report = report;
            var saved = await BatteryReportDocument.SaveAsync(report, CurrentFindings(), dialog.FileName);
            ReportStatus.Text = L.Format(saved == dialog.FileName ? "Battery:ReportSaved" : "Battery:ReportSavedHtml", saved);
            Process.Start(new ProcessStartInfo(saved) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            ReportStatus.Text = ex.Message;
        }
        finally
        {
            ReportButton.IsEnabled = true;
        }
    }

    private async void Hibernation_Click(object sender, RoutedEventArgs e)
    {
        if (!await AppDialog.ConfirmAsync(Window.GetWindow(this), L.Get("Battery:TurnOnHibernation"), L.Get("Battery:HibernationConfirm"),
                L.Get("Battery:TurnOnHibernation"), L.Get("UI:Cancel"))) return;
        HibernationButton.IsEnabled = false;
        // When TweakHub switched it off, its backup also restores the original file type and size.
        var error = HibernationService.Instance.HasBackup
            ? await HibernationService.Instance.SetDisabledWithDetailsAsync(false)
            : await TurnOnHibernationAsync();
        HibernationButton.IsEnabled = true;
        if (error is not null) await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Battery:TurnOnHibernation"), error);
        TweakService.Instance.RefreshBackupState();
        ShowFindings();
        RefreshSavers();
    }

    private static async Task<string?> TurnOnHibernationAsync()
    {
        var result = await PowerService.RunMutationAsync("/hibernate", "on");
        return result.Success && !HibernationService.Instance.IsDisabled ? null
            : string.IsNullOrWhiteSpace(result.Error) ? L.Get("Tweaks:TweakVerificationFailed") : result.Error;
    }

    // Charge limit

    private async Task LoadLimitAsync(bool elevated)
    {
        ShowLimit(await ChargeLimitService.Instance.ReadAsync(elevated));
    }

    private void ShowLimit(ChargeLimitState state)
    {
        _limit = state;
        var usable = state.Status == ChargeLimitStatus.Supported;
        LimitPanel.Visibility = usable ? Visibility.Visible : Visibility.Collapsed;
        LimitCheckButton.Visibility = state.Status == ChargeLimitStatus.NeedsAdministrator ? Visibility.Visible : Visibility.Collapsed;
        LimitNote.Visibility = usable && state.Vendor == LaptopVendor.Hp && state.Modes.Any(mode => mode.Window is not null) ? Visibility.Visible : Visibility.Collapsed;
        LimitBox.ItemsSource = state.Modes;
        LimitBox.SelectedItem = state.Current;
        LimitRestoreButton.Visibility = usable && ChargeLimitService.Instance.HasBackup ? Visibility.Visible : Visibility.Collapsed;
        LimitStatus.Text = state.Status switch
        {
            ChargeLimitStatus.Supported when state.Current is { } current => L.Format("Battery:LimitCurrent", current.Label),
            ChargeLimitStatus.Supported => L.Get("Battery:LimitCurrentUnknown"),
            ChargeLimitStatus.NeedsAdministrator => L.Get("Battery:LimitNeedsAdministrator"),
            ChargeLimitStatus.PasswordSet => L.Get("Battery:LimitPassword"),
            _ => L.Get("Battery:LimitUnsupported")
        };
        UpdateLimitButton();
    }

    private void UpdateLimitButton() =>
        LimitApplyButton.IsEnabled = LimitBox.SelectedItem is ChargeMode mode && mode != _limit?.Current;

    private void Limit_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateLimitButton();

    private async void LimitCheck_Click(object sender, RoutedEventArgs e)
    {
        LimitCheckButton.IsEnabled = false;
        await LoadLimitAsync(elevated: true);
        LimitCheckButton.IsEnabled = true;
        ShowFindings();
    }

    private async void LimitApply_Click(object sender, RoutedEventArgs e)
    {
        if (_limit is { } state && LimitBox.SelectedItem is ChargeMode mode)
            await ChangeLimitAsync(() => ChargeLimitService.Instance.ApplyAsync(state, mode.Id), mode.Label);
    }

    private async void LimitRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_limit is { } state) await ChangeLimitAsync(() => ChargeLimitService.Instance.RestoreAsync(state), L.Get("Battery:RestoreOriginal"));
    }

    private async Task ChangeLimitAsync(Func<Task<(ChargeLimitState? State, string? Error)>> change, string label)
    {
        if (!await AppDialog.ConfirmAsync(Window.GetWindow(this), L.Get("Battery:LimitTitle"), L.Format("Battery:LimitConfirm", label),
                L.Get("Battery:Apply"), L.Get("UI:Cancel"))) return;
        LimitPanel.IsEnabled = false;
        var (state, error) = await change();
        LimitPanel.IsEnabled = true;
        if (state is not null) ShowLimit(state);
        else
        {
            // A failed change can still have removed the previous limit.
            var current = await ChargeLimitService.Instance.ReadAsync();
            ShowLimit(current.Status == ChargeLimitStatus.Supported ? current : _limit!);
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Battery:LimitTitle"), error ?? string.Empty);
        }
        ShowFindings();
    }

    // Reminder

    private void LoadReminder()
    {
        var service = BatteryReminderService.Instance;
        var settings = service.Read();
        // The notification texts live in the task: write it again after an update or a change of language.
        if (service.IsOutdated(settings) && service.Apply(settings) is not null) settings = service.Read();
        ShowReminder(settings);
    }

    private void ShowReminder(BatteryReminderSettings settings)
    {
        _updating = true;
        LowBox.ItemsSource = new[] { 10, 20, 25, 30, 35, 40, settings.Low }.Distinct().Order().ToList();
        HighBox.ItemsSource = new[] { 60, 70, 75, 80, 85, 90, 95, settings.High }.Distinct().Order().ToList();
        LowBox.SelectedItem = settings.Low;
        HighBox.SelectedItem = settings.High;
        ReminderSwitch.IsOn = settings.Enabled;
        _updating = false;
    }

    private async void Reminder_Changed(object sender, RoutedEventArgs e)
    {
        if (_updating || LowBox.SelectedItem is not int low || HighBox.SelectedItem is not int high) return;
        // The thresholds can be chosen before switching the reminder on; there is nothing to write until then.
        if (!ReminderSwitch.IsOn && sender != ReminderSwitch) return;
        if (BatteryReminderService.Instance.Apply(new(ReminderSwitch.IsOn, low, high)) is not { } error) return;
        ShowReminder(BatteryReminderService.Instance.Read());
        await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Battery:ReminderTitle"), error);
    }

    // Savings on battery

    private void RefreshSavers()
    {
        _updating = true;
        SaverList.ItemsSource = BatterySaverService.Instance.GetStates().Where(state => state.Available || state.HasBackup)
            .Select(state => new SaverItem(state)).ToList();
        // The switches raise Toggled while their containers are built, after this method returns.
        Dispatcher.BeginInvoke(() => _updating = false, DispatcherPriority.Loaded);
    }

    private async void Saver_Toggled(object sender, RoutedEventArgs e)
    {
        if (_updating || sender is not ToggleSwitch { Tag: SaverItem item } toggle || toggle.IsOn == item.Active) return;
        SaverList.IsEnabled = false;
        var service = BatterySaverService.Instance;
        var success = toggle.IsOn ? await service.ApplyAsync(item.State.Saver.Id) : await service.RestoreAsync(item.State.Saver.Id);
        SaverList.IsEnabled = true;
        TweakService.Instance.RefreshBackupState();
        RefreshSavers();
        ShowFindings();
        if (!success) await AppDialog.ShowErrorAsync(Window.GetWindow(this), item.Name, L.Get("Tweaks:TweakVerificationFailed"));
    }
}
