using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Views.Dialogs;

/// <summary>Guided, reversible use of the hidusbf USB polling rate driver.</summary>
internal sealed class HidusbfWindow : WorkshopWindow
{
    private const int KeepSeconds = 20;
    private readonly StackPanel _controls = new();
    private readonly ComboBox _devices, _rates;
    private readonly Button _install, _apply, _restore, _uninstall, _keep;
    private HidusbfStatus _status = new(HidusbfState.NotInstalled, []);
    private TaskCompletionSource? _kept;
    private bool _busy;

    public static void Open(Window? owner) => new HidusbfWindow(owner).ShowDialog();

    private HidusbfWindow(Window? owner) : base(owner, "Tools:HidusbfTitle")
    {
        Note("Tools:HidusbfHelp");
        Actions.Children.Add(_controls);
        var service = new WrapPanel();
        _controls.Children.Add(service);
        Button(service, "Tools:HidusbfRefresh", async (_, _) => await RunAsync(() => Task.CompletedTask));
        _install = Button(service, "Tools:HidusbfInstall", async (_, _) => await InstallAsync());
        _uninstall = Button(service, "Tools:HidusbfUninstall", async (_, _) => await UninstallAsync());
        Button(service, "Tools:OpenProject", (_, _) =>
            Process.Start(new ProcessStartInfo(HidusbfService.ProjectUrl) { UseShellExecute = true })?.Dispose());
        var device = new WrapPanel();
        _controls.Children.Add(device);
        _devices = Choice(device, "Tools:HidusbfDevice", Array.Empty<HidusbfDevice>());
        _devices.MaxWidth = 420;
        _rates = Choice(device, "Tools:HidusbfRate", Array.Empty<int>());
        _rates.ItemStringFormat = "{0} Hz";
        _rates.FlowDirection = FlowDirection.LeftToRight;
        _devices.SelectionChanged += (_, _) => ShowDevice();
        _rates.SelectionChanged += (_, _) => UpdateButtons();
        _apply = Button(device, "Tools:HidusbfApply", async (_, _) => await ApplyAsync());
        _restore = Button(device, "Tools:HidusbfRestore", async (_, _) => await RestoreAsync());
        _keep = Button(Actions, "Tools:HidusbfKeep", (_, _) => _kept?.TrySetResult());
        _keep.HorizontalAlignment = HorizontalAlignment.Left;
        _keep.Visibility = Visibility.Collapsed;
        Loaded += async (_, _) => await RunAsync(() => Task.CompletedTask);
    }

    // An unconfirmed rate is undone when the countdown ends: the window must live until then.
    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = _busy;
        base.OnClosing(e);
    }

    private HidusbfDevice? Selected => _devices.SelectedItem as HidusbfDevice;

    private void ShowDevice()
    {
        var rates = HidusbfService.Rates(Selected?.Speed);
        _rates.ItemsSource = rates;
        _rates.SelectedItem = Selected is { Interval: { } interval, Speed: var speed } && HidusbfService.RateOf(interval, speed) is { } rate && rates.Contains(rate)
            ? rate : rates.Count > 0 ? rates[0] : null;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        _install.IsEnabled = HidusbfService.IsSupported && _status.State == HidusbfState.NotInstalled;
        _uninstall.IsEnabled = _status.State is HidusbfState.Installed or HidusbfState.Other or HidusbfState.Broken;
        _apply.IsEnabled = _status.State == HidusbfState.Installed && Selected?.Present == true && _rates.SelectedItem is int;
        _restore.IsEnabled = Selected?.Filtered == true;
    }

    private async Task InstallAsync()
    {
        if (await ConfirmAsync("HidusbfInstall", L.Format("Tools:HidusbfInstallWarning", HidusbfService.DownloadUrl)))
            await RunAsync(HidusbfService.InstallAsync);
    }

    private async Task ApplyAsync()
    {
        if (Selected is not { } device || _rates.SelectedItem is not int rate ||
            !await ConfirmAsync("HidusbfApply", L.Format("Tools:HidusbfApplyWarning", device.Name, rate, KeepSeconds))) return;
        await RunAsync(async () =>
        {
            await HidusbfService.ApplyAsync(device, rate);
            if (await WaitForKeepAsync()) return;
            var restart = await HidusbfService.RemoveAsync(device.Id);
            await AppDialog.ShowWarningAsync(this, Title, L.Get("Tools:HidusbfReverted"));
            await ShowRestartAsync(restart);
        });
    }

    private async Task<bool> WaitForKeepAsync()
    {
        _kept = new TaskCompletionSource();
        _keep.Visibility = Visibility.Visible;
        try
        {
            for (var left = KeepSeconds; left > 0; left--)
            {
                _keep.Content = Report.Text = L.Format("Tools:HidusbfKeep", left);
                if (await Task.WhenAny(_kept.Task, Task.Delay(1000)) == _kept.Task) return true;
            }
            return false;
        }
        finally { _keep.Visibility = Visibility.Collapsed; }
    }

    private async Task RestoreAsync()
    {
        if (Selected is { } device && await ConfirmAsync("HidusbfRestore", L.Format("Tools:HidusbfRestoreWarning", device.Name)))
            await RunAsync(async () => await ShowRestartAsync(await HidusbfService.RemoveAsync(device.Id)));
    }

    private async Task UninstallAsync()
    {
        var filtered = _status.Devices.Where(device => device.Filtered).Select(device => "• " + device).ToList();
        var list = filtered.Count > 0 ? string.Join('\n', filtered) : L.Get("Tools:HidusbfNoDevices");
        if (await ConfirmAsync("HidusbfUninstall", L.Format("Tools:HidusbfUninstallWarning", list)))
            await RunAsync(async () => await ShowRestartAsync(await HidusbfService.UninstallAsync()));
    }

    private Task<bool> ConfirmAsync(string action, string message) =>
        AppDialog.ConfirmAsync(this, Title, message, L.Get($"Tools:{action}"), L.Get("UI:Cancel"), DialogKind.Warning);

    private Task ShowRestartAsync(bool required) =>
        required ? AppDialog.ShowRestartRequiredAsync(this, L.Get("Tools:HidusbfRestart")) : Task.CompletedTask;

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        _controls.IsEnabled = false;
        Report.Text = L.Get("Tools:HidusbfWorking");
        try
        {
            try { await action(); }
            catch (Exception ex) { await AppDialog.ShowErrorAsync(this, Title, ex.Message); }
            await RefreshAsync();
        }
        catch (Exception ex) { Report.Text = ex.Message; }
        finally
        {
            _busy = false;
            _controls.IsEnabled = true;
        }
    }

    private async Task RefreshAsync()
    {
        var security = SecurityService.Instance.GetSnapshotAsync();
        var selected = Selected?.Id;
        _status = await HidusbfService.ReadAsync();
        _devices.ItemsSource = _status.Devices;
        _devices.SelectedItem = _status.Devices.FirstOrDefault(device => device.Id == selected) ?? _status.Devices.FirstOrDefault();
        ShowDevice();

        var report = new StringBuilder();
        if (!HidusbfService.IsSupported) report.AppendLine(L.Get("Tools:HidusbfUnsupported"));
        report.AppendLine(L.Get($"Tools:HidusbfState{_status.State}")).AppendLine();
        report.AppendLine(L.Get("Tools:HidusbfDevices"));
        if (_status.Devices.Count == 0) report.AppendLine(L.Get("Tools:HidusbfNoDevices"));
        foreach (var device in _status.Devices)
        {
            report.Append("• ").Append(device).Append(" · ")
                .Append(device.Filtered ? L.Format("Tools:HidusbfFilterOn", device.RateText) : L.Get("Tools:HidusbfFilterOff"));
            if (!device.Present) report.Append(" · ").Append(L.Get("Tools:HidusbfNotConnected"));
            else if (HidusbfService.Rates(device.Speed).Count == 0) report.Append(" · ").Append(L.Get("Tools:HidusbfNoRates"));
            report.AppendLine();
        }
        Report.Text = report.ToString();
        try
        {
            foreach (var check in (await security).Checks.Where(check => check.Id is "SecureBoot" or "MemoryIntegrity"))
                report.Append('\n').Append(check.Title).Append(": ").Append(check.StatusLabel);
            report.Append('\n').Append(L.Get("Tools:HidusbfSecurityNote"));
        }
        catch (InvalidOperationException ex) { report.Append('\n').Append(ex.Message); }
        Report.Text = report.ToString();
    }
}
