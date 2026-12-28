using System.Windows;
using System.Windows.Controls;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

public partial class DeviceListView : UserControl
{
    private IReadOnlyList<PnpDeviceInfo> _devices = [];
    private DeviceCategory? _categoryFilter;
    // True for the whole ghost-removal flow, so a scan that ends meanwhile does not re-enable its button.
    private bool _removingGhosts;
    private bool _disablingUnused;

    public DeviceListView() => InitializeComponent();

    public bool HasScanned { get; private set; }

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    public async Task ScanAsync()
    {
        HasScanned = true;
        ScanButton.IsEnabled = ExportButton.IsEnabled = false;
        Loading.Show(L.Get("Devices:Scanning"));
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
            _devices = await DeviceService.Instance.GetDevicesAsync();
            Render();
            StatusText.Text = L.Format("Devices:Scanned", DateTime.Now.ToString("t", L.Culture));
            // After a restart, say once whether the devices that needed it ended up as the last operation intended.
            var checks = DeviceService.VerifyLastOperation(_devices);
            if (checks.Count > 0)
                StatusText.Text += " " + (checks.All(check => check.Ok) ? L.Get("Devices:VerifyOk")
                    : L.Format("Devices:VerifyBad", string.Join(", ", checks.Where(check => !check.Ok).Select(check => check.Name))));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException)
        {
            ErrorText.Text = L.Format("Devices:ScanFailed", ex.Message);
            ErrorText.Visibility = Visibility.Visible;
            StatusText.Text = string.Empty;
        }
        finally
        {
            Loading.Hide();
            ScanButton.IsEnabled = true;
            ExportButton.IsEnabled = _devices.Count > 0;
            DisableUnusedButton.IsEnabled = !_disablingUnused && _devices.Count > 0;
            RemoveGhostsButton.IsEnabled = !_removingGhosts && DeviceService.GhostDevices(_devices).Count > 0;
            EnableAllButton.IsEnabled = DeviceService.HasDisabledDevices || _devices.Any(device => device.DisabledByTweakHub);
            UndoLastButton.Visibility = DeviceService.HasUndoableOperation ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private static bool IsSuggestion(PnpDeviceInfo device) => device.IsSuggestion;

    private void Render()
    {
        TotalValue.Text = _devices.Count.ToString(L.Culture);
        SuggestedValue.Text = _devices.Count(IsSuggestion).ToString(L.Culture);
        DisabledValue.Text = _devices.Count(device => device.IsDisabled).ToString(L.Culture);
        var problems = _devices.Count(device => device.Category == DeviceCategory.Problem);
        ProblemValue.Text = problems.ToString(L.Culture);
        ProblemIcon.SetResourceReference(TextBlock.ForegroundProperty, problems == 0 ? "SuccessBrush" : "WarningBrush");
        RenderCategoryChart();
        ApplyFilter();
    }

    private static string CategoryBrush(DeviceCategory category) => category switch
    {
        DeviceCategory.Healthy => "SuccessBrush",
        DeviceCategory.Problem => "DangerBrush",
        DeviceCategory.Disabled => "SystemControlForegroundBaseMediumBrush",
        DeviceCategory.IdleBus => "AccentBrush",
        _ => "WarningBrush"
    };

    private void RenderCategoryChart()
    {
        CategoryChart.Children.Clear();
        var max = Math.Max(1, Enum.GetValues<DeviceCategory>().Max(category => _devices.Count(device => device.Category == category)));
        foreach (var category in Enum.GetValues<DeviceCategory>())
        {
            var count = _devices.Count(device => device.Category == category);
            var label = L.Get($"Devices:Category{category}");
            CategoryChart.Children.Add(SecurityCharts.Row(label, [new(count, CategoryBrush(category), L.Get($"Devices:Category{category}Hint"))],
                max, count.ToString(L.Culture), _categoryFilter == category, () =>
                {
                    _categoryFilter = _categoryFilter == category ? null : category;
                    RenderCategoryChart();
                    ApplyFilter();
                }, labelWidth: 150));
        }
    }

    private void Filter_Changed(object sender, RoutedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        if (DevicesGrid is null) return;
        var query = SearchBox.Text.Trim();
        DevicesGrid.ItemsSource = _devices
            .Where(device => _categoryFilter is null || device.Category == _categoryFilter)
            .Where(device => SuggestedOnly.IsChecked != true || IsSuggestion(device))
            .Where(device => query.Length == 0 || new[] { device.DisplayName, device.Class, device.Id, device.Service }
                .Any(field => field.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(IsSuggestion).ThenBy(device => device.Category).ThenBy(device => device.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: PnpDeviceInfo device } button || !device.CanToggle) return;
        var enable = device.NeedsEnable;
        if (!enable)
        {
            var message = L.Format("Devices:DisableConfirmMessage", device.DisplayName);
            message += "\n\n" + device.ReasonText + "\n" + L.Get("Devices:Breaks") + " " + device.BreaksText;
            if (device.Rule?.Advice == DeviceAdvice.Avoid) message += "\n\n" + L.Get("Devices:AvoidWarning");
            else if (device.HighRisk) message += "\n\n" + L.Get("Devices:HighRiskWarning");
            if (!await AppDialog.ConfirmAsync(Window.GetWindow(this), L.Get("Devices:DisableConfirmTitle"), message,
                    L.Get("Devices:Disable"), L.Get("Tools:Cancel"))) return;
        }

        Undo.Hide();
        button.IsEnabled = false;
        var result = await DeviceService.Instance.SetEnabledAsync(device, enable);
        if (!result.Success)
        {
            button.IsEnabled = true;
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:ToggleFailedTitle"),
                string.IsNullOrWhiteSpace(result.Error) ? result.ExitCode.ToString(L.Culture) : result.Error.Trim());
            return;
        }
        await ScanAsync();
    }

    private async void EnableAll_Click(object sender, RoutedEventArgs e)
    {
        Undo.Hide();
        EnableAllButton.IsEnabled = false;
        try
        {
            var disabled = (await DeviceService.Instance.GetDevicesAsync()).Where(device => device is { DisabledByTweakHub: true, IsDisabled: true, Present: true }).ToList();
            var result = await DeviceService.Instance.EnableAllTrackedAsync();
            if (!result.Success)
                await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:ToggleFailedTitle"), result.Error.Trim());
            else OfferDisableAgain(disabled);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException or System.IO.IOException or UnauthorizedAccessException)
        {
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:ToggleFailedTitle"), ex.Message);
        }
        await ScanAsync();
    }

    private void OfferDisableAgain(IReadOnlyList<PnpDeviceInfo> enabled)
    {
        if (enabled.Count == 0) return;
        Undo.Show(L.Format("Devices:EnableAllDone", string.Join(", ", enabled.Select(device => device.DisplayName))), async () =>
        {
            try
            {
                var outcomes = await DeviceService.Instance.DisableAgainAsync(enabled);
                if (outcomes.Any(outcome => outcome.Status != OutcomeStatus.Changed)) await ReportAsync(L.Get("Devices:Undo"), outcomes);
            }
            finally { await ScanAsync(); }
        });
    }

    private async void DisableUnused_Click(object sender, RoutedEventArgs e)
    {
        if (_disablingUnused) return;
        _disablingUnused = true;
        Undo.Hide();
        DisableUnusedButton.IsEnabled = false;
        var owner = Window.GetWindow(this);
        var preset = PresetBox.SelectedIndex == 1 ? DevicePreset.Gaming : DevicePreset.Standard;
        try
        {
            var service = DeviceService.Instance;
            var inventory = service.GetDevicesAsync();
            var usage = service.GetUsageContextAsync();
            var endpoints = Task.Run(AudioEndpoints.ReadAll);
            await Task.WhenAll(inventory, usage, endpoints);
            var devices = await inventory;
            var audio = await endpoints;
            var pair = new AudioPairDialog(audio, devices, audio is null ? null : UnusedDevicePlanner.Suggest(audio, devices));
            if (owner is { IsVisible: true }) pair.Owner = owner;
            if (pair.ShowDialog() != true || pair.Choice is not { } choice) return;
            var dialog = new UnusedDevicesDialog(devices, await usage, preset, audio, choice);
            if (owner is { IsVisible: true }) dialog.Owner = owner;
            if (dialog.ShowDialog() != true || dialog.Selected.Count == 0) return;
            IReadOnlyList<DeviceOutcome> outcomes;
            try { outcomes = await service.DisableManyAsync(dialog.Selected, preset, dialog.Choice); }
            catch (InvalidOperationException ex)
            {
                // The worker never ran (administrator prompt declined): nothing was changed.
                await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ToggleFailedTitle"), L.Format("Devices:OperationNotRun", ex.Message));
                return;
            }
            await ReportAsync(L.Get("Devices:DisableUnused"), outcomes);
            await ScanAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException or System.IO.IOException or UnauthorizedAccessException)
        {
            await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ToggleFailedTitle"), ex.Message);
        }
        finally
        {
            _disablingUnused = false;
            DisableUnusedButton.IsEnabled = _devices.Count > 0;
        }
    }

    private async void UndoLast_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        Undo.Hide();
        UndoLastButton.IsEnabled = false;
        try
        {
            var before = DeviceService.ById(await DeviceService.Instance.GetDevicesAsync());
            var outcomes = await DeviceService.Instance.UndoLastAsync();
            // The bar says enough when every device is back on; anything else needs its own explanation.
            if (outcomes.Any(outcome => outcome.Status != OutcomeStatus.Changed)) await ReportAsync(L.Get("Devices:UndoLast"), outcomes);
            else OfferDisableAgain(outcomes.Select(outcome => before.GetValueOrDefault(outcome.Id)).OfType<PnpDeviceInfo>().Where(device => device.IsDisabled).ToList());
            await ScanAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException or System.IO.IOException or UnauthorizedAccessException)
        {
            await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ToggleFailedTitle"), L.Format("Devices:OperationNotRun", ex.Message));
        }
        finally
        {
            UndoLastButton.IsEnabled = true;
        }
    }

    /// <summary>What each device did, then the restart notice when one needs it.</summary>
    private async Task ReportAsync(string title, IReadOnlyList<DeviceOutcome> outcomes)
    {
        if (outcomes.Count == 0) return;
        var owner = Window.GetWindow(this);
        var summary = Summarize(outcomes);
        if (outcomes.Any(outcome => outcome.Status is OutcomeStatus.Failed or OutcomeStatus.Interrupted)) await AppDialog.ShowWarningAsync(owner, title, summary);
        else await AppDialog.ShowAsync(owner, title, summary);
        var restart = outcomes.Where(outcome => outcome.Status == OutcomeStatus.RestartPending).Select(outcome => outcome.Name).ToList();
        if (restart.Count > 0) await AppDialog.ShowRestartRequiredAsync(owner, L.Format("Devices:RestartNotice", string.Join(", ", restart)));
    }

    internal static string Summarize(IReadOnlyList<DeviceOutcome> outcomes) => string.Join("\n\n",
        new[] { (OutcomeStatus.Changed, "OutcomeChanged"), (OutcomeStatus.RestartPending, "OutcomeRestart"), (OutcomeStatus.Skipped, "OutcomeSkipped"),
                (OutcomeStatus.Failed, "OutcomeFailed"), (OutcomeStatus.Interrupted, "OutcomeInterrupted"), (OutcomeStatus.Pending, "OutcomePending") }
            .Select(section => (Key: section.Item2, Items: outcomes.Where(outcome => outcome.Status == section.Item1).ToList())).Where(section => section.Items.Count > 0)
            .Select(section => L.Format($"Devices:{section.Key}", section.Items.Count) + "\n" + string.Join("\n", section.Items.Select(OutcomeLine))));

    private static string OutcomeLine(DeviceOutcome outcome) => (outcome.Status, outcome.Detail) switch
    {
        (OutcomeStatus.Skipped, "already") => $"{outcome.Name} ({L.Get("Devices:OutcomeAlready")})",
        (OutcomeStatus.Skipped, "changed") => $"{outcome.Name} ({L.Get("Devices:OutcomeStateChanged")})",
        (OutcomeStatus.Failed or OutcomeStatus.Pending, { Length: > 0 }) => $"{outcome.Name} ({outcome.Detail})",
        _ => outcome.Name
    };

    private async void RemoveGhosts_Click(object sender, RoutedEventArgs e)
    {
        // Disabled for the whole flow (also against a device scan ending meanwhile): a second click would open a second picker.
        if (_removingGhosts) return;
        _removingGhosts = true;
        Undo.Hide();
        RemoveGhostsButton.IsEnabled = false;
        var owner = Window.GetWindow(this);
        var title = L.Get("Devices:RemoveGhosts");
        var attempted = false;
        try
        {
            Dictionary<string, GhostInfo> scan;
            try
            {
                // cfgmgr32 must agree the device is not connected; a status it cannot read counts as present.
                scan = await Task.Run(() => GhostDevices.Scan(DeviceTree.Api.Instance));
            }
            catch (Exception ex)
            {
                await AppDialog.ShowErrorAsync(owner, title, ex.Message);
                return;
            }
            var byId = DeviceService.ById(_devices);
            var ghosts = DeviceService.ConfirmedGhosts(_devices, scan)
                .OrderBy(GhostDevicesDialog.GroupOf, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(device => DeviceService.ProductName(device, byId) is { Length: > 0 } product ? product : device.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            if (ghosts.Count == 0)
            {
                await AppDialog.ShowAsync(owner, title, L.Get("Devices:RemoveGhostsNone"));
                return;
            }
            var dialog = new GhostDevicesDialog(ghosts, _devices, DateTime.UtcNow);
            if (owner is { IsVisible: true }) dialog.Owner = owner;
            if (dialog.ShowDialog() != true) return;
            var chosen = dialog.CheckedRows;
            if (chosen.Count == 0
                || !await AppDialog.ConfirmAsync(owner, title, L.Format("Devices:RemoveGhostsConfirm", chosen.Count), kind: DialogKind.Warning)) return;
            attempted = true;
            try
            {
                // The filter is applied again right before each uninstall: a device used while the dialog was open is skipped.
                var (removed, notRemoved) = await DeviceService.Instance.RemoveGhostsAsync(chosen.Select(index => ghosts[index]).ToList(), dialog.ActiveFilterDays);
                var summary = L.Format("Devices:RemoveGhostsDone", removed, chosen.Count);
                if (notRemoved.Count > 0) summary += "\n\n" + L.Format("Devices:RemoveGhostsNotRemoved", string.Join("\n", notRemoved));
                await AppDialog.ShowAsync(owner, title, summary);
            }
            catch (InvalidOperationException ex)
            {
                await AppDialog.ShowErrorAsync(owner, title, ex.Message);
            }
        }
        finally
        {
            _removingGhosts = false;
            // A rescan re-enables the button; otherwise restore it here.
            if (attempted) await ScanAsync();
            else RemoveGhostsButton.IsEnabled = DeviceService.GhostDevices(_devices).Count > 0;
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs e) =>
        await CsvExport.SaveAsync(this, $"TweakHub-devices-{DateTime.Now:yyyyMMdd-HHmm}.csv", DeviceService.ToCsv(_devices));
}
