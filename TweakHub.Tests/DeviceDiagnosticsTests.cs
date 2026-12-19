using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class DeviceDiagnosticsTests
{
    [Test]
    public void MergesSamplesEventsAndMarkersInTimestampOrder()
    {
        var start = DateTimeOffset.UnixEpoch;
        var cpu = new InterruptSample(start.AddSeconds(3), "0,12", 0, 0, 50, 25);
        var entry = new DeviceEventSample(start.AddSeconds(1), "Microsoft-Windows-Kernel-PnP", 219);
        var marker = start.AddSeconds(2);
        var capture = new DeviceDiagnosticCapture([cpu], [entry], true, false);

        Assert.That(DeviceDiagnostics.Timeline(capture, [marker]).ToList(), Is.EqualTo(new DeviceDiagnosticRow[]
        {
            new(entry.Time, Event: entry),
            new(marker),
            new(cpu.Time, Interrupts: cpu)
        }));
    }
}
