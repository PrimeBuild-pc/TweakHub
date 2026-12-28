using System.Windows;
using System.Windows.Controls;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Views;

/// <summary>Per-driver DPC and interrupt time, measured on demand. Reads only.</summary>
public partial class DriverLatencyView : UserControl
{
    private static readonly int[] Durations = [5, 10, 30, 60];
    private CancellationTokenSource? _cancel;

    private sealed record Row(
        string Driver, string Product, double TotalMs, string TotalText, double Share, string ShareText,
        long Count, string CountText, double Longest, string LongestText, string Cpus);

    public DriverLatencyView()
    {
        InitializeComponent();
        foreach (var seconds in Durations)
            DurationBox.Items.Add(new ComboBoxItem { Content = L.Format("Latency:Seconds", seconds), Tag = seconds });
        DurationBox.SelectedIndex = 1;
        if (Elevation.IsAdministrator) return;
        Controls.Visibility = Visibility.Collapsed;
        ElevateButton.Visibility = Elevation.CanRestartElevated ? Visibility.Visible : Visibility.Collapsed;
        ShowStatus(L.Get(Elevation.CanRestartElevated ? "Latency:NeedsAdmin" : "Latency:NeedsAdminAccount"));
    }

    private void Elevate_Click(object sender, RoutedEventArgs e) => App.RestartElevated();

    private void Cancel_Click(object sender, RoutedEventArgs e) => _cancel?.Cancel();

    private async void Measure_Click(object sender, RoutedEventArgs e)
    {
        var seconds = (int)((ComboBoxItem)DurationBox.SelectedItem).Tag;
        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        MeasureButton.IsEnabled = DurationBox.IsEnabled = false;
        CancelButton.Visibility = Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = true;
        Results.Visibility = Visibility.Collapsed;
        ShowStatus(L.Format("Latency:Measuring", seconds));
        try
        {
            var report = await LatencyTraceService.MeasureAsync(TimeSpan.FromSeconds(seconds), cancel.Token);
            var rows = await Task.Run(() => report.Drivers.Select(ToRow).ToList());
            DriversGrid.ItemsSource = rows;
            Results.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            var status = rows.Count == 0
                ? L.Get("Latency:NoData")
                : L.Format("Latency:Summary", rows.Count, report.Seconds, report.Drivers.Sum(driver => driver.TotalMs));
            if (report.EventsLost > 0) status += "\n" + L.Format("Latency:EventsLost", report.EventsLost);
            ShowStatus(status);
        }
        catch (OperationCanceledException) { ShowStatus(L.Get("Latency:Cancelled")); }
        // ETW reports failures as COM, Win32 or access errors; none of them may take the app down.
        catch (Exception ex) { ShowStatus(L.Format("Latency:Failed", ex.Message)); }
        finally
        {
            _cancel = null;
            MeasureButton.IsEnabled = DurationBox.IsEnabled = true;
            CancelButton.Visibility = Progress.Visibility = Visibility.Collapsed;
            Progress.IsIndeterminate = false;
        }
    }

    private static Row ToRow(DriverLatency driver)
    {
        var (product, company) = LatencyTraceService.Publisher(driver.Path);
        return new Row(
            driver.FileName ?? L.Get("Latency:Unknown"),
            product.Length == 0 ? company : company.Length == 0 ? product : $"{product} – {company}",
            driver.TotalMs, driver.TotalMs.ToString("N2", L.Culture),
            driver.CpuSharePercent, driver.CpuSharePercent.ToString("N3", L.Culture),
            driver.Count, driver.Count.ToString("N0", L.Culture),
            driver.LongestMicroseconds, driver.LongestMicroseconds.ToString("N1", L.Culture),
            FormatCpus(driver.Cpus));
    }

    /// <summary>Consecutive processors as ranges: 0-3, 6.</summary>
    internal static string FormatCpus(IReadOnlyList<int> cpus)
    {
        var parts = new List<string>();
        for (var start = 0; start < cpus.Count;)
        {
            var end = start;
            while (end + 1 < cpus.Count && cpus[end + 1] == cpus[end] + 1) end++;
            parts.Add(end == start ? $"{cpus[start]}" : $"{cpus[start]}-{cpus[end]}");
            start = end + 1;
        }
        return string.Join(", ", parts);
    }

    private void ShowStatus(string text)
    {
        StatusText.Text = text;
        StatusText.Visibility = Visibility.Visible;
    }
}
