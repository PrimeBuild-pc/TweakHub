using System.IO;
using System.Text.Json;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class WorkshopTests
{
    // The script joins number and model with "·", which a console code page such as 850 turns into an invalid byte.
    [Test]
    public async Task DriveNamesSurviveTheConsoleCodePage()
    {
        // PowerShell gets a console of its own, so the two sides only disagree when this one is not on the same code page.
        var encoding = Console.OutputEncoding;
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        try
        {
            var disks = await WorkshopDiagnostics.DisksAsync(CancellationToken.None);
            Assert.That(disks.Select(disk => disk.Name), Has.All.Contains(" · "));
        }
        finally { Console.OutputEncoding = encoding; }
    }

    [Test]
    public void ReadsCapFrameXRunsIndividuallyAndDropsInvalidSamples()
    {
        var path = Path.GetTempFileName();
        try
        {
            var json = JsonSerializer.Serialize(new
            {
                Info = new { ProcessName = "game.exe", GPUDriverVersion = "1.2" },
                Runs = new[]
                {
                    new { CaptureData = new { MsBetweenPresents = Enumerable.Repeat(16d, 94).Concat(Enumerable.Repeat(32d, 6)).Append(0).ToArray() } },
                    new { CaptureData = new { MsBetweenPresents = Enumerable.Repeat(20d, 100).ToArray() } }
                }
            });
            File.WriteAllText(path, json);
            var capture = FrameCaptureService.Read(path);
            Assert.Multiple(() =>
            {
                Assert.That(capture.Process, Is.EqualTo("game.exe"));
                Assert.That(capture.Driver, Is.EqualTo("1.2"));
                Assert.That(capture.Runs, Has.Length.EqualTo(2));
                Assert.That(capture.Runs[0].Frames, Is.EqualTo(100));
                Assert.That(capture.Runs[0].Median, Is.EqualTo(16));
                Assert.That(capture.Runs[0].P95, Is.EqualTo(32));
                Assert.That(capture.Runs[1].Fps, Is.EqualTo(50));
            });

            File.WriteAllText(path, """{"Runs":[{"CaptureData":{"MsBetweenPresents":[16,0,17]}}]}""");
            Assert.That(() => FrameCaptureService.Read(path), Throws.TypeOf<InvalidDataException>());
        }
        finally { File.Delete(path); }
    }

    [TestCase(999, false)]
    [TestCase(1000, true)]
    [TestCase(1001, true)]
    public void LowFpsUsesTheSlowestFramesAndNeedsAThousandForTheTenthOfAPercent(int frames, bool hasLow01)
    {
        var path = Path.GetTempFileName();
        try
        {
            // Slowest first, so the metric cannot depend on capture order. 1001 frames round up to 11 and 2 slow frames.
            var times = new[] { 100d, 50d }.Concat(Enumerable.Repeat(40d, 9)).Concat(Enumerable.Repeat(10d, frames - 11)).ToArray();
            File.WriteAllText(path, JsonSerializer.Serialize(new { Runs = new[] { new { CaptureData = new { MsBetweenPresents = times } } } }));
            var run = FrameCaptureService.Read(path).Runs[0];

            var expected1 = frames == 1001 ? 1000 / ((100 + 50 + 9 * 40) / 11d) : 1000 / ((100 + 50 + 8 * 40) / 10d);
            Assert.That(run.Low1, Is.EqualTo(expected1).Within(1e-9));
            if (!hasLow01) Assert.That(run.Low01, Is.Null);
            else Assert.That(run.Low01, Is.EqualTo(frames == 1001 ? 1000 / 75d : 10).Within(1e-9));
        }
        finally { File.Delete(path); }
    }

    [Test]
    public void ComparisonsSavedWithoutLowsStayUnavailableInsteadOfZero()
    {
        var saved = JsonSerializer.Deserialize<FrameComparison>("""
            {"Fingerprint":"f","Scene":"s","Settings":"g","Resolution":"r","After":[],
             "Before":[{"Name":"a.json","Process":"game.exe","Driver":"1","Runs":[{"Frames":1200,"Seconds":20,"Fps":60,"Median":16,"P95":20,"P99":25}]}]}
            """)!;
        var old = saved.Before[0].Runs;
        FrameRun[] current = [old[0] with { Low1 = 40, Low01 = 30 }];
        FrameRun[] faster = [old[0] with { Low1 = 45, Low01 = 33 }];

        Assert.Multiple(() =>
        {
            Assert.That(old[0].Low1, Is.Null);
            Assert.That(old[0].Low01, Is.Null);
            Assert.That(FrameCaptureService.LowDelta(old, current, r => r.Low1), Is.Null);
            Assert.That(FrameCaptureService.LowDelta(current, [.. faster, .. old], r => r.Low01), Is.Null);
            Assert.That(FrameCaptureService.LowDelta(current, faster, r => r.Low1), Is.EqualTo(5));
            Assert.That(FrameCaptureService.LowDelta(current, faster, r => r.Low01), Is.EqualTo(3));
        });
    }

    [Test]
    public void StartupDiffDistinguishesLocationAndChangesAtSameRegistration()
    {
        static StartupSnapshotEntry At(string location, string command) =>
            new("Run", location, "Updater", command, "", "", "", true, false, "");
        var original = new StartupSnapshot(DateTimeOffset.Now, false, [At("HKCU", "old"), At("HKLM", "unchanged")]);
        var current = original with { Entries = [At("HKCU", "new"), At("HKLM", "unchanged"), At("Other", "added")] };
        var changes = StartupSnapshotService.Compare(original, current);
        Assert.Multiple(() =>
        {
            Assert.That(changes, Has.Length.EqualTo(2));
            Assert.That(changes.Single(c => c.Kind == "StartupChanged").Before!.Command, Is.EqualTo("old"));
            Assert.That(changes.Single(c => c.Kind == "StartupChanged").After!.Command, Is.EqualTo("new"));
            Assert.That(changes.Single(c => c.Kind == "StartupAdded").After!.Location, Is.EqualTo("Other"));
            Assert.That(() => StartupSnapshotService.Compare(original, current with { Elevated = true }), Throws.ArgumentException);
        });
    }

    [Test]
    public void NvidiaSamplePreservesUnsupportedFieldsWithoutReplacingThemWithZero()
    {
        var sample = GpuSessionService.ParseNvidiaSample(DateTimeOffset.Now, "0, 52, [N/A], 1, 16, 4, 16, 0x0000000000000024");
        Assert.That(sample, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(sample!.Load, Is.Zero);
            Assert.That(sample.Clock, Is.Null);
            Assert.That(sample.Temp, Is.EqualTo(52));
            Assert.That(sample.Reasons, Is.EqualTo(0x24u));
            Assert.That(GpuSessionService.ParseNvidiaSample(DateTimeOffset.Now, "GPU unavailable"), Is.Null);
        });
    }
}
