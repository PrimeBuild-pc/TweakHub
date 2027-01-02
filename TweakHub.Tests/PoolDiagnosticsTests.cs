using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class PoolDiagnosticsTests
{
    [Test]
    public void ReadsNativeWindowsCountersWithPageConversion()
    {
        var (counters, error) = PoolDiagnostics.Read();

        Assert.That(counters, Is.Not.Null, $"GetPerformanceInfo returned error {error}");
        Assert.Multiple(() =>
        {
            Assert.That(counters!.Value.NonpagedMiB, Is.GreaterThan(0));
            Assert.That(counters.Value.PagedMiB, Is.GreaterThan(0));
            Assert.That(counters.Value.AvailableMiB, Is.GreaterThanOrEqualTo(0));
            Assert.That(counters.Value.CommitLimitMiB, Is.GreaterThan(0));
        });
    }

    [Test]
    public void WorkloadSpikeThatSettlesShowsNoSustainedGrowth()
    {
        var report = PoolDiagnostics.Assess(Recording(
            _ => 400, index => index is 5 or 6 ? 825 : 408, index => index < 3 ? 430 : 404));

        Assert.Multiple(() =>
        {
            Assert.That(report.Finding, Is.EqualTo(PoolFinding.NoGrowth));
            Assert.That(report.RetainedMiB, Is.EqualTo(4));
        });
    }

    [Test]
    public void LargeStablePoolIsNotASuspect()
    {
        var report = PoolDiagnostics.Assess(Recording(_ => 3500, _ => 3510, _ => 3507));
        Assert.That(report.Finding, Is.EqualTo(PoolFinding.NoGrowth));
    }

    [Test]
    public void RepeatedGrowthThatRemainsAtIdleIsOnlySuspected()
    {
        var report = PoolDiagnostics.Assess(Recording(_ => 400, index => 400 + 10 * index, _ => 519));

        Assert.Multiple(() =>
        {
            Assert.That(report.Finding, Is.EqualTo(PoolFinding.SuspectedGrowth));
            Assert.That(report.BaselineMiB, Is.EqualTo(400));
            Assert.That(report.RetainedMiB, Is.EqualTo(119));
        });
    }

    [Test]
    public void SinglePersistentRiseIsInconclusive()
    {
        var report = PoolDiagnostics.Assess(Recording(_ => 400, _ => 535, _ => 530));
        Assert.That(report.Finding, Is.EqualTo(PoolFinding.Inconclusive));
    }

    [Test]
    public void UnstableBaselineIsInconclusive()
    {
        var report = PoolDiagnostics.Assess(Recording(index => 400 + 10 * index, index => 470 + 10 * index, _ => 580));
        Assert.That(report.Finding, Is.EqualTo(PoolFinding.Inconclusive));
    }

    [Test]
    public void NullSamplesAndLongGapsAreIncomplete()
    {
        var failed = Recording(_ => 400, index => 400 + 10 * index, _ => 519);
        var gap = failed.Where(sample => sample.Elapsed.TotalSeconds is not (15 or 20 or 25)).ToArray();
        failed[10] = failed[10] with { Counters = null };

        Assert.Multiple(() =>
        {
            Assert.That(PoolDiagnostics.Assess(failed).Finding, Is.EqualTo(PoolFinding.Incomplete));
            Assert.That(PoolDiagnostics.Assess(gap).Finding, Is.EqualTo(PoolFinding.Incomplete));
            Assert.That(PoolDiagnostics.Assess(failed.Take(7).ToArray()).Finding, Is.EqualTo(PoolFinding.Incomplete));
        });
    }

    [Test]
    public void PagedPoolIsAssessedOnItsOwnReadings()
    {
        var samples = Recording(_ => 400, _ => 405, _ => 402)
            .Select((sample, index) => sample with { Counters = sample.Counters!.Value with { PagedMiB = 300 + 8 * Math.Min(index, 19) } })
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(PoolDiagnostics.Assess(samples).Finding, Is.EqualTo(PoolFinding.NoGrowth));
            Assert.That(PoolDiagnostics.Assess(samples, paged: true).RetainedMiB, Is.GreaterThan(0));
        });
    }

    private static PoolSample[] Recording(Func<int, double> baseline, Func<int, double> workload, Func<int, double> recovery) =>
        Phase(0, PoolPhase.Baseline, 7, baseline)
            .Concat(Phase(35, PoolPhase.Workload, 13, workload))
            .Concat(Phase(100, PoolPhase.Recovery, 13, recovery)).ToArray();

    private static IEnumerable<PoolSample> Phase(int start, PoolPhase phase, int count, Func<int, double> reading) =>
        Enumerable.Range(0, count).Select(index => new PoolSample(TimeSpan.FromSeconds(start + index * 5), phase,
            new PoolCounters(280, reading(index), 5000, 12000, 23000)));
}
