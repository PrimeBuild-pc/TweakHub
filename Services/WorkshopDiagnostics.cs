using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TweakHub.Services;

internal sealed record OperationEvent(DateTimeOffset Time, string Action, string Target, string ValueName, bool Success, bool Registry, string Error);
internal sealed record Incident(DateTimeOffset Time, string Channel, string Provider, int Id, string Category, string Component);
internal sealed record IncidentChannel(string Name, Incident[] Events, bool Truncated, bool Failed);
internal sealed record DiskHealth(string Name, string Bus, string Health, bool Counters, double? Temperature,
    double? Wear, double? Hours, double? ReadErrors, double? WriteErrors, double? UncorrectedRead, double? UncorrectedWrite);
internal sealed record FirmwareMemory(string? DeviceLocator, string? PartNumber, double? ConfiguredClockSpeed);
internal sealed record FirmwareInventory(string? Manufacturer, string? Product, string? Revision, string? Bios, string? Date,
    FirmwareMemory[] Memory);

internal static class WorkshopDiagnostics
{
    private static readonly JsonSerializerOptions Fields = new() { PropertyNameCaseInsensitive = true };
    private const int EventLimit = 200;

    internal static IncidentChannel WindowsEvents(int days, bool diskOnly, bool application, bool updates = false, int limit = EventLimit)
    {
        if (days is not (1 or 7 or 14)) throw new ArgumentOutOfRangeException(nameof(days));
        var channel = application ? "Application" : "System";
        var disk = "(Provider[@Name='disk' or @Name='stornvme' or @Name='storahci' or @Name='Microsoft-Windows-StorPort' or @Name='Ntfs' or @Name='Microsoft-Windows-Ntfs' or @Name='iaStorAC' or @Name='iaStorVD'] and (Level=1 or Level=2 or Level=3))";
        var display = "(Provider[@Name='Display' or @Name='nvlddmkm' or @Name='amdkmdag'] and (Level=1 or Level=2 or Level=3))";
        // WHEA also logs informational records at start-up, which report no error.
        var hardware = "(Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (Level=1 or Level=2 or Level=3))";
        var shutdown = "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or (Provider[@Name='EventLog'] and EventID=6008) or (Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001)";
        var condition = application
            ? "((Provider[@Name='Application Error'] and EventID=1000) or (Provider[@Name='Application Hang'] and EventID=1002))"
            : updates ? "(Provider[@Name='Microsoft-Windows-WindowsUpdateClient'] and EventID=20)"
            : diskOnly ? disk : $"{disk} or {display} or {hardware} or {shutdown}";
        var query = new EventLogQuery(channel, PathType.LogName,
            $"*[System[({condition}) and TimeCreated[timediff(@SystemTime) <= {days * 86400000L}]]]")
        { ReverseDirection = true };
        var events = new List<Incident>();
        try
        {
            using var reader = new EventLogReader(query);
            for (int i = 0; i <= limit; i++)
            {
                using var record = reader.ReadEvent(TimeSpan.FromSeconds(4));
                if (record is null) return new(channel, events.ToArray(), false, false);
                if (i == limit) return new(channel, events.ToArray(), true, false);
                if (record.TimeCreated is not { } time) continue;
                string provider = record.ProviderName ?? string.Empty;
                string category = updates ? "EventUpdate" : application ? record.Id == 1002 ? "EventHang" : "EventCrash" :
                    provider.Contains("WHEA", StringComparison.OrdinalIgnoreCase) ? "EventHardware" :
                    provider is "Microsoft-Windows-Kernel-Power" or "EventLog" ? "EventShutdown" :
                    provider == "Microsoft-Windows-WER-SystemErrorReporting" ? "EventBugcheck" :
                    provider is "Display" or "nvlddmkm" or "amdkmdag" ? "EventDisplay" : "EventDisk";
                string component = string.Empty;
                if (application && record.Properties.FirstOrDefault()?.Value is string name)
                {
                    // Report only a plain executable name. Some providers include a full path in their payloads.
                    name = Path.GetFileName(name);
                    if (name.Length <= 128 && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        && !name.Any(char.IsControl))
                        component = name;
                }
                if (category == "EventDisk") component = DiskNumber(record.Properties.FirstOrDefault()?.Value as string);
                // Event 20 starts with the HRESULT of the failed installation.
                if (updates && record.Properties.FirstOrDefault()?.Value is { } code and (int or uint))
                    component = $"0x{code:X8}";
                events.Add(new(time, channel, provider, record.Id, category, component));
            }
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or TimeoutException)
        {
            return new(channel, events.ToArray(), false, true);
        }
        return new(channel, events.ToArray(), false, false);
    }

    /// <summary>"Harddisk2" from "\Device\Harddisk2\DR3": the number Windows gave the drive then, which may since be unplugged.</summary>
    internal static string DiskNumber(string? device) => Regex.Match(device ?? string.Empty, @"^\\Device\\(Harddisk\d{1,4})\\", RegexOptions.IgnoreCase).Groups[1].Value;

    internal static OperationEvent[] ReadOperations(DateTimeOffset cutoff)
    {
        var path = Path.Combine(AppDataPath.UndoPath, "operations.jsonl");
        FileStream stream;
        try { stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return []; }
        using (stream)
        using (var reader = new StreamReader(stream))
        {
            const int maxBytes = 2 * 1024 * 1024;
            if (stream.Length > maxBytes)
            {
                stream.Seek(-maxBytes, SeekOrigin.End);
                reader.ReadLine(); // Skip the first, potentially incomplete, JSONL entry.
            }
            var output = new Queue<OperationEvent>();
            while (reader.ReadLine() is { } line)
            {
                try
                {
                    using var document = JsonDocument.Parse(line);
                    var root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("timestamp", out var ts)
                        || ts.ValueKind != JsonValueKind.String || !ts.TryGetDateTimeOffset(out var time) || time < cutoff
                        || !root.TryGetProperty("success", out var result) || result.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        continue;
                    bool registry = root.TryGetProperty("keyPath", out _);
                    output.Enqueue(new(time, String("action"), String(registry ? "keyPath" : "target"),
                        String("valueName"), result.GetBoolean(), registry, String("error")));
                    if (output.Count > 500) output.Dequeue();
                    string String(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                        ? value.GetString() ?? string.Empty : string.Empty;
                }
                catch (JsonException) { } // An in-flight append or a legacy broken entry should not hide earlier records.
            }
            return output.Reverse().ToArray();
        }
    }

    internal static Task<DiskHealth[]> DisksAsync(CancellationToken token) => ReadJsonAsync<DiskHealth[]>("""
        $ErrorActionPreference = 'Stop'
        $rows = @(Get-PhysicalDisk | ForEach-Object {
            $disk = $_
            $counter = $null
            try { $counter = Get-StorageReliabilityCounter -PhysicalDisk $disk -ErrorAction Stop | Select-Object -First 1 } catch { }
            [pscustomobject]@{
                name = ([string]$disk.DeviceId + ' · ' + $disk.FriendlyName)
                bus = [string]$disk.BusType
                health = [string]$disk.HealthStatus
                counters = $null -ne $counter
                temperature = $counter.Temperature
                wear = $counter.Wear
                hours = $counter.PowerOnHours
                readErrors = $counter.ReadErrorsTotal
                writeErrors = $counter.WriteErrorsTotal
                uncorrectedRead = $counter.ReadErrorsUncorrected
                uncorrectedWrite = $counter.WriteErrorsUncorrected
            }
        })
        ConvertTo-Json -InputObject $rows -Compress
        """, token);

    internal static Task<FirmwareInventory> FirmwareAsync(CancellationToken token) => ReadJsonAsync<FirmwareInventory>("""
        $ErrorActionPreference = 'Stop'
        $board = Get-CimInstance Win32_BaseBoard | Select-Object -First 1
        $bios = Get-CimInstance Win32_BIOS | Select-Object -First 1
        [pscustomobject]@{
            manufacturer = $board.Manufacturer
            product = $board.Product
            revision = $board.Version
            bios = $bios.SMBIOSBIOSVersion
            date = $(if ($bios.ReleaseDate) { $bios.ReleaseDate.ToString('yyyy-MM-dd') })
            memory = @(Get-CimInstance Win32_PhysicalMemory | Select-Object DeviceLocator,PartNumber,ConfiguredClockSpeed)
        } | ConvertTo-Json -Depth 4 -Compress
        """, token);

    private static async Task<T> ReadJsonAsync<T>(string script, CancellationToken token)
    {
        var result = await PowerShellService.Instance.ExecuteScriptAsync(script + PowerShellService.AsciiJson, timeout: TimeSpan.FromSeconds(25), cancellationToken: token);
        token.ThrowIfCancellationRequested();
        if (!result.Success || string.IsNullOrWhiteSpace(result.Output)) throw new InvalidOperationException();
        return JsonSerializer.Deserialize<T>(result.Output, Fields) ?? throw new JsonException();
    }
}
