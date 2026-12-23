using System.Text.Json;

namespace TweakHub.Services;

internal sealed record InterruptSample(DateTimeOffset Time, string Cpu, uint Dpc, uint Isr, uint Interrupts, uint Queued);
internal sealed record DeviceEventSample(DateTimeOffset Time, string Provider, int Id);
internal sealed record DeviceDiagnosticCapture(InterruptSample[] Samples, DeviceEventSample[] Events, bool EventsReadable, bool EventsTruncated);
internal sealed record DeviceDiagnosticRow(DateTimeOffset Time, InterruptSample? Interrupts = null, DeviceEventSample? Event = null);

internal static class DeviceDiagnostics
{
    internal const int SampleCount = 15;
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(45);

    // WMI returns localized-Windows-independent counters. A failing read leaves a gap instead of recording zero activity.
    internal static string CaptureScript(int sampleCount) => $$"""
        $started = [DateTime]::UtcNow
        $samples = @(for ($i = 0; $i -lt {{sampleCount}}; $i++) {
            Start-Sleep -Seconds 1
            try {
                $cpus = @(Get-CimInstance Win32_PerfFormattedData_Counters_ProcessorInformation -OperationTimeoutSec 3 -ErrorAction Stop |
                    Where-Object { $_.Name -match '^\d+,\d+$' })
                if ($cpus.Count -gt 0) {
                    $cpu = $cpus | Sort-Object -Property @{ Expression = { [long]$_.PercentDPCTime + [long]$_.PercentInterruptTime }; Descending = $true },
                        @{ Expression = { $_.InterruptsPerSec }; Descending = $true }, Name | Select-Object -First 1
                    [pscustomobject]@{
                        Time = [DateTime]::UtcNow.ToString('o')
                        Cpu = $cpu.Name
                        Dpc = $cpu.PercentDPCTime
                        Isr = $cpu.PercentInterruptTime
                        Interrupts = $cpu.InterruptsPerSec
                        Queued = $cpu.DPCsQueuedPersec
                    }
                }
            } catch {}
        })
        $ended = [DateTime]::UtcNow
        $eventLogReadable = $true
        $events = @(try {
            $filter = "*[System[(Provider[@Name='Microsoft-Windows-Kernel-PnP'] or Provider[@Name='Microsoft-Windows-DriverFrameworks-UserMode']) and TimeCreated[@SystemTime >= '$($started.ToString('o'))' and @SystemTime <= '$($ended.ToString('o'))']]]"
            Get-WinEvent -LogName System -FilterXPath $filter -MaxEvents 65 -ErrorAction Stop | ForEach-Object {
                [pscustomobject]@{
                    Time = $_.TimeCreated.ToUniversalTime().ToString('o')
                    Provider = $_.ProviderName
                    Id = $_.Id
                }
            }
        } catch {
            if ($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound,*') { $eventLogReadable = $false }
        })
        [pscustomobject]@{
            Samples = $samples
            Events = @($events | Select-Object -First 64)
            EventsReadable = $eventLogReadable
            EventsTruncated = ($events.Count -gt 64)
        } | ConvertTo-Json -Depth 4 -Compress
        """;

    public static async Task<DeviceDiagnosticCapture?> CaptureAsync(CancellationToken cancellationToken)
    {
        var result = await PowerShellService.Instance.ExecuteScriptAsync(CaptureScript(SampleCount),
            timeout: Timeout, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!result.Success || string.IsNullOrWhiteSpace(result.Output)) return null;

        var capture = JsonSerializer.Deserialize<DeviceDiagnosticCapture>(result.Output);
        return capture is { Samples: not null, Events: not null } ? capture : null;
    }

    internal static IEnumerable<DeviceDiagnosticRow> Timeline(DeviceDiagnosticCapture capture, IEnumerable<DateTimeOffset> markers) =>
        capture.Samples.Select(sample => new DeviceDiagnosticRow(sample.Time, Interrupts: sample))
            .Concat(capture.Events.Select(entry => new DeviceDiagnosticRow(entry.Time, Event: entry)))
            .Concat(markers.Select(mark => new DeviceDiagnosticRow(mark)))
            .OrderBy(row => row.Time);
}
