using System.Runtime.InteropServices;

namespace TweakHub.Services;

internal enum PoolPhase { Baseline, Workload, Recovery }
internal enum PoolFinding { NoGrowth, SuspectedGrowth, Inconclusive, Incomplete }

internal readonly record struct PoolCounters(double PagedMiB, double NonpagedMiB, double AvailableMiB, double CommitMiB, double CommitLimitMiB)
{
    internal double CommitPercent => CommitLimitMiB > 0 ? 100 * CommitMiB / CommitLimitMiB : 0;
}

internal readonly record struct PoolSample(TimeSpan Elapsed, PoolPhase Phase, PoolCounters? Counters);
internal readonly record struct PoolAssessment(PoolFinding Finding, double? BaselineMiB = null, double? RetainedMiB = null);

internal static class PoolDiagnostics
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(30);
    private const double MiB = 1024 * 1024;

    internal static TimeSpan MinimumDuration(PoolPhase phase) =>
        TimeSpan.FromSeconds(phase == PoolPhase.Baseline ? 30 : 60);

    // K32GetPerformanceInfo (psapi.h). The byte-size argument and pointer-sized page counts differ on x64 and x86.
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32GetPerformanceInfo(out PerformanceInformation info, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInformation
    {
        public uint Size;
        public nuint CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable;
        public nuint SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }

    internal static (PoolCounters? Counters, int Error) Read()
    {
        if (!K32GetPerformanceInfo(out var info, (uint)Marshal.SizeOf<PerformanceInformation>()))
            return (null, Marshal.GetLastPInvokeError());

        double pageMiB = (double)info.PageSize / MiB;
        return (new PoolCounters(info.KernelPaged * pageMiB, info.KernelNonpaged * pageMiB, info.PhysicalAvailable * pageMiB,
            info.CommitTotal * pageMiB, info.CommitLimit * pageMiB), 0);
    }

    internal static PoolAssessment Assess(IReadOnlyList<PoolSample> samples, bool paged = false)
    {
        double Level(PoolSample sample) => paged ? sample.Counters!.Value.PagedMiB : sample.Counters!.Value.NonpagedMiB;
        double Median(IEnumerable<PoolSample> window)
        {
            var levels = window.Select(Level).Order().ToArray();
            return (levels[(levels.Length - 1) / 2] + levels[levels.Length / 2]) / 2;
        }

        if (samples.Count < 2 || samples[0].Counters is null)
            return new(PoolFinding.Incomplete);

        for (var index = 1; index < samples.Count; index++)
        {
            var gap = samples[index].Elapsed - samples[index - 1].Elapsed;
            if (samples[index].Counters is null || gap <= TimeSpan.Zero || gap > Interval * 3 || samples[index].Phase < samples[index - 1].Phase)
                return new(PoolFinding.Incomplete);
        }

        var baseline = samples.Where(sample => sample.Phase == PoolPhase.Baseline).ToArray();
        var workload = samples.Where(sample => sample.Phase == PoolPhase.Workload).ToArray();
        var recovery = samples.Where(sample => sample.Phase == PoolPhase.Recovery).ToArray();
        if (!Sufficient(baseline, PoolPhase.Baseline) || !Sufficient(workload, PoolPhase.Workload) || !Sufficient(recovery, PoolPhase.Recovery))
            return new(PoolFinding.Incomplete);

        var startingLevel = Median(baseline);
        // Screen for a sustained change relative to this session. This is a noise floor, not a limit on healthy pool size.
        var change = Math.Max(16, startingLevel * 0.05);
        var finalLevel = Median(recovery.Skip(recovery.Length / 2));
        var retained = finalLevel - startingLevel;
        var baselineDrift = Math.Abs(Median(baseline.Take(baseline.Length / 2)) - Median(baseline.Skip(baseline.Length / 2)));
        if (baselineDrift > change)
            return new(PoolFinding.Inconclusive, startingLevel, retained);

        if (retained < change / 2)
            return new(PoolFinding.NoGrowth, startingLevel, retained);

        var split = workload.Length / 3;
        var first = Median(workload.Take(split));
        var middle = Median(workload.Skip(split).Take(split));
        var last = Median(workload.Skip(2 * split));
        var stayedElevated = retained >= change && Median(recovery.Take(recovery.Length / 2)) - startingLevel >= change;
        var didNotSettle = finalLevel >= last - change / 2;
        var roseAcrossWindows = middle - first >= change / 2 && last - middle >= change / 2;

        return new(stayedElevated && didNotSettle && roseAcrossWindows ? PoolFinding.SuspectedGrowth : PoolFinding.Inconclusive,
            startingLevel, retained);
    }

    private static bool Sufficient(PoolSample[] phase, PoolPhase kind) =>
        phase.Length >= 5 && phase[^1].Elapsed - phase[0].Elapsed >= MinimumDuration(kind);
}
