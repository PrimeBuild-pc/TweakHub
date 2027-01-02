using System.IO;
using Microsoft.Win32;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TweakHub.Localization;

namespace TweakHub.Services;

public enum DeviceCategory { Healthy, NotPresent, Disabled, Problem, IdleBus }

/// <summary>Common: usually safe to disable. Situational: depends on features in use. Avoid: often recommended but harmful.</summary>
public enum DeviceAdvice { Common, Situational, Avoid }

public sealed record DeviceRule(string Id, DeviceAdvice Advice, Regex Match);

public enum OutcomeStatus { Changed, RestartPending, Skipped, Failed, Pending, Interrupted }

/// <summary>What happened to one device in a disable or undo run; Detail is the worker's short reason ("already", "changed", an error).</summary>
public sealed record DeviceOutcome(string Id, string Name, OutcomeStatus Status, string Detail);

public sealed record PnpDeviceInfo(string Id, string Name, string Class, string Status, bool Present, int Problem, string Parent, string Service, string Inf)
{
    public int Children { get; init; }
    /// <summary>Product name the device reports over USB (for example "G502 HERO"); empty for most other buses.</summary>
    public string BusName { get; init; } = string.Empty;
    /// <summary>PCI: bus number and (device &lt;&lt; 16 | function); USB: Address is the hub port. -1 when the bus reports none.</summary>
    public int BusNumber { get; init; } = -1;
    public int Address { get; init; } = -1;
    /// <summary>PCIe link as Windows reads it from the device: generation (1 = 2.5 GT/s) and lanes; 0 when the device has none.</summary>
    public int LinkGen { get; init; }
    public int LinkWidth { get; init; }
    public int MaxLinkGen { get; init; }
    public int MaxLinkWidth { get; init; }
    /// <summary>PCI: interrupt types the hardware supports (see <see cref="PciInterrupts"/>), null when Windows does not say, and its message limit.</summary>
    public int? InterruptSupport { get; init; }
    public int MaxInterruptMessages { get; init; }
    public DeviceRule? Rule { get; init; }
    public bool DisabledByTweakHub { get; init; }
    /// <summary>Ghosts only: the later of the last arrival and last removal; null when Windows recorded neither.</summary>
    public DateTime? LastUsed { get; init; }
    /// <summary>Ghosts only: the setup class as Device Manager names it ("Keyboards"); empty when unknown.</summary>
    public string TypeName { get; init; } = string.Empty;
    /// <summary>Ghosts only: the manufacturer the driver names, and when Windows first installed the device.</summary>
    public string Manufacturer { get; init; } = string.Empty;
    public DateTime? InstalledOn { get; init; }

    public DeviceCategory Category => !Present ? DeviceCategory.NotPresent
        : Problem == 22 ? DeviceCategory.Disabled
        : Status != "OK" || Problem != 0 ? DeviceCategory.Problem
        : Children == 0 && Regex.IsMatch(Name, @"(?i)enumerat|\bbus\b") ? DeviceCategory.IdleBus
        : DeviceCategory.Healthy;

    /// <summary>Core classes and ACPI/PCI/ROOT devices: disabling one can stop the PC from booting or remove input.</summary>
    public bool HighRisk => Rule?.Advice != DeviceAdvice.Common
        && (DeviceService.CriticalClasses.Contains(Class) || Regex.IsMatch(Id, @"^(?i:ACPI|PCI|ROOT)\\"));

    public bool IsDisabled => Category == DeviceCategory.Disabled;
    /// <summary>Enable is the action: disabled now, or disabled by TweakHub and unplugged (Enable-PnpDevice works on it too).</summary>
    public bool NeedsEnable => IsDisabled || !Present && DisabledByTweakHub;
    public bool CanToggle => Present || DisabledByTweakHub;
    public bool IsSuggestion => Present && Rule is { Advice: not DeviceAdvice.Avoid } && !IsDisabled;
    public string DisplayName => Name.Length > 0 ? Name : Id;
    public string CategoryText => L.Get($"Devices:Category{Category}");
    public string AdviceText => !Present ? CategoryText : L.Get(Rule is null ? "Devices:AdviceUnknown" : $"Devices:Advice{Rule.Advice}");
    public string ReasonText => L.Get(Rule is null ? "Devices:RuleUnknown" : $"Devices:Rule{Rule.Id}");
    public string BreaksText => L.Get(Rule is null ? "Devices:RuleUnknownBreaks" : $"Devices:Rule{Rule.Id}Breaks");
    public string ToggleText => L.Get(NeedsEnable ? "Devices:Enable" : "Devices:Disable");
    public string CategoryHintText => L.Get($"Devices:Category{Category}Hint");
}

public sealed class DeviceService
{
    public static DeviceService Instance { get; } = new();
    private DeviceService() { }

    internal static readonly HashSet<string> CriticalClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Computer", "Processor", "Display", "DiskDrive", "SCSIAdapter", "HDC", "Net", "USB", "HIDClass",
        "Keyboard", "Mouse", "MEDIA", "Firmware", "SecurityDevices", "Battery", "Volume", "VolumeSnapshot", "Storage",
        "Bluetooth", "Monitor", "SoftwareComponent", "SoftwareDevice", "Biometric", "SmartCardReader", "NetService"
    };

    // Matched against "<instance id>|<name>". Order matters: the first match wins.
    internal static readonly DeviceRule[] Rules =
    [
        new("Hpet", DeviceAdvice.Avoid, new(@"(?i)^ACPI\\PNP0103\\|High precision event timer")),
        new("SmBus", DeviceAdvice.Avoid, new(@"(?i)\bSM ?Bus\b")),
        new("KernelDebug", DeviceAdvice.Common, new(@"(?i)^ROOT\\KDNIC\\|Kernel Debug Network Adapter")),
        new("SystemSpeaker", DeviceAdvice.Common, new(@"(?i)^ACPI\\PNP0800\\|System speaker")),
        new("WanMiniport", DeviceAdvice.Situational, new(@"(?i)^SWD\\MSRRAS\\|WAN Miniport")),
        new("RdpBus", DeviceAdvice.Situational, new(@"(?i)^ROOT\\RDPBUS\\|Remote Desktop Device Redirector")),
        new("AmdStreamingAudio", DeviceAdvice.Situational, new(@"(?i)^ROOT\\AMDSAFD|AMD Streaming Audio")),
        new("VirtualDrive", DeviceAdvice.Situational, new(@"(?i)^ROOT\\VDRVROOT\\|Virtual Drive Enumerator")),
        new("NdisVirtual", DeviceAdvice.Situational, new(@"(?i)^ROOT\\NDISVIRTUALBUS\\|NDIS Virtual Network Adapter Enumerator")),
        new("UmBus", DeviceAdvice.Situational, new(@"(?i)^ROOT\\UMBUS\\|UMBus Root Bus Enumerator")),
        new("CompositeBus", DeviceAdvice.Situational, new(@"(?i)^ROOT\\COMPOSITEBUS\\|Composite Bus Enumerator")),
        new("HyperV", DeviceAdvice.Situational, new(@"(?i)^ROOT\\VID\\|Hyper-V Virtualization Infrastructure")),
        new("WifiDirect", DeviceAdvice.Situational, new(@"(?i)Wi-Fi Direct Virtual Adapter")),
        new("Teredo", DeviceAdvice.Situational, new(@"(?i)Teredo Tunneling|ISATAP")),
        new("VirtualPrinter", DeviceAdvice.Situational, new(@"(?i)^SWD\\PRINTENUM\\.*\|(Microsoft Print to PDF|Microsoft XPS Document Writer|Fax|OneNote)"))
    ];

    private static readonly DeviceRule HubRule = new("UsbHub", DeviceAdvice.Avoid, new("^USB\\\\", RegexOptions.IgnoreCase));

    internal static DeviceRule? MatchRule(string id, string name, string service = "")
    {
        var input = $"{id}|{name}";
        foreach (var rule in Rules)
            if (rule.Match.IsMatch(input)) return rule;
        return service.Equals("USBHUB3", StringComparison.OrdinalIgnoreCase) || service.Equals("USBHUB", StringComparison.OrdinalIgnoreCase)
            ? HubRule : null;
    }

    public Task<IReadOnlyList<PnpDeviceInfo>> GetDevicesAsync() =>
        Task.Run<IReadOnlyList<PnpDeviceInfo>>(() =>
        {
            var inventory = DeviceTree.ReadInventory();
            return Classify(inventory, TrackedIds(inventory));
        });

    internal static List<PnpDeviceInfo> Classify(IReadOnlyList<PnpDeviceInfo> raw, IEnumerable<string> disabledByTweakHub)
    {
        // Children come from the parent links, so one property per device is enough.
        var children = raw.Where(device => device.Present && device.Parent.Length > 0)
            .GroupBy(device => device.Parent, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        var tracked = disabledByTweakHub.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return raw.Select(device => device with
            {
                Children = children.GetValueOrDefault(device.Id),
                Rule = MatchRule(device.Id, device.Name, device.Service),
                DisabledByTweakHub = tracked.Contains(device.Id)
            })
            .OrderBy(device => device.Category).ThenBy(device => device.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    // Devices TweakHub disabled, by instance id, with their name for the restore list.
    private static string DisabledPath => Path.Combine(AppDataPath.UndoPath, "disabled-devices.json");
    private static Dictionary<string, string> LoadDisabled() => JsonStore.Load<Dictionary<string, string>>(DisabledPath);

    // The elevated worker can outlive the window. It journals each actual attempt itself, under the initiating user's SID.
    private static string BatchKey => @"SOFTWARE\TweakHub\DisabledDevices\" + WindowsIdentity.GetCurrent().User!.Value;

    internal static IEnumerable<string> RecoverBatch(IEnumerable<PnpDeviceInfo> inventory, IReadOnlyDictionary<string, bool> attempts) =>
        inventory.Where(d => attempts.TryGetValue(d.Id, out var completed) && (d.IsDisabled || !d.Present && completed)).Select(d => d.Id);

    private static HashSet<string> TrackedIds(IReadOnlyList<PnpDeviceInfo> inventory)
    {
        var ids = LoadDisabled().Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var journal = machine.OpenSubKey(BatchKey);
        if (journal is not null)
        {
            var attempts = journal.GetValueNames().ToDictionary(id => id, id => journal.GetValue(id) is 1, StringComparer.OrdinalIgnoreCase);
            ids.UnionWith(RecoverBatch(inventory, attempts));
        }
        return ids;
    }

    public static bool HasDisabledDevices => LoadDisabled().Count > 0;

    private static string OpenBatchKey(bool create) =>
        "$machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine','Registry64')\n" +
        (create ? $"$journal = $machine.CreateSubKey('{BatchKey}')\n" : $"$journal = $machine.OpenSubKey('{BatchKey}', $true)\n");

    internal static string BuildToggleScript(IEnumerable<string> instanceIds, bool enable) =>
        (enable ? OpenBatchKey(false) + "$last = if ($journal) { $journal.OpenSubKey('LastOperation', $true) }\n" : "") + string.Join("\n", instanceIds.Select(id =>
            $"{(enable ? "Enable" : "Disable")}-PnpDevice -InstanceId {PowerShellService.Literal(id)} -Confirm:$false -ErrorAction Stop" +
            (enable ? $"\nif ($journal) {{ $journal.DeleteValue({PowerShellService.Literal(id)}, $false) }}\nif ($last) {{ $last.DeleteValue({PowerShellService.Literal(id)}, $false) }}" : "")));

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static string LockPath => Path.Combine(AppDataPath.UndoPath, "device-operation.lock");

    // The semaphore orders this process; the file orders two TweakHub processes, which share the journals.
    private static async Task<T> Serialized<T>(Func<Task<T>> work)
    {
        await Gate.WaitAsync();
        try
        {
            FileStream? held;
            while ((held = TryLock(LockPath)) is null) await Task.Delay(250);
            using (held) return await work();
        }
        finally { Gate.Release(); }
    }

    /// <summary>The lock file opened for this process alone, or null while another holds it. Windows releases it if that process dies.</summary>
    internal static FileStream? TryLock(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        // ERROR_SHARING_VIOLATION and ERROR_LOCK_VIOLATION; any other failure is real.
        catch (IOException error) when ((error.HResult & 0xFFFF) is 32 or 33) { return null; }
    }

    public Task<PowerShellResult> SetEnabledAsync(PnpDeviceInfo device, bool enable) => Serialized(async () =>
    {
        // Record the intended disable first: if TweakHub or the script is interrupted, the device is still listed for "enable all".
        if (!enable) Track(device.Id, device.DisplayName, true);
        var result = await PowerShellService.Instance.ExecuteScriptAsync(BuildToggleScript([device.Id], enable), requireAdministrator: true, TimeSpan.FromMinutes(2));
        if (enable && result.Success) Track(device.Id, device.DisplayName, false);
        else if (!enable && !result.Success && !await IsStillDisabledAsync(device.Id)) Track(device.Id, device.DisplayName, false);
        return result;
    });

    private static void Track(string id, string name, bool disabledNow)
    {
        var disabled = LoadDisabled();
        if (disabledNow) disabled[id] = name; else disabled.Remove(id);
        JsonStore.Save(DisabledPath, disabled);
    }

    /// <summary>After a failed disable: keeps the record unless Windows confirms the device is not disabled, now (problem code 22) or at the next boot (CONFIGFLAG_DISABLED, reported as 22), or the device is gone. An unreadable state keeps it.</summary>
    internal static bool ParseStillDisabled(PowerShellResult check) => !check.Success || check.Output.Trim() == "22";

    private static async Task<bool> IsStillDisabledAsync(string id) => ParseStillDisabled(await PowerShellService.Instance.ExecuteScriptAsync(
        $"if (Get-PnpDevice -InstanceId {PowerShellService.Literal(id)} -ErrorAction SilentlyContinue) {{ if ((Get-PnpDeviceProperty -InstanceId {PowerShellService.Literal(id)} -KeyName DEVPKEY_Device_ConfigFlags -ErrorAction SilentlyContinue).Data -band 1) {{ 22 }} else {{ (Get-PnpDeviceProperty -InstanceId {PowerShellService.Literal(id)} -KeyName DEVPKEY_Device_ProblemCode -ErrorAction Stop).Data }} }} else {{ 'GONE' }}",
        timeout: TimeSpan.FromMinutes(1)));

    /// <summary>
    /// Playbook toggle: the saved instance id first, then the only device of the same class and name (instance ids change
    /// between PCs). Prints SKIPPED when the device is not on this PC, otherwise the instance id it changed.
    /// </summary>
    internal static string BuildMatchingToggleScript(string id, string name, string deviceClass, bool enable) =>
        (enable ? "" : TrackedDisableFunction + "\n") + $$"""
        $device = Get-PnpDevice -InstanceId {{PowerShellService.Literal(id)}} -ErrorAction SilentlyContinue
        if (-not $device) {
            $device = @(Get-PnpDevice -Class {{PowerShellService.Literal(deviceClass.Length > 0 ? deviceClass : "-")}} -ErrorAction SilentlyContinue |
                Where-Object FriendlyName -eq {{PowerShellService.Literal(name)}})
            if ($device.Count -ne 1) { 'SKIPPED'; exit 0 }
            $device = $device[0]
        }
        {{OpenBatchKey(!enable)}}{{(enable
            ? "Enable-PnpDevice -InstanceId $device.InstanceId -Confirm:$false -ErrorAction Stop\nif ($journal) { $journal.DeleteValue($device.InstanceId, $false) }"
            : "if (-not (Disable-TrackedDevice $device)) { 'SKIPPED'; exit 0 }")}}
        $device.InstanceId
        """;

    public Task<(bool Success, bool Skipped, string Error)> SetEnabledMatchingAsync(string id, string name, string deviceClass, bool enable) => Serialized(async () =>
    {
        var result = await PowerShellService.Instance.ExecuteScriptAsync(BuildMatchingToggleScript(id, name, deviceClass, enable),
            requireAdministrator: true, TimeSpan.FromMinutes(2));
        if (!result.Success) return (false, false, result.Error);
        var changed = result.Output.Trim().Split('\n').LastOrDefault()?.Trim() ?? string.Empty;
        if (changed is "SKIPPED" or "") return (true, true, string.Empty);
        if (enable)
        {
            var disabled = LoadDisabled();
            if (disabled.Remove(changed)) JsonStore.Save(DisabledPath, disabled);
        }
        return (true, false, string.Empty);
    });

    public Task<PowerShellResult> EnableAllTrackedAsync() => Serialized(async () =>
    {
        var ids = await Task.Run(() => TrackedIds(DeviceTree.ReadInventory()));
        var result = await PowerShellService.Instance.ExecuteScriptAsync(BuildToggleScript(ids, enable: true), requireAdministrator: true, TimeSpan.FromMinutes(5));
        if (result.Success) JsonStore.Save(DisabledPath, new Dictionary<string, string>());
        return result;
    });

    /// <summary>
    /// What this PC shows it does not use: Remote Desktop off, no VPN/PPPoE entries for this user or all users, physical
    /// network cards without a link. Other accounts keep their own VPN list: the ones that have entries, and the ones whose
    /// profile this process cannot read, are named.
    /// </summary>
    public sealed record UsageContext(bool RemoteDesktopOff, bool NoDialUpEntries, IReadOnlySet<string> DisconnectedNics, bool AnyNicConnected)
    {
        public IReadOnlyList<string> OtherVpnUsers { get; init; } = [];
        public IReadOnlyList<string> UncheckedUsers { get; init; } = [];
        public IReadOnlyList<NicLink> Nics { get; init; } = [];
        /// <summary>No Bluetooth device node at all, present or not: nothing was ever paired. The planner reads it from the inventory.</summary>
        public bool NoPairedBluetooth { get; init; }
        /// <summary>False inside a Remote Desktop session: disabling the Remote Desktop bus would cut it off.</summary>
        public bool LocalSession { get; init; } = true;
        /// <summary>Physical cards a Hyper-V switch or network bridge is bound to.</summary>
        public IReadOnlySet<string> BoundNics { get; init; } = new HashSet<string>();
        /// <summary>HD Audio functions of a graphics card (HDMI/DP) that no default audio device uses.</summary>
        public IReadOnlySet<string> SpareGpuAudio { get; init; } = new HashSet<string>();
        /// <summary>Other HD Audio functions (the built-in sound card) that no default audio device uses.</summary>
        public IReadOnlySet<string> SpareOnboardAudio { get; init; } = new HashSet<string>();

        /// <summary>The connected card to keep: wired, then Wi-Fi, a mobile modem last; then the fastest link.</summary>
        public NicLink? BestNic => Nics.Where(nic => nic.Connected).OrderBy(nic => nic.Cellular).ThenBy(nic => nic.Wireless).ThenByDescending(nic => nic.Speed).FirstOrDefault();
    }

    public sealed record NicLink(string Id, string Name, bool Connected, bool Wireless, long Speed)
    {
        /// <summary>A mobile broadband modem (4G/5G).</summary>
        public bool Cellular { get; init; }
    }

    /// <summary>
    /// Adds the audio functions nobody listens to: an HD Audio function is in use when a default playback or recording
    /// endpoint hangs below it. A GPU function is the one in the slot of a display device from the same vendor.
    /// </summary>
    public static UsageContext WithAudio(UsageContext context, IReadOnlyList<PnpDeviceInfo> devices, IReadOnlyCollection<string> defaultEndpointIds)
    {
        if (defaultEndpointIds.Count == 0) return context;
        var byId = devices.DistinctBy(device => device.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(device => device.Id, StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in defaultEndpointIds)
            for (var current = byId.GetValueOrDefault(@"SWD\MMDEVAPI\" + id); current is not null && used.Add(current.Id);
                 current = byId.GetValueOrDefault(current.Parent)) { }
        var spare = devices.Where(device => device.Id.StartsWith(@"HDAUDIO\", StringComparison.OrdinalIgnoreCase) && device.Present
                && !device.IsDisabled && !used.Contains(device.Id))
            .Select(device => (device.Id, Gpu: byId.GetValueOrDefault(device.Parent) is { } controller && OnGpu(devices, controller))).ToList();
        // AMD Software's virtual audio device (noise suppression) counts like the card's own audio when nothing plays through it.
        spare.AddRange(devices.Where(device => device.Present && !device.IsDisabled && !used.Contains(device.Id)
            && MatchRule(device.Id, device.Name)?.Id == "AmdStreamingAudio").Select(device => (device.Id, Gpu: true)));
        return context with
        {
            SpareGpuAudio = spare.Where(item => item.Gpu).Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase),
            SpareOnboardAudio = spare.Where(item => !item.Gpu).Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase)
        };
    }

    /// <summary>True when the PCI function sits in the slot of a display device from the same vendor (the graphics card's HD Audio).</summary>
    internal static bool OnGpu(IEnumerable<PnpDeviceInfo> devices, PnpDeviceInfo controller) =>
        devices.Any(display => display.Class == "Display" && display.BusNumber >= 0 && display.Address >= 0 && display.BusNumber == controller.BusNumber
            && display.Address >> 16 == controller.Address >> 16 && InterruptLayoutPlanner.PciVendor(display.Id) == InterruptLayoutPlanner.PciVendor(controller.Id));

    internal const string UsageScript = """
        $ErrorActionPreference = 'SilentlyContinue'
        $rdp = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server').fDenyTSConnections
        # Windows VPN and PPPoE (dial-up) connections live in these phone books, one [section] per entry.
        $entries = @(@("$env:APPDATA\Microsoft\Network\Connections\Pbk\rasphone.pbk", "$env:ProgramData\Microsoft\Network\Connections\Pbk\rasphone.pbk") |
            Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { Select-String -LiteralPath $_ -Pattern '^\[' }).Count
        # Other people's accounts (not service profiles): -1 when this process may not read their profile.
        $me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        $others = @(Get-CimInstance Win32_UserProfile | Where-Object { $_.SID -ne $me -and $_.SID -match '^S-1-(5-21|12-1)-' } | ForEach-Object {
            $name = try { ([Security.Principal.SecurityIdentifier]$_.SID).Translate([Security.Principal.NTAccount]).Value } catch { Split-Path -Leaf $_.LocalPath }
            $roaming = Join-Path $_.LocalPath 'AppData\Roaming'
            $count = try {
                [void][IO.Directory]::GetDirectories($roaming)
                $pbk = Join-Path $roaming 'Microsoft\Network\Connections\Pbk\rasphone.pbk'
                if (Test-Path -LiteralPath $pbk) { @(Select-String -LiteralPath $pbk -Pattern '^\[').Count } else { 0 }
            } catch [UnauthorizedAccessException] { -1 } catch { 0 }
            [pscustomobject]@{ User = [string]$name; Entries = [int]$count } })
        # NdisPhysicalMedium 9 is native 802.11 (Wi-Fi), 8 mobile broadband; Speed is the link in bits per second.
        $nics = @(Get-NetAdapter -Physical | ForEach-Object { [pscustomobject]@{ Id = [string]$_.PnPDeviceID; Name = [string]$_.InterfaceDescription
            Connected = [int]$_.MediaConnectionState -eq 1; Wireless = [int]$_.NdisPhysicalMedium -eq 9; Cellular = [int]$_.NdisPhysicalMedium -eq 8; Speed = [long]$_.Speed
            Bound = [bool](Get-NetAdapterBinding -Name $_.Name -ComponentID vms_pp,ms_bridge -ErrorAction SilentlyContinue | Where-Object Enabled) } })
        [pscustomobject]@{ RemoteDesktopOff = $rdp -eq 1; DialUpEntries = $entries; Others = $others; Nics = $nics } | ConvertTo-Json -Compress -Depth 3
        """ + PowerShellService.AsciiJson;

    public async Task<UsageContext> GetUsageContextAsync()
    {
        var result = await PowerShellService.Instance.ExecuteScriptAsync(UsageScript, timeout: TimeSpan.FromMinutes(1));
        if (!result.Success) throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Error) ? result.ExitCode.ToString() : result.Error);
        return ParseUsageContext(result.Output) with { LocalSession = !System.Windows.SystemParameters.IsRemoteSession };
    }

    internal static UsageContext ParseUsageContext(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        // Windows keeps absent copies of an adapter ("Wi-Fi 2") with the PnP id of the real card: one entry per card, and the
        // copy with a link speaks for it.
        var adapters = root.TryGetProperty("Nics", out var list) ? JsonRead.Items(list).ToList() : [];
        var nics = adapters.GroupBy(nic => JsonRead.Text(nic, "Id"), StringComparer.OrdinalIgnoreCase)
            .Select(copies => copies.OrderByDescending(nic => JsonRead.Bool(nic, "Connected")).First()).ToList();
        var others = root.TryGetProperty("Others", out var users) ? JsonRead.Items(users).ToList() : [];
        List<string> Users(Func<int, bool> entries) => others.Where(user => entries(JsonRead.Int(user, "Entries") ?? -1))
            .Select(user => JsonRead.Text(user, "User")).Where(name => name.Length > 0).ToList();
        return new(JsonRead.Bool(root, "RemoteDesktopOff"), (JsonRead.Int(root, "DialUpEntries") ?? 1) == 0,
            nics.Where(nic => !JsonRead.Bool(nic, "Connected")).Select(nic => JsonRead.Text(nic, "Id")).Where(id => id.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase),
            nics.Any(nic => JsonRead.Bool(nic, "Connected")))
        {
            BoundNics = adapters.Where(nic => JsonRead.Bool(nic, "Bound")).Select(nic => JsonRead.Text(nic, "Id")).Where(id => id.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase),
            OtherVpnUsers = Users(entries => entries > 0),
            UncheckedUsers = Users(entries => entries < 0),
            Nics = nics.Select(nic => new NicLink(JsonRead.Text(nic, "Id"), JsonRead.Text(nic, "Name"), JsonRead.Bool(nic, "Connected"),
                JsonRead.Bool(nic, "Wireless"), nic.TryGetProperty("Speed", out var speed) && speed.TryGetInt64(out var bits) ? bits : 0) { Cellular = JsonRead.Bool(nic, "Cellular") })
                .Where(nic => nic.Id.Length > 0).ToList()
        };
    }

    // The VPN and PPPoE miniports; IP, IPv6 and Network Monitor serve other RAS features and are left alone.
    private static readonly Regex DialUpMiniport = new(@"(?i)^SWD\\MSRRAS\\MS_(SSTP|PPTP|L2TP|AGILEVPN|PPPOE)MINIPORT$");

    /// <summary>Why this device counts as unused here (a Devices:Unused* key), or null. Never a device already off or not present.</summary>
    internal static string? UnusedReason(PnpDeviceInfo device, UsageContext context)
    {
        if (!device.Present || device.IsDisabled) return null;
        if (device.Rule?.Advice == DeviceAdvice.Common) return "Devices:UnusedAlways";
        if (device.Rule?.Id == "Teredo") return "Devices:UnusedTunnel";
        if (device.Rule?.Id == "RdpBus" && context.RemoteDesktopOff) return "Devices:UnusedRemoteDesktop";
        if (DialUpMiniport.IsMatch(device.Id) && context.NoDialUpEntries)
            return context.OtherVpnUsers.Count > 0 ? "Devices:UnusedVpnOtherUser"
                : context.UncheckedUsers.Count > 0 ? "Devices:UnusedVpnUnchecked" : "Devices:UnusedVpn";
        // Never the last way online: only when another physical card has a link.
        if (context.DisconnectedNics.Contains(device.Id) && context.AnyNicConnected) return "Devices:UnusedNic";
        // Two live connections: Windows may route games over the worse one.
        if (context.Nics.Any(nic => nic.Connected && nic.Id.Equals(device.Id, StringComparison.OrdinalIgnoreCase))
            && context.BestNic is { } best && !best.Id.Equals(device.Id, StringComparison.OrdinalIgnoreCase)) return "Devices:UnusedNicSlower";
        if (context.SpareGpuAudio.Contains(device.Id))
            return device.Rule?.Id == "AmdStreamingAudio" ? "Devices:UnusedAmdStreamingAudio" : "Devices:UnusedGpuAudio";
        if (context.SpareOnboardAudio.Contains(device.Id)) return "Devices:UnusedOnboardAudio";
        if (IsClass(device, "Net") && IsVirtualNic(device) && context.AnyNicConnected
            // With an external switch or bridge, the host itself is online through its virtual adapter.
            && (!device.Id.StartsWith(@"ROOT\VMS_MP\", StringComparison.OrdinalIgnoreCase) || context.BoundNics.Count == 0))
            return "Devices:UnusedVirtualNic";
        if (IsClass(device, "Ports") && LegacyPort.IsMatch(device.Id)) return "Devices:UnusedLegacyPort";
        if (IsClass(device, "Bluetooth") && device.Service.Equals("BTHUSB", StringComparison.OrdinalIgnoreCase) && context.NoPairedBluetooth)
            return "Devices:UnusedBluetooth";
        // No signal shows whether these are used: they are listed for the user to decide, never ticked.
        if (device.Rule?.Id == "VirtualPrinter") return "Devices:UnusedVirtualPrinter";
        if (IsClass(device, "Camera") || IsClass(device, "Image") && device.Service.Equals("usbvideo", StringComparison.OrdinalIgnoreCase))
            return "Devices:UnusedCamera";
        if (IsCardReader(device)) return "Devices:UnusedCardReader";
        return null;
    }

    // SD host controllers, and USB or PCIe readers named as such; a smart card reader is something else.
    private static bool IsCardReader(PnpDeviceInfo device) => IsClass(device, "SDHost")
        || (IsClass(device, "USB") || IsClass(device, "MTD") || IsClass(device, "SCSIAdapter"))
            && CardReaderName.IsMatch(device.Name) && !device.Name.Contains("Smart", StringComparison.OrdinalIgnoreCase);

    private static readonly Regex CardReaderName = new(@"(?i)card ?reader");

    // Motherboard serial (PNP05xx) and parallel (PNP04xx) ports; USB adapters and virtual ports have other ids.
    private static readonly Regex LegacyPort = new(@"(?i)^ACPI\\PNP0[45][0-9A-F]{2}\\");

    private static bool IsClass(PnpDeviceInfo device, string deviceClass) => device.Class.Equals(deviceClass, StringComparison.OrdinalIgnoreCase);

    // Hyper-V (also Default Switch and WSL), VMware, VirtualBox and Wi-Fi Direct. VPN adapters are left alone.
    private static bool IsVirtualNic(PnpDeviceInfo device) => device.Rule?.Id == "WifiDirect"
        || device.Id.StartsWith(@"ROOT\VMS_MP\", StringComparison.OrdinalIgnoreCase)
        || device.Service.Equals("VMnetAdapter", StringComparison.OrdinalIgnoreCase)
        || device.Service.StartsWith("VBoxNetAdp", StringComparison.OrdinalIgnoreCase);

    /// <summary>The reason shown in the list; for other accounts it names them.</summary>
    public static string UnusedText(string reason, UsageContext context) => reason switch
    {
        "Devices:UnusedVpnOtherUser" => L.Format(reason, string.Join(", ", context.OtherVpnUsers)),
        "Devices:UnusedVpnUnchecked" => L.Format(reason, string.Join(", ", context.UncheckedUsers)),
        "Devices:UnusedNicSlower" => L.Format(reason, context.BestNic?.Name ?? string.Empty),
        _ => L.Get(reason)
    };

    /// <summary>Ticked in the list unless it may still be needed: a card without a link today, another account's VPN, a second connection, audio.</summary>
    public static bool TickedByDefault(string reason) =>
        reason is not ("Devices:UnusedNic" or "Devices:UnusedVpnOtherUser" or "Devices:UnusedVpnUnchecked"
            or "Devices:UnusedNicSlower" or "Devices:UnusedGpuAudio" or "Devices:UnusedAmdStreamingAudio"
            or "Devices:UnusedOnboardAudio" or "Devices:UnusedVirtualNic" or "Devices:UnusedLegacyPort" or "Devices:UnusedBluetooth"
            or "Devices:UnusedVirtualPrinter" or "Devices:UnusedCamera" or "Devices:UnusedCardReader");

    private const string TrackedDisableFunction = """
        function Disable-TrackedDevice($device) {
            $id = $device.InstanceId
            $problem = (Get-PnpDeviceProperty -InstanceId $id -KeyName DEVPKEY_Device_ProblemCode -ErrorAction Stop).Data
            if ($null -eq $problem) { throw 'Device state unavailable' }
            if ($problem -eq 22) { return $false }
            $journal.SetValue($id, 0)
            $journal.Flush()
            try {
                Disable-PnpDevice -InstanceId $device.InstanceId -Confirm:$false -ErrorAction Stop | Out-Null
                $journal.SetValue($id, 1)
                return $true
            } catch {
                $now = (Get-PnpDeviceProperty -InstanceId $id -KeyName DEVPKEY_Device_ProblemCode -ErrorAction SilentlyContinue).Data
                $flags = (Get-PnpDeviceProperty -InstanceId $id -KeyName DEVPKEY_Device_ConfigFlags -ErrorAction SilentlyContinue).Data
                if ($null -ne $now -and $now -ne 22 -and -not ($flags -band 1)) { $journal.DeleteValue($id, $false) }
                throw
            }
        }
        """;

    private const string OperationDisableFunction = """
        function Disable-OperationDevice($id, $expected) {
            $device = Get-PnpDevice -InstanceId $id -PresentOnly -ErrorAction SilentlyContinue
            if (-not $device -or $device.Class -ne $expected.Class) { return "SKIP|changed|$id" }
            $problem = (Get-PnpDeviceProperty -InstanceId $id -KeyName DEVPKEY_Device_ProblemCode -ErrorAction Stop).Data
            if ($null -eq $problem) { throw 'Device state unavailable' }
            if ($problem -eq 22) { return "SKIP|already|$id" }
            $parent = (Get-PnpDeviceProperty -InstanceId $id -KeyName DEVPKEY_Device_Parent -ErrorAction SilentlyContinue).Data
            $service = (Get-PnpDeviceProperty -InstanceId $id -KeyName DEVPKEY_Device_Service -ErrorAction SilentlyContinue).Data
            if ($problem -ne 0 -or [string]$parent -ne $expected.Parent -or [string]$service -ne $expected.Service) { return "SKIP|changed|$id" }
            if (-not $script:last) {
                $journal.DeleteSubKeyTree('LastOperation', $false)
                $script:last = $journal.CreateSubKey('LastOperation')
                $script:last.SetValue('@Operation', $operationId)
                $script:last.SetValue('@Started', [DateTime]::UtcNow.ToString('o'))
                $script:last.Flush()
            }
            foreach ($key in $journal, $last) { $key.SetValue($id, 0); $key.Flush() }
            try {
                Disable-PnpDevice -InstanceId $id -Confirm:$false -ErrorAction Stop | Out-Null
            } catch {
                $now = (Get-PnpDeviceProperty -InstanceId $id -KeyName DEVPKEY_Device_ProblemCode -ErrorAction SilentlyContinue).Data
                $flags = (Get-PnpDeviceProperty -InstanceId $id -KeyName DEVPKEY_Device_ConfigFlags -ErrorAction SilentlyContinue).Data
                if ($null -ne $now -and $now -ne 22 -and -not ($flags -band 1)) { foreach ($key in $journal, $last) { $key.DeleteValue($id, $false) } }
                throw
            }
            foreach ($key in $journal, $last) { $key.SetValue($id, 1) }
            $after = (Get-PnpDeviceProperty -InstanceId $id -KeyName DEVPKEY_Device_ProblemCode -ErrorAction SilentlyContinue).Data
            if ($after -eq 22) { "OK||$id" } else { "OK|restart|$id" }
        }
        """;

    /// <summary>
    /// One elevated script for the whole list. Each device prints STATUS|detail|id (the id last, it may contain '|'); the journal
    /// and the LastOperation subkey record every real attempt, so a partial run can be undone and recovered.
    /// </summary>
    internal static string BuildDisableManyScript(IEnumerable<(string Id, string Class, string Parent, string Service)> items, string operationId) =>
        OpenBatchKey(true) + $$"""
        $operationId = {{PowerShellService.Literal(operationId)}}
        $script:last = $null

        """ + OperationDisableFunction + "\n" + $$"""
        $items = [ordered]@{ {{string.Join("; ", items.DistinctBy(item => item.Id, StringComparer.OrdinalIgnoreCase)
            .Select(item => $"{PowerShellService.Literal(item.Id)} = @{{ Class = {PowerShellService.Literal(item.Class)}; Parent = {PowerShellService.Literal(item.Parent)}; Service = {PowerShellService.Literal(item.Service)} }}"))}} }
        foreach ($id in @($items.Keys)) {
            try { Disable-OperationDevice $id $items[$id] }
            catch { "FAIL|" + ($_.Exception.Message -replace '\|', '/' -replace '[\r\n]+', ' ') + "|$id" }
        }
        """;

    /// <summary>Re-enables what the last operation disabled. A device that is unplugged stays journaled for a later try.</summary>
    internal static string BuildUndoLastScript() => OpenBatchKey(false) + """
        $last = if ($journal) { $journal.OpenSubKey('LastOperation', $true) }
        if (-not $last) { 'NONE'; exit 0 }
        foreach ($id in @($last.GetValueNames() | Where-Object { -not $_.StartsWith('@') })) {
            try {
                $device = Get-PnpDevice -InstanceId $id -ErrorAction SilentlyContinue
                if (-not $device) { "PENDING|missing|$id"; continue }
                if (-not $device.Present) { "PENDING|absent|$id"; continue }
                # Always enable: a disable still waiting for a restart shows no problem 22 yet but would apply at boot.
                Enable-PnpDevice -InstanceId $id -Confirm:$false -ErrorAction Stop
                $after = (Get-PnpDeviceProperty -InstanceId $id -KeyName DEVPKEY_Device_ProblemCode -ErrorAction SilentlyContinue).Data
                if ($null -eq $after) { throw 'Device state unavailable' }
                $(if ($after -eq 0) { 'OK||' } else { 'OK|restart|' }) + $id
                $last.DeleteValue($id, $false)
                $journal.DeleteValue($id, $false)
            } catch {
                "FAIL|" + ($_.Exception.Message -replace '\|', '/' -replace '[\r\n]+', ' ') + "|$id"
            }
        }
        if (@($last.GetValueNames() | Where-Object { -not $_.StartsWith('@') }).Count -eq 0) { $last.Close(); $journal.DeleteSubKeyTree('LastOperation', $false) }
        """;

    /// <summary>One line per requested device from STATUS|detail|id output; a device without a line was never reached.</summary>
    internal static IReadOnlyList<DeviceOutcome> ParseOperation(string output, IReadOnlyList<(string Id, string Name)> requested)
    {
        if (output.Trim() == "NONE") return [];
        // Declined UAC or a worker that never ran: no device line at all.
        if (!output.Contains('|')) throw new InvalidOperationException("The elevated worker returned no result.");
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('|', 3)).Where(parts => parts.Length == 3)
            .GroupBy(parts => parts[2], StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);
        return requested.Select(item => lines.TryGetValue(item.Id, out var parts)
            ? new DeviceOutcome(item.Id, item.Name, parts[0] switch
            {
                "OK" => parts[1] == "restart" ? OutcomeStatus.RestartPending : OutcomeStatus.Changed,
                "SKIP" => OutcomeStatus.Skipped,
                "FAIL" => OutcomeStatus.Failed,
                "PENDING" => OutcomeStatus.Pending,
                _ => OutcomeStatus.Interrupted
            }, parts[1])
            : new DeviceOutcome(item.Id, item.Name, OutcomeStatus.Interrupted, string.Empty)).ToList();
    }

    /// <summary>What the last disable or undo did, kept to check after the next restart.</summary>
    internal sealed class OperationRecord
    {
        public string OperationId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public DateTimeOffset TimeUtc { get; set; }
        public DateTimeOffset BootTimeUtc { get; set; }
        public List<OperationItem> Items { get; set; } = [];
        public bool Verified { get; set; }
    }

    internal sealed record OperationItem(string Id, string Name, string Status, string Detail);

    private static string RecordPath => Path.Combine(AppDataPath.UndoPath, "last-device-operation.json");
    private static DateTimeOffset BootTime() => DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>The devices the last disable still holds (value: the disable completed). Readable without administrator rights.</summary>
    public static IReadOnlyDictionary<string, bool> LastOperationIds()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var last = machine.OpenSubKey(BatchKey + @"\LastOperation");
        return last is null ? new Dictionary<string, bool>()
            : last.GetValueNames().Where(name => !name.StartsWith('@')).ToDictionary(name => name, name => last.GetValue(name) is 1, StringComparer.OrdinalIgnoreCase);
    }

    public static bool HasUndoableOperation => LastOperationIds().Count > 0;

    private static async Task<IReadOnlyList<DeviceOutcome>> RunOperationAsync(string script, string kind, string operationId, IReadOnlyList<(string Id, string Name)> requested)
    {
        var result = await PowerShellService.Instance.ExecuteScriptAsync(script, requireAdministrator: true, TimeSpan.FromMinutes(5));
        if (!result.Output.Contains('|') && result.Output.Trim() != "NONE")
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Error) ? result.ExitCode.ToString() : result.Error.Trim());
        var outcomes = ParseOperation(result.Output, requested);
        var disabled = LoadDisabled();
        foreach (var outcome in outcomes.Where(outcome => outcome.Status is OutcomeStatus.Changed or OutcomeStatus.RestartPending))
            if (kind == "disable") disabled[outcome.Id] = outcome.Name; else disabled.Remove(outcome.Id);
        JsonStore.Save(DisabledPath, disabled);
        if (outcomes.Any(outcome => outcome.Status != OutcomeStatus.Skipped))
            JsonStore.Save(RecordPath, new OperationRecord
            {
                OperationId = operationId, Kind = kind, TimeUtc = DateTimeOffset.UtcNow, BootTimeUtc = BootTime(),
                Items = outcomes.Select(outcome => new OperationItem(outcome.Id, outcome.Name, outcome.Status.ToString(), outcome.Detail)).ToList()
            });
        return outcomes;
    }

    /// <summary>Disables the devices given in one elevated run; the outcome of each says what happened. Disabled ones are tracked for "Enable all".</summary>
    internal Task<IReadOnlyList<DeviceOutcome>> DisableManyAsync(IReadOnlyList<PlanItem> selected, DevicePreset preset, AudioChoice choice) =>
        Serialized<IReadOnlyList<DeviceOutcome>>(async () =>
    {
        var inventory = GetDevicesAsync();
        var context = GetUsageContextAsync();
        var audio = Task.Run(AudioEndpoints.ReadAll);
        await Task.WhenAll(inventory, context, audio);
        var current = UnusedDevicePlanner.Plan(await inventory, await context, preset, await audio, choice)
            .DistinctBy(item => item.Device.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(item => item.Device.Id, StringComparer.OrdinalIgnoreCase);
        var requested = selected.DistinctBy(item => item.Device.Id, StringComparer.OrdinalIgnoreCase).ToList();
        var items = requested.Where(item => UnusedDevicePlanner.StillMatches(item, current.GetValueOrDefault(item.Device.Id)))
            .Select(item => item.Device).ToList();
        var operation = Guid.NewGuid().ToString("N");
        var outcomes = items.Count == 0 ? [] : await RunOperationAsync(
            BuildDisableManyScript(items.Select(device => (device.Id, device.Class, device.Parent, device.Service)), operation), "disable", operation,
            items.Select(device => (device.Id, device.DisplayName)).ToList());
        var byId = outcomes.ToDictionary(outcome => outcome.Id, StringComparer.OrdinalIgnoreCase);
        return requested.Select(item => byId.GetValueOrDefault(item.Device.Id)
            ?? new DeviceOutcome(item.Device.Id, item.Device.DisplayName, OutcomeStatus.Skipped, "changed")).ToList();
    });

    /// <summary>Undoes a re-enable: the given devices, read while they were disabled, go back to disabled if they are still the same.</summary>
    internal Task<IReadOnlyList<DeviceOutcome>> DisableAgainAsync(IReadOnlyList<PnpDeviceInfo> devices) => Serialized(() =>
    {
        var operation = Guid.NewGuid().ToString("N");
        return RunOperationAsync(BuildDisableManyScript(devices.Select(device => (device.Id, device.Class, device.Parent, device.Service)), operation),
            "disable", operation, devices.Select(device => (device.Id, device.DisplayName)).ToList());
    });

    /// <summary>Enables what the last disable left disabled, including after a partial run or before a restart.</summary>
    public Task<IReadOnlyList<DeviceOutcome>> UndoLastAsync() => Serialized<IReadOnlyList<DeviceOutcome>>(async () =>
    {
        var ids = LastOperationIds().Keys.ToList();
        if (ids.Count == 0) return [];
        var names = JsonStore.Load<OperationRecord>(RecordPath).Items.DistinctBy(item => item.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(item => item.Id, item => item.Name, StringComparer.OrdinalIgnoreCase);
        var tracked = LoadDisabled();
        return await RunOperationAsync(BuildUndoLastScript(), "undo", Guid.NewGuid().ToString("N"),
            ids.Select(id => (id, names.GetValueOrDefault(id) ?? tracked.GetValueOrDefault(id) ?? id)).ToList());
    });

    /// <summary>After a restart: did the devices that needed one end up as the operation intended? Empty on the same boot.</summary>
    /// <param name="stillHeld">The ids LastOperation still holds: a device re-enabled since ("Re-enable all", a single enable) is not checked.</param>
    internal static IReadOnlyList<(string Name, bool Ok)> VerifyAfterRestart(OperationRecord record, IReadOnlyList<PnpDeviceInfo> inventory, DateTimeOffset currentBoot,
        IReadOnlyCollection<string> stillHeld)
    {
        // Two minutes, as RestartVerificationService: the boot time comes from the tick count and drifts by seconds.
        if (record.Verified || Math.Abs((record.BootTimeUtc - currentBoot).TotalMinutes) <= 2) return [];
        var byId = ById(inventory);
        var held = stillHeld.ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Changed ones too: some root devices are recreated at boot and come back enabled (seen with KDNIC in Hyper-V).
        return record.Items.Where(item => item.Status is nameof(OutcomeStatus.RestartPending) or nameof(OutcomeStatus.Changed))
            .Where(item => record.Kind == "undo" || held.Contains(item.Id))
            .Select(item => byId.GetValueOrDefault(item.Id) is var device
                ? (item.Name, record.Kind == "undo" ? device is { Present: true } && device.Problem != 22 : device is null || device.IsDisabled || !device.Present)
                : default).ToList();
    }

    /// <summary>Checks the last operation once after a restart and marks it verified; empty when there is nothing to report.</summary>
    public static IReadOnlyList<(string Name, bool Ok)> VerifyLastOperation(IReadOnlyList<PnpDeviceInfo> inventory)
    {
        // An operation running in another TweakHub is about to rewrite the record: check it next time.
        using var held = TryLock(LockPath);
        if (held is null) return [];
        var record = JsonStore.Load<OperationRecord>(RecordPath);
        var checks = VerifyAfterRestart(record, inventory, BootTime(), LastOperationIds().Keys.ToList());
        if (checks.Count == 0) return checks;
        record.Verified = true;
        JsonStore.Save(RecordPath, record);
        return checks;
    }

    // Devices created by software rather than found on a bus: some are hidden on purpose and still needed (virtual adapters,
    // app-created devices), so they are listed but never ticked by default.
    private static readonly string[] SoftwareEnumeratorPrefixes = [@"ROOT\", @"SWD\", @"HTREE\", @"SW\", @"UMB\", "{"];

    /// <summary>Ghosts that may be removed: not present, and not one TweakHub disabled (it stays tracked for "Re-enable all").</summary>
    public static IReadOnlyList<PnpDeviceInfo> GhostDevices(IEnumerable<PnpDeviceInfo> devices) =>
        devices.Where(device => !device.Present && !device.DisabledByTweakHub).ToList();

    public static bool GhostTickedByDefault(PnpDeviceInfo device) =>
        !SoftwareEnumeratorPrefixes.Any(prefix => device.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The ghosts from <see cref="GhostDevices(IEnumerable{PnpDeviceInfo})"/> that cfgmgr32 also reports as not present
    /// (<paramref name="scan"/> from <see cref="Services.GhostDevices.Scan"/>), with their last use.
    /// </summary>
    internal static IReadOnlyList<PnpDeviceInfo> ConfirmedGhosts(IEnumerable<PnpDeviceInfo> devices, IReadOnlyDictionary<string, GhostInfo> scan) =>
        GhostDevices(devices).Where(device => scan.ContainsKey(device.Id))
            .Select(device => scan[device.Id] is var info
                ? device with { LastUsed = info.LastUsed, TypeName = info.Type, Manufacturer = info.Manufacturer, InstalledOn = info.Installed } : device)
            .ToList();

    private static readonly Regex VidPid = new(@"VID_[0-9A-F]{4}&PID_[0-9A-F]{4}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// The product name the hardware reported ("Wooting 60HE+"): the device's own, else the one of its highest
    /// ancestor with the same USB VID/PID (a "HID Keyboard Device" has none; its USB interface may name only a part,
    /// "Mouse", and the composite device above names the product). Only the device's own parent chain is used, so two
    /// units of the same model never borrow each other's name. Empty when none reported one.
    /// </summary>
    internal static string ProductName(PnpDeviceInfo device, IReadOnlyDictionary<string, PnpDeviceInfo> byId)
    {
        if (device.BusName.Length > 0) return device.BusName;
        if (VidPid.Match(device.Id) is not { Success: true } match) return string.Empty;
        var name = string.Empty;
        // Bounded: a corrupt parent loop must not hang the dialog.
        for (var (current, depth) = (device, 0); depth < 8 && byId.TryGetValue(current.Parent, out var parent)
            && VidPid.Match(parent.Id) is { Success: true } m && m.Value.Equals(match.Value, StringComparison.OrdinalIgnoreCase); (current, depth) = (parent, depth + 1))
            if (parent.BusName.Length > 0) name = parent.BusName;
        return name;
    }

    internal static Dictionary<string, PnpDeviceInfo> ById(IEnumerable<PnpDeviceInfo> devices) =>
        devices.GroupBy(device => device.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// PowerShell twin of <see cref="Services.GhostDevices.FileTimeToUtc"/> + LastUsed: each value is checked on its own
    /// (a corrupt one is dropped, it never hides a valid date), then the latest valid one is returned; 0 when none.
    /// </summary>
    internal const string LatestFileTimeFunction = """
        function Get-LatestFileTime([long[]]$values) {
            $max = [DateTime]::MaxValue.ToFileTimeUtc()
            $latest = 0L
            foreach ($value in $values) { if ($value -gt 0 -and $value -le $max -and $value -gt $latest) { $latest = $value } }
            $latest
        }
        """;

    /// <summary>
    /// The elevated fallback: the same checks as <see cref="Services.GhostDevices.Uninstall"/>, run when TweakHub is not
    /// administrator. Each line reports OK|id, SKIP|id or FAIL|reason|id (id last: it may contain '|').
    /// With <paramref name="filterDays"/> &gt; 0 a device used within that many days is skipped, as in-process.
    /// </summary>
    internal static string BuildRemoveGhostsScript(IEnumerable<string> instanceIds, int filterDays = 0) => """
        Add-Type -Namespace TweakHub -Name CfgMgr -MemberDefinition @'
        [StructLayout(LayoutKind.Sequential)] public struct Key { public Guid Set; public uint Id; }
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] public static extern int CM_Locate_DevNodeW(out int devInst, string id, int flags);
        [DllImport("cfgmgr32.dll")] public static extern int CM_Get_DevNode_Status(out int status, out int problem, int devInst, int flags);
        [DllImport("cfgmgr32.dll")] public static extern int CM_Get_DevNode_PropertyW(int devInst, ref Key key, out uint type, out long value, ref int size, int flags);
        [DllImport("cfgmgr32.dll")] public static extern int CM_Uninstall_DevNode(int devInst, int flags);
        '@

        # The later of DEVPKEY_Device_LastArrivalDate (102) and LastRemovalDate (103), as a FILETIME; 0 when neither is set.
        function Get-LastUsed($node) {
            $values = foreach ($p in 102, 103) {
                $key = New-Object TweakHub.CfgMgr+Key
                $key.Set = [Guid]'83da6326-97a6-4088-9453-a1923f573b29'; $key.Id = $p
                $type = 0; $value = 0L; $size = 8
                if ([TweakHub.CfgMgr]::CM_Get_DevNode_PropertyW($node, [ref]$key, [ref]$type, [ref]$value, [ref]$size, 0) -eq 0) { $value }
            }
            Get-LatestFileTime @($values)
        }

        """ + LatestFileTimeFunction + $"\n$days = {filterDays}\nforeach ($id in @({string.Join(", ", instanceIds.Select(PowerShellService.Literal))})) {{\n" + """
            $node = 0; $status = 0; $problem = 0
            # 1 = CM_LOCATE_DEVNODE_PHANTOM; only 13 (CR_NO_SUCH_DEVNODE) means not connected, anything else counts as present.
            $cr = [TweakHub.CfgMgr]::CM_Locate_DevNodeW([ref]$node, $id, 1)
            if ($cr -ne 0) { "FAIL|CM_Locate_DevNode $cr|$id"; continue }
            # Used while the dialog was open: the filter that hid recent devices applies here too.
            if ($days -gt 0) {
                $used = Get-LastUsed $node
                if ($used -gt 0 -and ([DateTime]::UtcNow - [DateTime]::FromFileTimeUtc($used)).TotalDays -lt $days) { "SKIP|$id"; continue }
            }
            # Presence is the last check before the uninstall, so a device plugged in during the reads above is still caught.
            if ([TweakHub.CfgMgr]::CM_Get_DevNode_Status([ref]$status, [ref]$problem, $node, 0) -ne 13) { "SKIP|$id"; continue }
            $cr = [TweakHub.CfgMgr]::CM_Uninstall_DevNode($node, 0)
            if ($cr -eq 0) { "OK|$id" } else { "FAIL|CM_Uninstall_DevNode $cr|$id" }
        }
        """;

    /// <summary>Removes the ghosts given; returns how many were removed and the ones that were skipped or failed, with the reason.</summary>
    public async Task<(int Removed, IReadOnlyList<string> NotRemoved)> RemoveGhostsAsync(IReadOnlyList<PnpDeviceInfo> devices, int filterDays = 0)
    {
        string output;
        if (Elevation.IsAdministrator)
            output = await Task.Run(() => string.Join("\n", devices.Select(device => Services.GhostDevices.Uninstall(DeviceTree.Api.Instance, device.Id, filterDays))));
        else
        {
            var result = await PowerShellService.Instance.ExecuteScriptAsync(BuildRemoveGhostsScript(devices.Select(device => device.Id), filterDays),
                requireAdministrator: true, TimeSpan.FromMinutes(10));
            // Declined UAC: no device line at all, and the reason is in the error.
            if (!result.Output.Contains('|')) throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Error) ? result.ExitCode.ToString() : result.Error.Trim());
            output = result.Output;
        }
        return ParseRemoveGhosts(output, devices);
    }

    internal static (int Removed, IReadOnlyList<string> NotRemoved) ParseRemoveGhosts(string output, IReadOnlyList<PnpDeviceInfo> devices)
    {
        // OK|id, SKIP|id or FAIL|reason|id: the id is everything after the fields, so a '|' inside it is kept.
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('|', 2)).Where(parts => parts.Length == 2)
            .Select(parts => parts[0] == "FAIL" && parts[1].Split('|', 2) is [var reason, var id]
                ? (Status: "FAIL", Id: id, Reason: reason) : (Status: parts[0], Id: parts[1], Reason: ""))
            .GroupBy(line => line.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);
        var removed = devices.Count(device => lines.TryGetValue(device.Id, out var line) && line.Status == "OK");
        var notRemoved = devices.Where(device => !(lines.TryGetValue(device.Id, out var line) && line.Status == "OK"))
            .Select(device => lines.TryGetValue(device.Id, out var line) && line.Reason.Length > 0 ? $"{device.DisplayName} ({line.Reason})" : device.DisplayName)
            .ToList();
        return (removed, notRemoved);
    }

    public static string ToCsv(IEnumerable<PnpDeviceInfo> devices)
    {
        var builder = new StringBuilder();
        builder.AppendLine(Csv.Row("Name", "Class", "Status", "Present", "Category", "HighRisk", "Advice", "Children", "Problem", "Service", "Inf", "Parent", "InstanceId"));
        foreach (var d in devices)
            builder.AppendLine(Csv.Row(d.DisplayName, d.Class, d.Status, d.Present, d.Category, d.HighRisk, d.Rule?.Advice.ToString() ?? "", d.Children, d.Problem, d.Service, d.Inf, d.Parent, d.Id));
        return builder.ToString();
    }
}
