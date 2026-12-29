using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using NUnit.Framework;
using TweakHub.Services;
using TweakHub.Views;

namespace TweakHub.Tests;

public class LatencyTests
{
    private const ulong Kernel = 0xFFFF_F800_0000_0000;

    [Test]
    public void RoutinesAreAttributedToTheImageThatContainsThem()
    {
        var aggregator = new LatencyAggregator();
        aggregator.Add(Kernel + 0x10, 0, 1.0);        // first byte range of a.sys, reported before its image
        aggregator.AddImage(Kernel, 0x1000, @"C:\d\a.sys");
        aggregator.AddImage(Kernel + 0x2000, 0x1000, @"C:\d\b.sys");
        aggregator.Add(Kernel, 1, 3.0);               // at the base
        aggregator.Add(Kernel + 0xFFF, 1, 0.5);       // last byte
        aggregator.Add(Kernel + 0x2800, 2, 2.0);
        aggregator.Add(Kernel + 0x1000, 3, 0.25);     // gap between the images
        aggregator.Add(Kernel - 1, 3, 0.25);          // below every image

        var rows = aggregator.Build(durationMs: 1000, cpuCount: 4);

        Assert.That(rows.Select(row => row.FileName), Is.EqualTo(new[] { "a.sys", "b.sys", null }));
        var first = rows[0];
        Assert.Multiple(() =>
        {
            Assert.That(first.TotalMs, Is.EqualTo(4.5));
            Assert.That(first.Count, Is.EqualTo(3));
            Assert.That(first.LongestMicroseconds, Is.EqualTo(3000));
            Assert.That(first.Cpus, Is.EqualTo(new[] { 0, 1 }));
            Assert.That(first.CpuSharePercent, Is.EqualTo(4.5 * 100 / 4000).Within(1e-9));
            Assert.That(rows[2].Count, Is.EqualTo(2));
        });
    }

    [Test]
    public void SameFileLoadedTwiceIsOneRow()
    {
        var aggregator = new LatencyAggregator();
        aggregator.AddImage(Kernel, 0x100, @"C:\d\a.sys");
        aggregator.AddImage(Kernel + 0x1000, 0x100, @"C:\D\A.SYS");
        aggregator.Add(Kernel, 0, 1);
        aggregator.Add(Kernel + 0x1000, 0, 1);

        Assert.That(aggregator.Build(100, 1).Single().Count, Is.EqualTo(2));
    }

    [Test]
    public void EmptyTraceHasNoRows() => Assert.That(new LatencyAggregator().Build(0, 0), Is.Empty);

    [TestCase(@"\??\C:\Windows\x.sys", @"C:\Windows\x.sys")]
    [TestCase(@"\SystemRoot\System32\drivers\x.sys", @"C:\Windows\System32\drivers\x.sys")]
    [TestCase(@"system32\x.sys", @"C:\Windows\system32\x.sys")]
    [TestCase(@"D:\drv\x.sys", @"D:\drv\x.sys")]
    public void KernelPathsBecomeFilePaths(string reported, string expected) =>
        Assert.That(LatencyAggregator.NormalizePath(reported, @"C:\Windows"), Is.EqualTo(expected));

    [Test]
    public void ProcessorListIsShortenedIntoRanges() =>
        Assert.That(DriverLatencyView.FormatCpus([0, 1, 2, 3, 6, 8, 9]), Is.EqualTo("0-3, 6, 8-9"));

    /// <summary>Records a real kernel trace: dotnet test --filter Name~RealTrace from an elevated shell.</summary>
    [Test, Explicit("Needs administrator rights and traces the live system")]
    public async Task RealTraceAttributesTimeAndLeavesNoSession()
    {
        var report = await LatencyTraceService.MeasureAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        TestContext.Progress.WriteLine($"{report.Seconds:0.0} s, {report.Drivers.Count} drivers, {report.EventsLost} events lost");
        foreach (var driver in report.Drivers.Take(15))
        {
            var (product, company) = LatencyTraceService.Publisher(driver.Path);
            TestContext.Progress.WriteLine($"{driver.FileName ?? "(unknown)"} | {driver.TotalMs:0.00} ms | {driver.CpuSharePercent:0.000} % | {driver.Count} | "
                + $"{driver.LongestMicroseconds:0.0} us | {DriverLatencyView.FormatCpus(driver.Cpus)} | {product} | {company} | {driver.Path}");
        }
        Assert.That(report.Drivers, Is.Not.Empty);
        Assert.That(report.Drivers.Where(driver => driver.Path is not null).Sum(driver => driver.Count),
            Is.GreaterThan(report.Drivers.Sum(driver => driver.Count) * 0.95), "Most events must map to a driver");
        Assert.That(SessionExists, Is.False, "after completion");

        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var cancelled = false;
        try { await LatencyTraceService.MeasureAsync(TimeSpan.FromSeconds(30), cancel.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        Assert.That(cancelled, Is.True);
        Assert.That(SessionExists, Is.False, "after cancel");

        var running = LatencyTraceService.MeasureAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
        await Task.Delay(2000);
        Assert.That(SessionExists, Is.True, "while measuring");
        LatencyTraceService.StopActive(); // what App.OnExit does
        Assert.That((await running).Seconds, Is.LessThan(10));
        Assert.That(SessionExists, Is.False, "after StopActive");

        // A session nobody owns, as a killed TweakHub would leave.
        var stale = new TraceEventSession(LatencyTraceService.SessionName) { StopOnDispose = false };
        stale.EnableKernelProvider(KernelTraceEventParser.Keywords.ImageLoad);
        stale.Dispose();
        Assert.That(SessionExists, Is.True, "stale session left");
        LatencyTraceService.StopStale();
        Assert.That(SessionExists, Is.False, "after StopStale");
    }

    private static bool SessionExists => TraceEventSession.GetActiveSessionNames().Contains(LatencyTraceService.SessionName);
}
