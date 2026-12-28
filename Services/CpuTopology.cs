using System.Runtime.InteropServices;

namespace TweakHub.Services;

/// <param name="SchedulingClass">Windows' own rank inside an efficiency class (higher = preferred by the scheduler); 0 when unknown.</param>
internal sealed record LogicalCpu(int Index, int Core, byte EfficiencyClass, byte SchedulingClass = 0);

/// <summary>One level-3 cache: the group-0 CPUs that share it and its size.</summary>
internal sealed record CacheGroup(ulong Mask, long Bytes);

internal static class CpuTopology
{
    [DllImport("kernel32.dll")]
    private static extern ushort GetActiveProcessorGroupCount();
    [DllImport("kernel32.dll")]
    private static extern uint GetActiveProcessorCount(ushort group);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(int relationship, IntPtr buffer, ref int length);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemCpuSetInformation(byte[]? information, int length, out int returned, IntPtr process, uint flags);

    // AssignmentSetOverride has no processor-group selector in this editor. Never truncate a multi-group machine.
    public static bool Supported => Environment.Is64BitProcess && GetActiveProcessorGroupCount() == 1;
    public static int Count => Supported ? checked((int)GetActiveProcessorCount(0)) : 0;
    public static ulong AllowedMask => Read().Aggregate(0UL, (mask, cpu) => mask | 1UL << cpu.Index);

    public static IReadOnlyList<LogicalCpu> Read()
    {
        if (!Supported) return [];
        var length = 0;
        GetLogicalProcessorInformationEx(0, IntPtr.Zero, ref length); // RelationProcessorCore
        if (length <= 0) return [];
        var pointer = Marshal.AllocHGlobal(length);
        try
        {
            if (!GetLogicalProcessorInformationEx(0, pointer, ref length)) return [];
            var bytes = new byte[length];
            Marshal.Copy(pointer, bytes, 0, length);
            return WithSchedulingClasses(Parse(bytes), ReadCpuSets());
        }
        finally { Marshal.FreeHGlobal(pointer); }
    }

    private static byte[] ReadCpuSets()
    {
        GetSystemCpuSetInformation(null, 0, out var length, IntPtr.Zero, 0);
        if (length <= 0) return [];
        var buffer = new byte[length];
        return GetSystemCpuSetInformation(buffer, length, out var returned, IntPtr.Zero, 0) ? buffer[..Math.Min(returned, length)] : [];
    }

    /// <summary>
    /// Adds the SchedulingClass of SYSTEM_CPU_SET_INFORMATION. Microsoft documents the field without a meaning; it is used only
    /// as an order, so a CPU without one (older Windows, unexpected data) leaves every CPU at 0 and changes nothing.
    /// </summary>
    internal static IReadOnlyList<LogicalCpu> WithSchedulingClasses(IReadOnlyList<LogicalCpu> cpus, byte[] cpuSets)
    {
        var classes = new Dictionary<int, byte>();
        for (var offset = 0; offset + 8 <= cpuSets.Length;)
        {
            var size = BitConverter.ToInt32(cpuSets, offset);
            if (size < 8 || size > cpuSets.Length - offset) return cpus;
            // Type at 4 (0 = CpuSetInformation), Group at 12, LogicalProcessorIndex at 14, SchedulingClass at 20.
            if (BitConverter.ToInt32(cpuSets, offset + 4) == 0 && size >= 21 && BitConverter.ToUInt16(cpuSets, offset + 12) == 0)
                classes[cpuSets[offset + 14]] = cpuSets[offset + 20];
            offset += size;
        }
        return cpus.All(cpu => classes.ContainsKey(cpu.Index))
            ? cpus.Select(cpu => cpu with { SchedulingClass = classes[cpu.Index] }).ToList() : cpus;
    }

    /// <summary>Level-3 caches of group 0; several on dual-CCD CPUs, with the 3D V-Cache one larger.</summary>
    public static IReadOnlyList<CacheGroup> ReadL3()
    {
        if (!Supported) return [];
        var length = 0;
        GetLogicalProcessorInformationEx(2, IntPtr.Zero, ref length); // RelationCache
        if (length <= 0) return [];
        var pointer = Marshal.AllocHGlobal(length);
        try
        {
            if (!GetLogicalProcessorInformationEx(2, pointer, ref length)) return [];
            var bytes = new byte[length];
            Marshal.Copy(pointer, bytes, 0, length);
            return ParseL3(bytes);
        }
        finally { Marshal.FreeHGlobal(pointer); }
    }

    internal static IReadOnlyList<CacheGroup> ParseL3(byte[] buffer)
    {
        var groups = new List<CacheGroup>();
        for (var offset = 0; offset + 8 <= buffer.Length;)
        {
            var size = BitConverter.ToInt32(buffer, offset + 4);
            if (size < 8 || size > buffer.Length - offset) return [];
            // CACHE_RELATIONSHIP: Level at 8, CacheSize at 12, Type at 16 (0 = unified), GroupMask at 40.
            if (BitConverter.ToInt32(buffer, offset) == 2 && size >= 56 && buffer[offset + 8] == 3
                && BitConverter.ToInt32(buffer, offset + 16) == 0 && BitConverter.ToUInt16(buffer, offset + 48) == 0)
                groups.Add(new CacheGroup(BitConverter.ToUInt64(buffer, offset + 40), BitConverter.ToUInt32(buffer, offset + 12)));
            offset += size;
        }
        return groups;
    }

    internal static IReadOnlyList<LogicalCpu> Parse(byte[] buffer)
    {
        var cpus = new List<LogicalCpu>();
        var core = 0;
        for (var offset = 0; offset + 8 <= buffer.Length;)
        {
            var size = BitConverter.ToInt32(buffer, offset + 4);
            if (size < 8 || size > buffer.Length - offset) return [];
            if (BitConverter.ToInt32(buffer, offset) == 0)
            {
                if (size < 48 || BitConverter.ToUInt16(buffer, offset + 30) != 1 || BitConverter.ToUInt16(buffer, offset + 40) != 0) return [];
                var mask = BitConverter.ToUInt64(buffer, offset + 32);
                cpus.AddRange(Enumerable.Range(0, 64).Where(index => (mask & 1UL << index) != 0)
                    .Select(index => new LogicalCpu(index, core, buffer[offset + 9])));
                core++;
            }
            offset += size;
            if (offset == buffer.Length) return cpus.OrderBy(cpu => cpu.Index).ToList();
        }
        return [];
    }
}
