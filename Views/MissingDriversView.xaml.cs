using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;
using System.Text.Json;

namespace TweakHub.Views;

public partial class MissingDriversView : UserControl
{
    public MissingDriversView() => InitializeComponent();

    public async Task ScanAsync()
    {
        IsEnabled = false;
        try
        {
            Devices.ItemsSource = DriverSearchService.Problems(await DeviceService.Instance.GetDevicesAsync()).ToList();
            if (Devices.Items.Count > 0) Devices.SelectedIndex = 0;
            else ResultText.Text = L.Get("Devices:NoDeviceProblems");
        }
        catch (Exception ex) { ResultText.Text = ex.Message; }
        finally { IsEnabled = true; }
    }

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    private void Selected_Changed(object sender, SelectionChangedEventArgs e)
    {
        var selected = Devices.SelectedItem as PnpDeviceInfo;
        Hardware.Text = selected is null ? "" : string.Join(Environment.NewLine, DeviceTree.HardwareIds(selected.Id));
        ResultText.Clear();
        SearchButton.IsEnabled = selected is { Present: true, IsDisabled: false };
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        if (Devices.SelectedItem is not PnpDeviceInfo device) return;
        IsEnabled = false;
        ResultText.Text = L.Get("Devices:Scanning");
        try
        {
            var result = await DriverSearchService.SearchAsync(device);
            ResultText.Text = string.Join(Environment.NewLine, new[] { L.Get("Devices:DriverSearch" + result.State), result.Detail }
                .Concat(result.Candidates.Select(c => $"{c.Title} · {c.Manufacturer} · {c.HardwareId}")).Where(s => s.Length > 0));
        }
        catch (Exception ex) { ResultText.Text = L.Get("Devices:DriverSearchUnavailable") + Environment.NewLine + ex.Message; }
        finally { IsEnabled = true; }
    }

    private void Manager_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "mmc.exe"),
            $"\"{System.IO.Path.Combine(Environment.SystemDirectory, "devmgmt.msc")}\"") { UseShellExecute = true }); }
        catch (Exception ex) { ResultText.Text = ex.Message; }
    }

    internal static string? UniqueLauncher(IEnumerable<string> appIds)
    {
        var ids = appIds.Where(id => !string.IsNullOrWhiteSpace(id) && !id.Any(char.IsControl) && !id.Contains('"'))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
        return ids.Count == 1 ? ids[0] : null;
    }

    private async void OpenTool_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string package }) return;
        var catalog = ShortcutService.Instance;
        catalog.LoadExternalTools();
        var tool = catalog.ExternalTools.Single(t => string.Equals(t.WingetId, package, StringComparison.OrdinalIgnoreCase) && !t.IsCustom);
        var owner = Window.GetWindow(this);
        try
        {
            var service = ToolDownloadService.Instance;
            var installed = await service.GetInstalledWingetIdsAsync();
            if (installed is null) { ResultText.Text = L.Get("Devices:DriverInventoryUnavailable"); return; }
            if (!installed.Contains(package))
            {
                if (!await AppDialog.ConfirmAsync(owner, L.Get("Tools:Install"), tool.Name + " · " + package)) return;
                var progress = new Progress<ToolProgress>(p => ResultText.Text = p.Message);
                if (!await MainWindow.RunPackageOperationAsync(owner, async () =>
                    await service.InstallWithWinget(tool, progress) && (await service.GetInstalledWingetIdsAsync())?.Contains(package) == true))
                { ResultText.Text = L.Get("Devices:DriverInstallUnverified"); return; }
            }
            var script = $"ConvertTo-Json -Compress -InputObject @(Get-StartApps | Where-Object Name -eq {PowerShellService.Literal(tool.Name)} | Select-Object -ExpandProperty AppID)";
            var response = await PowerShellService.Instance.ExecuteScriptAsync(script, timeout: TimeSpan.FromSeconds(30));
            var id = response.Success ? UniqueLauncher(JsonSerializer.Deserialize<string[]>(response.Output) ?? []) : null;
            if (id is null) { ResultText.Text = L.Format("Devices:DriverOpenManually", tool.Name); return; }
            var start = new ProcessStartInfo(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
            start.ArgumentList.Add(@"shell:AppsFolder\" + id);
            Process.Start(start);
        }
        catch (Exception ex) { ResultText.Text = ex.Message; }
    }

    private async void Booster_Click(object sender, RoutedEventArgs e)
    {
        if (await AppDialog.ConfirmAsync(Window.GetWindow(this), "Driver Booster Free", L.Get("Devices:BoosterExternal")))
            try { Process.Start(new ProcessStartInfo("https://www.iobit.com/en/driver-booster.php") { UseShellExecute = true }); }
            catch (Exception ex) { ResultText.Text = ex.Message; }
    }
}
