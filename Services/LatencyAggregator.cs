using System.IO;

namespace TweakHub.Services;

/// <summary>DPC and interrupt time of one driver over a measurement. <see cref="Path"/> is null for unmapped routines.</summary>
internal sealed record DriverLatency(
    string? Path, double TotalMs, double CpuSharePercent, long Count, double LongestMicroseconds, IReadOnlyList<int> Cpus)
{
    public string? FileName => Path is null ? null : System.IO.Path.GetFileName(Path);
}

/// <summary>
/// Sums routine executions by address and attributes them to loaded driver images. Addresses are mapped only at the end,
/// so an image reported after the first events of its routines still counts.
/// </summary>
internal sealed class LatencyAggregator
{
    private sealed class Stats
    {
        public double TotalMs, LongestMs;
        public long Count;
        public readonly HashSet<int> Cpus = [];

        public void Merge(Stats other)
        {
            TotalMs += other.TotalMs;
            LongestMs = Math.Max(LongestMs, other.LongestMs);
            Count += other.Count;
            Cpus.UnionWith(other.Cpus);
        }
    }

    private readonly Dictionary<ulong, Stats> _routines = [];
    private readonly SortedDictionary<ulong, (ulong Size, string Path)> _images = [];

    public void AddImage(ulong imageBase, ulong size, string path)
    {
        if (size > 0 && path.Length > 0) _images[imageBase] = (size, path);
    }

    public void Add(ulong routine, int cpu, double milliseconds)
    {
        if (!_routines.TryGetValue(routine, out var stats)) _routines[routine] = stats = new Stats();
        var time = Math.Max(0, milliseconds);
        stats.TotalMs += time;
        stats.LongestMs = Math.Max(stats.LongestMs, time);
        stats.Count++;
        stats.Cpus.Add(cpu);
    }

    /// <summary>One row per driver, longest total first. The share is of the time of all logical processors.</summary>
    public IReadOnlyList<DriverLatency> Build(double durationMs, int cpuCount)
    {
        var bases = _images.Keys.ToArray();
        var drivers = new Dictionary<string, Stats>(StringComparer.OrdinalIgnoreCase);
        foreach (var (address, routine) in _routines)
        {
            var path = Resolve(bases, address) ?? string.Empty;
            if (!drivers.TryGetValue(path, out var stats)) drivers[path] = stats = new Stats();
            stats.Merge(routine);
        }
        var capacity = durationMs * Math.Max(1, cpuCount);
        return drivers
            .Select(driver => new DriverLatency(
                driver.Key.Length == 0 ? null : driver.Key,
                driver.Value.TotalMs,
                capacity > 0 ? driver.Value.TotalMs * 100 / capacity : 0,
                driver.Value.Count,
                driver.Value.LongestMs * 1000,
                driver.Value.Cpus.Order().ToArray()))
            .OrderByDescending(driver => driver.TotalMs)
            .ToList();
    }

    private string? Resolve(ulong[] bases, ulong address)
    {
        var index = Array.BinarySearch(bases, address);
        if (index < 0) index = ~index - 1;
        if (index < 0) return null;
        var image = _images[bases[index]];
        return address - bases[index] < image.Size ? image.Path : null;
    }

    /// <summary>Turns the forms the kernel reports for a driver into a path that can be opened.</summary>
    public static string NormalizePath(string path, string windows)
    {
        if (path.StartsWith(@"\??\", StringComparison.Ordinal)) return path[4..];
        if (path.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) return Path.Join(windows, path[12..]);
        if (path.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase)) return Path.Join(windows, path);
        return path;
    }
}
