using System.Globalization;
using System.IO;
using System.Xml;
using System.Xml.Linq;
using TweakHub.Localization;

namespace TweakHub.Services;

public sealed record BatteryPack(string Name, string Manufacturer, string Chemistry, int DesignCapacity, int FullCapacity, int? Cycles)
{
    public double Health => 100.0 * FullCapacity / DesignCapacity;
}

/// <summary>One row of the Windows battery history: a week, or a day for the most recent ones. Energy is in mWh.</summary>
public sealed record BatteryPeriod(DateTime Start, DateTime End, int DesignCapacity, int FullCapacity, int? Cycles,
    TimeSpan ActiveOnBattery, TimeSpan StandbyOnBattery, TimeSpan PluggedIn, long ActiveEnergy, long StandbyEnergy)
{
    public double Health => 100.0 * FullCapacity / DesignCapacity;

    /// <summary>Hours a full charge lasted at this period's consumption; null when the PC was barely used on battery.</summary>
    public double? RuntimeHours => ActiveOnBattery.TotalMinutes >= 30 && ActiveEnergy > 0
        ? FullCapacity * ActiveOnBattery.TotalHours / ActiveEnergy
        : null;
}

/// <summary>The charge level between two power events of the last days.</summary>
public sealed record BatterySample(DateTime Start, DateTime End, bool PluggedIn, double Level, double EndLevel);

/// <summary>Windows settings that decide how long a laptop lasts away from the charger.</summary>
public sealed record BatterySettings(bool HibernationOff, bool PowerThrottlingOff, bool HighMinimumCpu, bool UsbSuspendOff);

public enum BatteryFindingLevel { Good, Info, Warning, Critical }

public sealed record BatteryFinding(string Id, BatteryFindingLevel Level, params object[] Values)
{
    public string Title => L.Get($"Battery:Finding{Id}");
    public string Text => L.Format($"Battery:Finding{Id}Text", Values);
}

/// <summary>What <c>powercfg /batteryreport /xml</c> knows, plus the figures Windows' own page does not work out.</summary>
public sealed class BatteryReport
{
    // Windows accepts at most 14 days for the detailed part; the capacity history goes back to the installation anyway.
    private const int DetailDays = 14;
    private const int MinimumProjectionDays = 60;

    public required DateTime Created { get; init; }
    public required string Model { get; init; }
    public required IReadOnlyList<BatteryPack> Packs { get; init; }
    public required IReadOnlyList<BatteryPeriod> History { get; init; }
    public required IReadOnlyList<BatterySample> Samples { get; init; }

    public int DesignCapacity => Packs.Sum(pack => pack.DesignCapacity);
    public int FullCapacity => Packs.Sum(pack => pack.FullCapacity);
    public double Health => 100.0 * FullCapacity / DesignCapacity;
    public int? Cycles => Packs.Max(pack => pack.Cycles);

    // Recent use only: how the PC was used a year ago says nothing about how long it lasts today.
    private IEnumerable<BatteryPeriod> Recent => History.Where(period => period.End >= Created.AddDays(-31));

    public double? ActiveWatts => Average(Recent.Sum(period => period.ActiveEnergy), Recent.Sum(period => period.ActiveOnBattery.TotalHours));
    public double? StandbyWatts => Average(Recent.Sum(period => period.StandbyEnergy), Recent.Sum(period => period.StandbyOnBattery.TotalHours));
    public double? RuntimeHours => ActiveWatts is { } watts ? FullCapacity / 1000.0 / watts : null;
    public double? RuntimeHoursWhenNew => ActiveWatts is { } watts ? DesignCapacity / 1000.0 / watts : null;
    public double? StandbyPercentPerHour => StandbyWatts is { } watts ? watts * 100_000 / FullCapacity : null;

    /// <summary>Share of the last days spent at 95% or more, where lithium cells age fastest.</summary>
    public double? TimeNearlyFull => Share(sample => sample.PluggedIn && sample.Level >= 95 ? 1 : ShareAbove(95, sample.Level, sample.EndLevel));

    // The level is only known at both ends, so it is taken to change evenly in between.
    private static double ShareAbove(double limit, double start, double end)
    {
        var (low, high) = (Math.Min(start, end), Math.Max(start, end));
        return low >= limit ? 1 : high <= limit ? 0 : (high - limit) / (high - low);
    }

    public int DeepDischarges
    {
        get
        {
            var count = 0;
            var low = false;
            foreach (var level in Samples.Select(sample => sample.Level).Concat(Samples.TakeLast(1).Select(sample => sample.EndLevel)))
            {
                if (level < 10 && !low) count++;
                low = level < 10;
            }
            return count;
        }
    }

    private static double? Average(long milliwattHours, double hours) => hours >= 1 && milliwattHours > 0 ? milliwattHours / 1000.0 / hours : null;

    private double? Share(Func<BatterySample, double> part)
    {
        var total = Samples.Sum(sample => (sample.End - sample.Start).TotalHours);
        return total < 24 ? null : 100 * Samples.Sum(sample => part(sample) * (sample.End - sample.Start).TotalHours) / total;
    }

    /// <summary>When the capacity reaches 80% at the measured pace; null without enough history or a clear decline.</summary>
    public DateTime? ReachesEightyPercent
    {
        get
        {
            if (Health <= 80 || History.Count < 4 || (History[^1].End - History[0].Start).TotalDays < MinimumProjectionDays) return null;
            var origin = History[0].Start;
            var points = History.Select(period => (X: (period.End - origin).TotalDays, Y: period.Health)).ToList();
            var (meanX, meanY) = (points.Average(point => point.X), points.Average(point => point.Y));
            var spread = points.Sum(point => (point.X - meanX) * (point.X - meanX));
            if (spread <= 0) return null;
            var slope = points.Sum(point => (point.X - meanX) * (point.Y - meanY)) / spread;
            if (slope >= -0.001) return null;
            var days = (80 - Health) / slope;
            return days <= 3650 ? Created.AddDays(days) : null;
        }
    }

    /// <summary>More capacity lost than age and cycles explain: 5 points of early loss, then 20 points every 500 cycles.</summary>
    public bool WearsFast => Cycles is { } cycles && 100 - Health > 5 + cycles * 0.04 && Health < 95;

    public IReadOnlyList<BatteryFinding> Findings(BatterySettings settings, bool chargeLimited)
    {
        var findings = new List<BatteryFinding>();
        if (Health < 60) findings.Add(new("Replace", BatteryFindingLevel.Critical, Health));
        else if (Health < 80) findings.Add(new("Worn", BatteryFindingLevel.Warning, Health));
        else findings.Add(new("Healthy", BatteryFindingLevel.Good, Health));
        if (Health >= 60 && WearsFast) findings.Add(new("WearsFast", BatteryFindingLevel.Warning, 100 - Health, Cycles!.Value));
        if (!chargeLimited && TimeNearlyFull is >= 30 and var full) findings.Add(new("NearlyFull", BatteryFindingLevel.Warning, full));
        if (DeepDischarges >= 3) findings.Add(new("DeepDischarge", BatteryFindingLevel.Info, DeepDischarges));
        if (StandbyPercentPerHour is >= 1 and var drain) findings.Add(new("StandbyDrain", BatteryFindingLevel.Warning, drain, drain * 8));
        if (settings.HibernationOff) findings.Add(new("HibernationOff", BatteryFindingLevel.Warning));
        if (settings.PowerThrottlingOff) findings.Add(new("ThrottlingOff", BatteryFindingLevel.Warning,
            L.Get("Maintenance:DisablePowerThrottlingName"), L.Get("UI:MainWindowRegistryTweaks")));
        if (settings.HighMinimumCpu) findings.Add(new("HighMinimumCpu", BatteryFindingLevel.Warning, L.Get("Tweaks:PowerSectionTitle")));
        if (settings.UsbSuspendOff) findings.Add(new("UsbSuspendOff", BatteryFindingLevel.Info));
        return findings.OrderByDescending(finding => finding.Level).ToList();
    }

    public static BatterySettings ReadSettings()
    {
        var registry = RegistryService.Instance;
        uint? Dc(string subgroup, string setting) => PowerPlanService.ActiveScheme() is { } scheme
            ? PowerPlanService.ReadValue(scheme, new(subgroup), new(setting))?.Dc : null;
        return new(
            HibernationService.Instance.IsDisabled,
            registry.GetRegistryValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff") is 1,
            Dc("54533251-82be-4824-96c1-47b60b740d00", "893dee8e-2bef-41e0-89c6-b55d0929964c") is >= 50,
            Dc("2a737441-1930-4402-8d77-b2bebba308a3", "48e6b7a6-50f5-4782-a5d4-53bb8f07e226") is 0);
    }

    /// <summary>Asks Windows for the raw data; null when there is no battery or the power service cannot answer.</summary>
    public static async Task<BatteryReport?> CreateAsync()
    {
        var path = Path.Combine(AppDataPath.GetTemporaryDirectory(), $"{AppDataPath.TemporaryFilePrefix}{Guid.NewGuid():N}.xml");
        try
        {
            var result = await PowerService.RunAsync("/batteryreport", "/xml", "/duration", DetailDays.ToString(CultureInfo.InvariantCulture), "/output", path);
            if (!result.Success || !File.Exists(path)) return null;
            return await Task.Run(() => Parse(XDocument.Load(path)));
        }
        catch (Exception ex) when (ex is IOException or XmlException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
        finally
        {
            try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static BatteryReport? Parse(XDocument document)
    {
        if (document.Root is not { } root) return null;
        XNamespace ns = root.Name.Namespace;
        string Text(XElement? parent, string name) => parent?.Element(ns + name)?.Value.Trim() ?? string.Empty;

        var packs = root.Descendants(ns + "Battery")
            .Select(pack => new BatteryPack(Text(pack, "Id"), Text(pack, "Manufacturer"), Text(pack, "Chemistry"),
                Int(Text(pack, "DesignCapacity")), Int(Text(pack, "FullChargeCapacity")), Cycle(Text(pack, "CycleCount"))))
            // Some firmware leaves a capacity at zero until the first full charge.
            .Where(pack => pack.DesignCapacity > 0 && pack.FullCapacity > 0).ToList();
        if (packs.Count == 0) return null;

        var history = root.Descendants(ns + "HistoryEntry")
            .Select(entry => new BatteryPeriod(Date(entry, "LocalStartDate"), Date(entry, "LocalEndDate"),
                Int(Value(entry, "DesignCapacity")), Int(Value(entry, "FullChargeCapacity")), Cycle(Value(entry, "CycleCount")),
                Duration(entry, "ActiveDcTime"), Duration(entry, "CsDcTime"), Duration(entry, "ActiveAcTime") + Duration(entry, "CsAcTime"),
                Int(Value(entry, "ActiveDcEnergy")), Int(Value(entry, "CsDcEnergy"))))
            .Where(period => period.DesignCapacity > 0 && period.FullCapacity > 0 && period.End > period.Start)
            .OrderBy(period => period.Start).ToList();
        // A replaced battery starts a new story: another design capacity, or a cycle count that went back.
        for (var index = history.Count - 1; index > 0; index--)
            if (Math.Abs(history[index].DesignCapacity - history[index - 1].DesignCapacity) > history[index].DesignCapacity * 0.05
                || history[index].Cycles + 1 < history[index - 1].Cycles)
            {
                history.RemoveRange(0, index);
                break;
            }

        // Durations of the usage entries can be garbage (a negative number written as unsigned), so the next entry ends each one.
        var usage = root.Descendants(ns + "UsageEntry")
            .Select(entry => (Time: Date(entry, "LocalTimestamp"), Ac: Value(entry, "Ac") == "1",
                Charge: Int(Value(entry, "ChargeCapacity")), Full: Int(Value(entry, "FullChargeCapacity"))))
            .Where(entry => entry.Full > 0 && entry.Time > DateTime.MinValue).OrderBy(entry => entry.Time).ToList();
        var samples = usage.Zip(usage.Skip(1), (entry, next) =>
                new BatterySample(entry.Time, next.Time, entry.Ac, Math.Clamp(100.0 * entry.Charge / entry.Full, 0, 100), Math.Clamp(100.0 * next.Charge / next.Full, 0, 100)))
            .Where(sample => sample.End > sample.Start).ToList();

        var system = root.Element(ns + "SystemInformation");
        var created = Text(root.Element(ns + "ReportInformation"), "LocalScanTime");
        var (maker, product) = (Text(system, "SystemManufacturer"), Text(system, "SystemProductName"));
        return new BatteryReport
        {
            Created = DateTime.TryParse(created, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : DateTime.Now,
            Model = product.StartsWith(maker, StringComparison.OrdinalIgnoreCase) ? product : $"{maker} {product}".Trim(),
            Packs = packs,
            History = history,
            Samples = samples
        };
    }

    private static string Value(XElement entry, string name) => entry.Attribute(name)?.Value ?? string.Empty;

    private static int Int(string text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

    // Zero means the firmware does not count cycles.
    private static int? Cycle(string text) => Int(text) is > 0 and var value ? value : null;

    private static DateTime Date(XElement entry, string name) =>
        DateTime.TryParse(Value(entry, name), CultureInfo.InvariantCulture, DateTimeStyles.None, out var value) ? value : DateTime.MinValue;

    private static TimeSpan Duration(XElement entry, string name)
    {
        try { return Value(entry, name) is { Length: > 0 } text ? XmlConvert.ToTimeSpan(text) : TimeSpan.Zero; }
        catch (Exception ex) when (ex is FormatException or OverflowException) { return TimeSpan.Zero; }
    }
}
