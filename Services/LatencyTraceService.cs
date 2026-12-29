using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Session;

namespace TweakHub.Services;

internal sealed record LatencyReport(IReadOnlyList<DriverLatency> Drivers, double Seconds, int EventsLost);

/// <summary>
/// Read-only kernel ETW trace of DPCs and interrupts per driver. Needs an administrator. The session lives in the kernel,
/// so it is stopped on completion, cancellation, error and app exit, and a leftover one is stopped at the next start.
/// </summary>
internal static class LatencyTraceService
{
    internal const string SessionName = "TweakHub-DriverLatency";
    private static readonly object Gate = new();
    private static TraceEventSession? _active;
    private static bool _running;

    public static async Task<LatencyReport> MeasureAsync(TimeSpan duration, CancellationToken cancellation)
    {
        lock (Gate)
        {
            if (_running) throw new InvalidOperationException("A measurement is already running.");
            _running = true;
        }
        try
        {
            return await Task.Run(() => RunAsync(duration, cancellation), cancellation);
        }
        finally
        {
            lock (Gate) _running = false;
        }
    }

    /// <summary>Stops the running trace; safe to call at any time.</summary>
    public static void StopActive()
    {
        lock (Gate) _active?.Stop(noThrow: true);
    }

    /// <summary>Stops a session left behind by a TweakHub that was killed while measuring.</summary>
    public static void StopStale()
    {
        lock (Gate)
        {
            if (_running || !TraceEventSession.GetActiveSessionNames().Contains(SessionName)) return;
            using var stale = new TraceEventSession(SessionName, TraceEventSessionOptions.Attach);
            stale.Stop(noThrow: true);
        }
    }

    private static async Task<LatencyReport> RunAsync(TimeSpan duration, CancellationToken cancellation)
    {
        StopStale();
        var aggregator = new LatencyAggregator();
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        using var session = new TraceEventSession(SessionName) { StopOnDispose = true, BufferSizeMB = 64 };
        try
        {
            lock (Gate) _active = session;
            session.EnableKernelProvider(KernelTraceEventParser.Keywords.DeferedProcedureCalls
                | KernelTraceEventParser.Keywords.Interrupt
                | KernelTraceEventParser.Keywords.ImageLoad);

            var kernel = session.Source.Kernel;
            void Dpc(DPCTraceData data) => aggregator.Add(data.Routine, data.ProcessorNumber, data.ElapsedTimeMSec);
            kernel.PerfInfoDPC += Dpc;
            kernel.PerfInfoTimerDPC += Dpc;
            kernel.PerfInfoThreadedDPC += Dpc;
            kernel.PerfInfoISR += data => aggregator.Add(data.Routine, data.ProcessorNumber, data.ElapsedTimeMSec);
            // Loads during the trace plus the list of already loaded images Windows adds at its start or end.
            kernel.ImageGroup += data =>
            {
                // Drivers live in the upper half of the address space; user-mode images are irrelevant here.
                if (data.ImageBase >= 0xFFFF_0000_0000_0000)
                    aggregator.AddImage(data.ImageBase, (ulong)data.ImageSize, LatencyAggregator.NormalizePath(data.FileName, windows));
            };

            var lost = 0;
            var elapsed = Stopwatch.StartNew();
            var processing = Task.Run(() => session.Source.Process(), CancellationToken.None);
            try
            {
                await Task.WhenAny(Task.Delay(duration, cancellation), processing);
            }
            finally
            {
                elapsed.Stop();
                // Asked while the session still exists; it is already gone after StopActive or an outside stop.
                try { lost = session.EventsLost; }
                catch (COMException) { }
                session.Stop(noThrow: true);
                await processing;
            }
            cancellation.ThrowIfCancellationRequested();
            return new LatencyReport(
                aggregator.Build(elapsed.Elapsed.TotalMilliseconds, Environment.ProcessorCount),
                elapsed.Elapsed.TotalSeconds,
                lost);
        }
        finally
        {
            lock (Gate) _active = null;
        }
    }

    /// <summary>Product and company from the driver's version information; empty when the file cannot be read.</summary>
    public static (string Product, string Company) Publisher(string? path)
    {
        try
        {
            if (path is null || !File.Exists(path)) return (string.Empty, string.Empty);
            var info = FileVersionInfo.GetVersionInfo(path);
            return (info.ProductName?.Trim() ?? string.Empty, info.CompanyName?.Trim() ?? string.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (string.Empty, string.Empty);
        }
    }
}
