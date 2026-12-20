using System.Windows;
using System.Windows.Controls;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

public partial class LinkCheckView : UserControl
{
    private LinkReport? _report;

    public LinkCheckView() => InitializeComponent();

    private void GpuSession_Click(object sender, RoutedEventArgs e) =>
        new GpuWorkshopWindow(Window.GetWindow(this)).ShowDialog();

    private void Firmware_Click(object sender, RoutedEventArgs e) =>
        new DiagnosticsWorkshopWindow(Window.GetWindow(this), initial: "Firmware").ShowDialog();

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync();
    private async void ReportReading_Click(object sender, RoutedEventArgs e) =>
        await ReadingReportDialog.ExportAsync((Button)sender, "Connections", _report?.ExportData());

    public async Task ScanAsync()
    {
        ScanButton.IsEnabled = false;
        Loading.Show(L.Get("Devices:LoadingLinks"));
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
            // A rescan after moving a device must read the new links, not the splash inventory.
            var report = await LinkService.ScanAsync(await DeviceService.Instance.GetDevicesAsync());
            BoardText.Text = report.Board.Length > 0 ? report.Board : "–";
            CpuText.Text = report.Cpu.Length > 0 ? report.Cpu : "–";
            ChipsetText.Text = report.Chipset.Chipset?.Name ?? "–";
            UplinkText.Text = report.Chipset.Chipset is { } chipset ? $"{chipset.UplinkText} · {chipset.GBps.ToString("0.#", L.Culture)} GB/s" : "–";
            var board = report.BoardInfo;
            M2Text.Text = board is null ? "" : string.Join(Environment.NewLine, board.M2.Select(slot => slot.Text));
            SlotsText.Text = board is null ? "" : string.Join(Environment.NewLine, board.Slots.Select(slot => slot.Text));
            SharingText.Text = board is null ? "" : board.Sharing.Length == 0 ? L.Get("Devices:SharingNone") : string.Join(Environment.NewLine, board.Sharing.Select(rule => rule.Text));
            M2Label.Visibility = M2Text.Visibility = board is { M2.Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
            foreach (var element in new FrameworkElement[] { SlotsLabel, SlotsText, SharingLabel, SharingText })
                element.Visibility = board is null ? Visibility.Collapsed : Visibility.Visible;
            BoardNotListedText.Visibility = board is null ? Visibility.Visible : Visibility.Collapsed;
            PlatformCard.DataContext = report.Chipset;
            PlatformCard.Visibility = Visibility.Visible;
            LinkList.ItemsSource = report.Devices;
            UsbList.ItemsSource = report.Usb;
            NoDevicesText.Visibility = report.Devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _report = report;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException)
        {
            ErrorText.Text = L.Format("Devices:ScanFailed", ex.Message);
            ErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            Loading.Hide();
            ScanButton.IsEnabled = true;
        }
    }
}
