using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using TweakHub.Services;

namespace TweakHub.Views.Dialogs;

internal sealed class DiagnosticsWorkshopWindow : WorkshopWindow
{
    private readonly CancellationTokenSource _stop = new();
    private Uri? _manual;
    private static string MarkersPath => Path.Combine(AppDataPath.UndoPath, "incident-markers.json");

    public DiagnosticsWorkshopWindow(Window? owner, string initial)
        : base(owner, initial == "Diagnostics" ? "Diagnostics" : initial)
    {
        Closed += (_, _) => _stop.Cancel();
        if (initial == "Firmware")
        {
            Note("FirmwareSource");
            var row = Row();
            var manual = Button(row, "Manual", (_, _) =>
            {
                if (_manual is null) return;
                try { Process.Start(new ProcessStartInfo(_manual.AbsoluteUri) { UseShellExecute = true }); }
                catch (System.ComponentModel.Win32Exception) { Report.AppendText("\n" + T("Unavailable")); }
            });
            manual.IsEnabled = false;
            Loaded += async (_, _) =>
            {
                await RunAsync(ReadFirmwareAsync);
                manual.IsEnabled = _manual is not null;
            };
            return;
        }

        Note("IncidentHelp");
        var controls = Row();
        var ranges = Choice(controls, "Range", new[] { T("Day"), T("Week"), T("Fortnight") });
        var filter = Choice(controls, "IncidentFilter", new[] { T("AllIncidents"), T("DiskEvents") });
        filter.SelectedIndex = initial == "DiskHealth" ? 1 : 0;
        Button(controls, "Incidents", async (_, _) => await LoadIncidents());
        Button(controls, "DiskHealth", async (_, _) => await RunAsync(ReadDisksAsync));
        Button(controls, "Marker", async (_, _) =>
        {
            await RunAsync(async () =>
            {
                await Task.Run(() =>
                {
                    var existing = JsonStore.Load<List<DateTimeOffset>>(MarkersPath);
                    existing.Add(DateTimeOffset.Now);
                    JsonStore.Save(MarkersPath, existing.TakeLast(200).ToList());
                });
                return await ReadIncidentsAsync(new[] { 1, 7, 14 }[ranges.SelectedIndex], filter.SelectedIndex == 1);
            });
        });
        var links = Row();
        if (owner is MainWindow main)
        {
            Button(links, "OpenRepair", (_, _) => { Close(); main.ShowSection("repair"); });
            Button(links, "OpenStorage", (_, _) =>
            {
                Close();
                ((DevicesPage)main.ShowSection("devices")).OpenStorage();
            });
            Button(links, "OpenLinks", (_, _) =>
            {
                Close();
                ((DevicesPage)main.ShowSection("devices")).OpenLinks();
            });
        }
        Loaded += async (_, _) =>
        {
            if (initial == "DiskHealth") await RunAsync(ReadDisksAsync);
            else await LoadIncidents();
        };
        return;

        Task LoadIncidents() => RunAsync(() => ReadIncidentsAsync(new[] { 1, 7, 14 }[ranges.SelectedIndex], filter.SelectedIndex == 1));
    }

    private async Task RunAsync(Func<Task<string>> load)
    {
        Actions.IsEnabled = false;
        Report.Text = T("Reading");
        try { Report.Text = await load(); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            Report.Text = T("ReadFailed");
        }
        finally { Actions.IsEnabled = true; }
    }

    private static async Task<string> ReadIncidentsAsync(int days, bool diskOnly)
    {
        var cutoff = DateTimeOffset.Now.AddDays(-days);
        var system = Task.Run(() => WorkshopDiagnostics.WindowsEvents(days, diskOnly, application: false));
        var application = diskOnly ? Task.FromResult<IncidentChannel?>(null) : Task.Run<IncidentChannel?>(() =>
            WorkshopDiagnostics.WindowsEvents(days, diskOnly: false, application: true));
        var operation = Task.Run(() => WorkshopDiagnostics.ReadOperations(cutoff));
        var markers = Task.Run(() => JsonStore.ReadWithoutQuarantineAsync(() =>
            Task.FromResult(JsonStore.Load<List<DateTimeOffset>>(MarkersPath))));
        var channels = new[] { await system, await application }.OfType<IncidentChannel>().ToArray();
        var lines = channels.Select(c => F(c.Failed ? "ChannelFailed" : c.Truncated ? "ChannelTruncated" : "ChannelCount", c.Name, c.Events.Length)).ToList();
        var timeline = channels.SelectMany(c => c.Events)
            .Select(i => (i.Time, Description: $"{T(i.Category)} · {i.Channel} · {i.Provider} #{i.Id}" +
                (i.Component.Length == 0 ? "" : $" · {i.Component}"))).ToList();
        try
        {
            timeline.AddRange((await operation).Select(o => (o.Time, F("OperationShort", o.Action, T(o.Success ? "Succeeded" : "Failed")))));
            lines.Add(T("OperationLimit"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { lines.Add(T("OperationUnavailable")); }
        try { timeline.AddRange((await markers).Where(time => time >= cutoff).Select(time => (time, T("ManualMarker")))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { lines.Add(T("MarkerUnavailable")); }
        lines.Add(string.Empty);
        lines.AddRange(timeline.OrderByDescending(row => row.Time).Select(row => $"{row.Time.LocalDateTime:G} · {row.Description}"));
        return string.Join("\n", lines);
    }

    private async Task<string> ReadDisksAsync()
    {
        var disks = await WorkshopDiagnostics.DisksAsync(_stop.Token);
        if (disks.Length == 0) return T("NoData");
        return T("DiskSource") + "\n\n" + string.Join("\n\n", disks.Select(disk =>
            $"{disk.Name} · {disk.Bus} · {disk.Health}\n" + (!disk.Counters ? T("DiskUnknown") :
                F("DiskCounters", Metric(disk.Temperature is > 0 ? disk.Temperature : null, " °C"),
                    Metric(disk.Wear, "%"), Metric(disk.Hours), Metric(disk.ReadErrors), Metric(disk.WriteErrors),
                    Metric(disk.UncorrectedRead), Metric(disk.UncorrectedWrite)))));
    }

    private async Task<string> ReadFirmwareAsync()
    {
        var data = await WorkshopDiagnostics.FirmwareAsync(_stop.Token);
        var lines = new List<string>
        {
            F("Board", Value(data.Manufacturer), Value(data.Product), Value(data.Revision)),
            F("Bios", Value(data.Bios), Value(data.Date)),
            T("FirmwareUnknown")
        };
        var board = BoardCatalog.Find(data.Product ?? string.Empty);
        // Some catalog entries are shared aliases or use manuals hosted outside the manufacturer.
        var model = BoardCatalog.Normalize(data.Product ?? string.Empty);
        if (board is not null && board.Match.Select(BoardCatalog.Normalize).Distinct().Count() == 1
            && board.Match.Any(match => BoardCatalog.Normalize(match) == model)
            && Uri.TryCreate(board.Source, UriKind.Absolute, out var uri) && uri.Scheme == "https"
            && IsManufacturer(uri.Host, data.Manufacturer))
        {
            _manual = uri;
            lines.Add(F("ManualMatch", board.Name));
        }
        else lines.Add(T("NoManual"));
        lines.Add(string.Empty);
        lines.AddRange(data.Memory.Select(memory => F("Memory", Value(memory.DeviceLocator), Value(memory.PartNumber),
            Metric(memory.ConfiguredClockSpeed is > 0 ? memory.ConfiguredClockSpeed : null, " MT/s"))));
        return string.Join("\n", lines);
    }

    private static bool IsManufacturer(string host, string? manufacturer)
    {
        var name = (manufacturer ?? "").ToUpperInvariant();
        return new (string Vendor, string Domain)[]
        {
            ("ASUS", "asus.com"), ("ASUSTEK", "asus.com"), ("MSI", "msi.com"), ("MICRO-STAR", "msi.com"),
            ("GIGABYTE", "gigabyte.com"), ("ASROCK", "asrock.com"), ("DELL", "dell.com"),
            ("LENOVO", "lenovo.com"), ("HP", "hp.com"), ("BIOSTAR", "biostar.com.tw"), ("ACER", "acer.com")
        }.Any(vendor => name.Contains(vendor.Vendor, StringComparison.Ordinal)
            && (host.Equals(vendor.Domain, StringComparison.OrdinalIgnoreCase)
                || host.EndsWith('.' + vendor.Domain, StringComparison.OrdinalIgnoreCase)));
    }

    private static string Value(string? s) => string.IsNullOrWhiteSpace(s) ? T("Unavailable") : s.Trim();
    private static string Metric(double? n, string unit = "") => n is >= 0 ? $"{n:0.##}{unit}" : T("Unavailable");
}
