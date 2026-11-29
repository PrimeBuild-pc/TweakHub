using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using TweakHub.Localization;
using TweakHub.Services;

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
        ResultText.Text = string.Empty;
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

    private void ExternalTools_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow window)
            window.ShowSection("tools");
    }
}
