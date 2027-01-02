using Microsoft.Win32;
using TweakHub.Localization;

namespace TweakHub.Services;

public enum InterruptPriority { Undefined = 0, Low = 1, Normal = 2, High = 3 }

/// <summary>Interrupt types a PCI device supports (DevProp_PciDevice_InterruptType in pciprop.h).</summary>
[Flags]
public enum PciInterrupts { None = 0, LineBased = 1, Msi = 2, MsiX = 4 }

/// <summary>Why TweakHub does not offer to turn MSI on for a device.</summary>
public enum MsiBlock { None, NoDriverKey, Storage, Hardware, Driver }

public sealed record InterruptDevice(string Id, string Name, string Class, bool MsiCapable, bool MsiEnabled, int? MessageLimit,
    InterruptPriority Priority, int Policy, ulong AffinityMask, bool IsHdAudio = false,
    int? Bus = null, int? Address = null, bool AudioInUse = true, bool Working = true, bool? NetConnected = null)
{
    /// <summary>What the hardware can do as Windows read it from the device; null when Windows does not say.</summary>
    public PciInterrupts? Hardware { get; init; }
    /// <summary>The most messages the device can ask for; 0 when unknown.</summary>
    public int MaxMessages { get; init; }
    /// <summary>The driver package itself turns MSI off for this device.</summary>
    public bool MsiOffByDriver { get; init; }
    public bool IsStorage => Class is "SCSIAdapter" or "HDC";
    public MsiBlock MsiBlock => IsStorage ? MsiBlock.Storage : !MsiCapable ? MsiBlock.NoDriverKey
        : Hardware is { } hardware && (hardware & (PciInterrupts.Msi | PciInterrupts.MsiX)) == 0 ? MsiBlock.Hardware
        : MsiOffByDriver ? MsiBlock.Driver : MsiBlock.None;
    /// <summary>MSI can be turned off again even where it is not offered, but storage is never touched: a wrong value can stop Windows from starting.</summary>
    public bool CanChangeMsi => !IsStorage && MsiCapable && (MsiEnabled || MsiBlock == MsiBlock.None);
    /// <summary>Whether this state can be set here; the state the device already has always can.</summary>
    internal bool AllowsMsi(bool on) => on == MsiEnabled || CanChangeMsi;
    public string MsiBlockText => MsiBlock switch
    {
        MsiBlock.None => string.Empty,
        MsiBlock.NoDriverKey => L.Get("Devices:MsiNotSupported"),
        _ => L.Get($"Devices:MsiBlocked{MsiBlock}")
    };
    public string HardwareText
    {
        get
        {
            if (Hardware is not { } hardware || hardware == PciInterrupts.None) return "–";
            var modes = string.Join(", ", new[] { (PciInterrupts.MsiX, "MSI-X"), (PciInterrupts.Msi, "MSI") }.Where(mode => hardware.HasFlag(mode.Item1)).Select(mode => mode.Item2));
            return modes.Length == 0 ? L.Get("Devices:InterruptLineBased")
                : MaxMessages > 0 ? L.Format("Devices:MsiHardwareMaximum", modes, MaxMessages) : modes;
        }
    }

    // IrqPolicySpecifiedProcessors: the device only interrupts the CPUs in AssignmentSetOverride.
    public const int SpecifiedProcessorsPolicy = 4;
    // IrqPolicySpreadMessagesAcrossAllProcessors: the driver asked Windows to use every CPU, so the layout leaves it alone.
    public const int SpreadMessagesPolicy = 5;
    public bool HasAffinity => Policy == SpecifiedProcessorsPolicy && AffinityMask != 0;
    public string ModeText => L.Get(!MsiCapable ? "Devices:InterruptLineBased" : MsiEnabled ? "Devices:InterruptMsi" : "Devices:InterruptLineBased");
    public string PriorityText => L.Get($"Devices:Priority{Priority}");
    public string AffinityText => HasAffinity ? InterruptService.FormatMask(AffinityMask) : L.Get("Devices:AffinityAuto");
    public string LimitText => MessageLimit?.ToString(L.Culture) ?? "–";
    public bool HasTweakHubChanges => InterruptService.ManagedValues(Id).Take(2).Any(change => RegistryService.Instance.HasBackup(change.KeyPath, change.ValueName));
    public bool HasAffinityChanges => InterruptService.ManagedValues(Id).Skip(2).Any(change => RegistryService.Instance.HasBackup(change.KeyPath, change.ValueName));
}

/// <summary>The interrupt settings TweakHub applied to a device that are no longer in effect; null means still in effect.</summary>
public sealed record InterruptDrift(InterruptDevice Device, bool? Msi, InterruptPriority? Priority, ulong? AffinityMask)
{
    public string Text => $"{(Device.Name.Length > 0 ? Device.Name : Device.Id)} · " + string.Join(", ", new[]
    {
        Msi is null ? null : L.Get("Devices:InterruptMsi"),
        Priority is null ? null : L.Get("Devices:ColumnPriority"),
        AffinityMask is null ? null : L.Get("Devices:ColumnAffinity")
    }.OfType<string>());
}

public sealed class InterruptService
{
    public static InterruptService Instance { get; } = new();
    private InterruptService() { }

    public Task<IReadOnlyList<InterruptDevice>> GetDevicesAsync() =>
        Task.Run<IReadOnlyList<InterruptDevice>>(() => Visible(ReadDevices()));

    /// <summary>
    /// Present PCI devices with their interrupt settings, read from cfgmgr32 and the registry directly
    /// (the same scan through PowerShell took about 3 s).
    /// </summary>
    internal static List<InterruptDevice> ReadDevices()
    {
        var present = DeviceTree.ReadInventory().Where(device => device.Present).ToList();
        // Controllers with at least one working HD Audio function behind them.
        var working = present.Where(device => device.Id.StartsWith(@"HDAUDIO\", StringComparison.OrdinalIgnoreCase) && device.Status == "OK")
            .Select(device => device.Parent).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var up = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
            .Select(adapter => adapter.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return present.Where(device => device.Id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)).Select(device =>
        {
            var root = $@"SYSTEM\CurrentControlSet\Enum\{device.Id}\Device Parameters\Interrupt Management";
            using var msi = Registry.LocalMachine.OpenSubKey(root + @"\MessageSignaledInterruptProperties");
            using var affinity = Registry.LocalMachine.OpenSubKey(root + @"\Affinity Policy");
            var hd = DeviceTree.CompatibleIds(device.Id).Any(id => id.Contains("&CC_0403", StringComparison.OrdinalIgnoreCase));
            var slot = hd || device.Class.Equals("Display", StringComparison.OrdinalIgnoreCase);
            return new InterruptDevice(device.Id, device.Name, device.Class,
                msi is not null, msi?.GetValue("MSISupported") is 1, msi?.GetValue("MessageNumberLimit") as int?,
                (InterruptPriority)Math.Clamp(affinity?.GetValue("DevicePriority") as int? ?? 0, 0, 3), affinity?.GetValue("DevicePolicy") as int? ?? 0,
                ReadMask(affinity?.GetValue("AssignmentSetOverride")), hd,
                slot && device.BusNumber >= 0 ? device.BusNumber : null, slot && device.Address >= 0 ? device.Address : null,
                !hd || working.Contains(device.Id), device.Status == "OK", NetConnected(device.Id, up))
            {
                Hardware = (PciInterrupts?)device.InterruptSupport, MaxMessages = device.MaxInterruptMessages,
                MsiOffByDriver = IsOffByDriver(device.Id, device.Inf, msi?.GetValue("MSISupported") as int?)
            };
        }).ToList();
    }

    private static ulong ReadMask(object? value)
    {
        // Other tools sometimes write the mask as a QWORD instead of binary.
        var mask = value switch
        {
            byte[] bytes => bytes,
            long number => BitConverter.GetBytes(number),
            int number => BitConverter.GetBytes(number),
            _ => []
        };
        Array.Resize(ref mask, 8);
        return BitConverter.ToUInt64(mask);
    }

    private static bool IsOffByDriver(string id, string inf, int? current)
    {
        // A change made here says nothing about the driver: look at the value from before.
        if (RegistryService.Instance.ReadOriginalValue(MsiKey(id), "MSISupported") is { } original) current = original.Value as int?;
        if (current != 0) return false;
        try
        {
            var path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", System.IO.Path.GetFileName(inf));
            return IsOffByDriver(System.IO.File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>
    /// A value of 0 is the driver's own choice unless its INF only ever turns MSI on, which means another tool wrote the 0.
    /// When the INF does not mention it, or has both for different models, the 0 is respected.
    /// </summary>
    internal static bool IsOffByDriver(string inf)
    {
        var values = System.Text.RegularExpressions.Regex.Matches(inf, @"^[^;\r\n]*\bMSISupported""?\s*,[^,\r\n]*,\s*""?(0x[0-9a-f]+|\d+)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Multiline)
            .Select(match => match.Groups[1].Value).ToList();
        return values.Count == 0 || values.Any(value => value.TrimStart('0', 'x', 'X').Length == 0);
    }

    /// <summary>Whether the network adapter on this device has a link; null when the device is not a network adapter.</summary>
    private static bool? NetConnected(string id, HashSet<string> up)
    {
        using var device = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{id}");
        if (device?.GetValue("Driver") is not string driver) return null;
        using var adapter = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{driver}");
        return adapter?.GetValue("NetCfgInstanceId") is string guid ? up.Contains(guid) : null;
    }

    /// <summary>Bridges and root ports have no driver-level interrupt settings worth changing.</summary>
    internal static List<InterruptDevice> Visible(IEnumerable<InterruptDevice> devices) => devices
        .Where(device => device.Id.Length > 0 && (device.MsiCapable || device.Class is not "System"))
        .OrderByDescending(device => device.MsiCapable).ThenBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    private static string MsiKey(string id) =>
        $@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Enum\{id}\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties";

    private static string AffinityKey(string id) =>
        $@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Enum\{id}\Device Parameters\Interrupt Management\Affinity Policy";

    /// <summary>Every value this service may write for a device, used to find and restore its backups.</summary>
    internal static RegistryValueChange[] ManagedValues(string id) =>
    [
        new(MsiKey(id), "MSISupported", 1),
        new(AffinityKey(id), "DevicePriority", 0),
        new(AffinityKey(id), "DevicePolicy", 0),
        new(AffinityKey(id), "AssignmentSetOverride", Array.Empty<byte>(), RegistryValueKind.Binary)
    ];

    internal static IReadOnlyCollection<RegistryValueChange> BuildChanges(InterruptDevice device, bool? msi, InterruptPriority? priority, ulong? affinityMask)
    {
        var changes = new List<RegistryValueChange>();
        if (msi is { } enableMsi) changes.Add(new(MsiKey(device.Id), "MSISupported", enableMsi ? 1 : 0));
        if (priority is { } level) changes.Add(new(AffinityKey(device.Id), "DevicePriority", (int)level));
        if (affinityMask is { } mask)
        {
            // An explicit zero resets only the affinity policy, not MSI or interrupt priority.
            changes.Add(new(AffinityKey(device.Id), "DevicePolicy", mask == 0 ? null : InterruptDevice.SpecifiedProcessorsPolicy));
            changes.Add(new(AffinityKey(device.Id), "AssignmentSetOverride", mask == 0 ? null : BitConverter.GetBytes(mask), RegistryValueKind.Binary));
        }
        return changes;
    }

    internal static bool CanAssign(ulong mask) => mask != 0 && CpuTopology.Supported && (mask & ~CpuTopology.AllowedMask) == 0;

    public Task<bool> ApplyAsync(InterruptDevice device, bool? msi, InterruptPriority? priority, ulong? affinityMask) =>
        affinityMask is > 0 && !CanAssign(affinityMask.Value) || msi is not null && !device.CanChangeMsi
            ? Task.FromResult(false)
            : RegistryService.Instance.ApplyValuesWithBackupAsync(BuildChanges(device, msi, priority, affinityMask));

    /// <summary>Restores only the editor's own values; MSI and affinity do not undo each other's changes.</summary>
    public Task<bool> RestoreAsync(InterruptDevice device, bool affinityOnly = false) =>
        RegistryService.Instance.RestoreValuesAsync(ManagedValues(device.Id).Skip(affinityOnly ? 2 : 0).Take(2)
            .Where(change => RegistryService.Instance.HasBackup(change.KeyPath, change.ValueName)).ToList());

    /// <summary>Writes several affinities, and MSI on the devices given, with one backup and one elevation; priority is not touched.</summary>
    public Task<bool> ApplyAffinitiesAsync(IReadOnlyCollection<(InterruptDevice Device, ulong Mask)> items,
        IReadOnlyCollection<InterruptDevice>? enableMsi = null) =>
        items.Count + (enableMsi?.Count ?? 0) == 0 || items.Any(item => !CanAssign(item.Mask))
            ? Task.FromResult(false)
            : RegistryService.Instance.ApplyValuesWithBackupAsync(
                items.SelectMany(item => BuildChanges(item.Device, null, null, item.Mask))
                    .Concat((enableMsi ?? []).Where(device => device.MsiBlock is MsiBlock.None).SelectMany(device => BuildChanges(device, true, null, null))).ToList());

    /// <summary>Present devices that no longer have the interrupt settings TweakHub last wrote.</summary>
    internal static IReadOnlyList<InterruptDrift> DriftedDevices() => NoneIfUnreadable(ScanDrift);

    /// <summary>The check only advises, at startup: a failed device or registry read skips the warning instead of closing the app.</summary>
    internal static IReadOnlyList<InterruptDrift> NoneIfUnreadable(Func<IReadOnlyList<InterruptDrift>> scan)
    {
        try { return scan(); }
        // NetworkInformationException is a Win32Exception.
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.Security.SecurityException
            or UnauthorizedAccessException or System.IO.IOException) { return []; }
    }

    private static IReadOnlyList<InterruptDrift> ScanDrift()
    {
        var changed = RegistryService.Instance.BackedUpValues.Select(value => InterruptKeyDevice(value.KeyPath))
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return changed.Count == 0 ? [] : ReadDevices().Where(device => changed.Contains(device.Id))
            .Select(device => Drift(device, RegistryService.Instance.LastVerifiedWrite)).OfType<InterruptDrift>().ToList();
    }

    /// <summary>
    /// The settings of one device that differ from TweakHub's last write, whatever they are now; null when none does.
    /// A setting this PC no longer allows is left out, because it could not be applied again.
    /// </summary>
    internal static InterruptDrift? Drift(InterruptDevice device, Func<string, string, RegistryValueChange?> lastWrite)
    {
        var affinityKey = AffinityKey(device.Id);
        bool? msi = lastWrite(MsiKey(device.Id), "MSISupported")?.Value is int on && (on == 1) != device.MsiEnabled && device.CanChangeMsi
            ? on == 1 : null;
        InterruptPriority? priority = lastWrite(affinityKey, "DevicePriority")?.Value is int level && level != (int)device.Priority
            ? (InterruptPriority)level : null;
        ulong? affinity = null;
        // A spread policy that came back is the driver's own choice, for example after an update.
        if (device.Policy != InterruptDevice.SpreadMessagesPolicy && lastWrite(affinityKey, "DevicePolicy") is { } policy)
        {
            var wanted = policy.Value is InterruptDevice.SpecifiedProcessorsPolicy ? ReadMask(lastWrite(affinityKey, "AssignmentSetOverride")?.Value) : 0;
            // No policy written means "automatic": only another fixed choice of processors contradicts it.
            if (policy.Value is null ? device.Policy == InterruptDevice.SpecifiedProcessorsPolicy
                : CanAssign(wanted) && (!device.HasAffinity || device.AffinityMask != wanted)) affinity = wanted;
        }
        return msi is null && priority is null && affinity is null ? null : new(device, msi, priority, affinity);
    }

    /// <summary>Writes the drifted settings again with one elevation; the first backup stays, so Restore still returns the original.</summary>
    public Task<bool> ReapplyAsync(IReadOnlyCollection<InterruptDrift> drifts) =>
        RegistryService.Instance.ApplyValuesWithBackupAsync(
            drifts.SelectMany(drift => BuildChanges(drift.Device, drift.Msi, drift.Priority, drift.AffinityMask)).ToList());

    internal static string? InterruptKeyDevice(string keyPath)
    {
        var match = System.Text.RegularExpressions.Regex.Match(keyPath,
            @"^HKEY_LOCAL_MACHINE\\SYSTEM\\CurrentControlSet\\Enum\\(PCI\\[^\\]+\\[^\\]+)\\Device Parameters\\Interrupt Management\\(?:Affinity Policy|MessageSignaledInterruptProperties)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    internal static string FormatMask(ulong mask) => string.Join(", ",
        Enumerable.Range(0, 64).Where(cpu => (mask >> cpu & 1) == 1).Select(cpu => $"CPU {cpu}"));
}
