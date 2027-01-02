using System.Text.Json;
using Microsoft.Win32;
using TweakHub.Localization;

namespace TweakHub.Services;

/// <summary>Review marks a deviation somebody may have chosen: it is listed, but not called damage.</summary>
public enum TweakCheckStatus { Ok, Flagged, NeedsAdministrator, Review }

/// <summary>One program or policy inside a check. Nothing starts selected: the user picks what goes back to the default.</summary>
public sealed class TweakCheckItem(string name, string detail, IReadOnlyList<RegistryValueChange> repair)
{
    public string Name { get; } = name;
    public string Detail { get; } = detail;
    public IReadOnlyList<RegistryValueChange> Repair { get; } = repair;
    public bool IsSelected { get; set; }
}

public sealed record TweakCheck(string Id, TweakCheckStatus Status, string Current, IReadOnlyList<RegistryValueChange> Repair,
    string? RepairScript = null, bool RequiresRestart = false) : System.ComponentModel.INotifyPropertyChanged
{
    public string Title => L.Get($"Devices:Check{Id}");
    public string Explanation => L.Get($"Devices:Check{Id}Explain") + (SetByTweakHub
        // MPO is turned off by a troubleshooting fix, everything else by a tweak that lowers security.
        ? "\n" + L.Get(Id == "Mpo" ? "Devices:CheckMpoSetByTweakHub" : "Devices:CheckSetByTweakHub") : string.Empty);
    /// <summary>The user turned this on in TweakHub: it is shown as their choice, and Undo brings the original value back.</summary>
    public bool SetByTweakHub { get; init; }
    public string StatusText => L.Get($"Devices:CheckStatus{Status}");
    public bool CanRepair => Status is TweakCheckStatus.Flagged or TweakCheckStatus.Review
        && (Repair.Count > 0 || RepairScript != null || Items.Count > 0);
    /// <summary>Entries the user selects one by one; empty for checks that are repaired as a whole.</summary>
    public IReadOnlyList<TweakCheckItem> Items { get; init; } = [];
    public bool HasItems => Items.Count > 0;
    public bool ChangesBootOptions => Id.StartsWith("Bcd", StringComparison.Ordinal);
    /// <summary>Every registry value this check can change, so a repair can be undone even after a rescan shows it as fixed.</summary>
    public IReadOnlyList<RegistryValueChange> Managed { get; init; } = [];
    /// <summary>Registry repairs keep a backup, so they can be undone; command repairs (bcdedit, netsh) cannot.</summary>
    public bool CanUndo => Managed.Any(change => RegistryService.Instance.HasBackup(change.KeyPath, change.ValueName));

    /// <summary>What the check reads and, when flagged, exactly what Repair runs.</summary>
    public string Preview => string.Join("\n", new[] { "# " + L.Get("Devices:CheckPreviewReads") }
        .Concat(Id switch
        {
            _ when ChangesBootOptions => ["bcdedit /enum {current}"],
            "AutoTuning" => ["Get-NetTCPSetting -SettingName Internet"],
            "ProgramPriority" => [$"reg query \"{TweakCheckService.ImageOptions}\" /s /f PerfOptions /k"],
            "ProgramCfg" => [$"reg query \"{TweakCheckService.ImageOptions}\" /s /v MitigationOptions"],
            "QosPolicies" => [$"reg query \"{TweakCheckService.QosPolicies}\" /s"],
            "PowerPlan" => ["powercfg /getactivescheme"],
            "VirtualMachinePlatform" => ["Get-CimInstance Win32_OptionalFeature -Filter \"Name='VirtualMachinePlatform'\""],
            "NvidiaPowerMode" => ["NVAPI DRS: PREFERRED_PSTATE"],
            "NvidiaAnsel" => ["NVAPI DRS: ANSEL_ENABLE"],
            _ => (ReadOnlyValues.Count > 0 ? ReadOnlyValues : Managed)
                .Select(change => $"reg query \"{change.KeyPath}\" /v \"{change.ValueName}\"")
        })
        .Append(string.Empty)
        .Concat(CanRepair
            ? Repair.Concat(Items.SelectMany(item => item.Repair)).Select(change => change.ToRegCommand()).Prepend("# " + L.Get("Devices:CheckPreviewRepair"))
                .Concat(RepairScript?.Split('\n') ?? [])
            : ["# " + StatusText]));

    internal IReadOnlyList<RegistryValueChange> ReadOnlyValues { get; init; } = [];

    private bool _isFavorite;
    private bool _isPreviewVisible;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public bool IsFavorite
    {
        get => _isFavorite;
        set { _isFavorite = value; PropertyChanged?.Invoke(this, new(nameof(IsFavorite))); }
    }
    public bool IsPreviewVisible
    {
        get => _isPreviewVisible;
        set { _isPreviewVisible = value; PropertyChanged?.Invoke(this, new(nameof(IsPreviewVisible))); }
    }
}

/// <summary>Image File Execution Options of one program (or of one full path of it, kept in a subkey).</summary>
internal sealed record ProgramOptions(string KeyPath, string Program, object? Mitigations, IReadOnlyDictionary<string, object> Priorities);

/// <summary>Finds popular tweaks that hurt stability or security and puts Windows defaults back.</summary>
public sealed class TweakCheckService
{
    public static TweakCheckService Instance { get; } = new();
    private TweakCheckService() { }

    /// <summary>Checks that support repair through playbooks, in evaluation order.</summary>
    internal static readonly string[] Ids =
    [
        "BcdTimers", "Mitigations", "AutoTuning", "SvcHostSplit", "ThreadDpc", "ErrorReporting", "InputQueues",
        "CsrssPriority", "Mpo", "MemoryManagement", "RawMouseThrottle", "GlobalTimer", "ProcessorStateRange",
        "BcdHardware", "BcdLimits", "BcdSecurity", "BcdHypervisor", "SystemMitigations", "DpcSettings", "GpuTimeout", "NvmeDriver", "ModernStandby"
    ];

    /// <summary>Checks where the user picks single entries, so a playbook cannot repair them unattended.</summary>
    internal static readonly string[] SelectableIds = ["ProgramPriority", "ProgramCfg", "QosPolicies"];

    internal const string ImageOptions = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    internal const string QosPolicies = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\QoS";
    private const string GraphicsDrivers = Control + @"\GraphicsDrivers";
    private const string PowerControl = Control + @"\Power";
    private const string NvmeDevice = Services + @"stornvme\Parameters\Device";
    // Read by ntoskrnl, absent on a clean Windows 11: they change when deferred procedure calls run and when a stuck driver is stopped.
    private static readonly string[] DpcValues = ["DpcWatchdogPeriod", "DpcTimeout", "DpcQueueDepth", "MinimumDpcRate", "IdealDpcRate", "AdjustDpcThreshold"];
    // Read by stornvme.sys, not written by its INF: Windows normally negotiates them with each SSD.
    private static readonly string[] NvmeValues = ["IoQueueDepth", "IoSubmissionQueueCount", "IoCompletionQueueCount", "InterruptCoalescingTime", "InterruptCoalescingEntry"];
    private static readonly string[] PriorityValues = ["CpuPriorityClass", "IoPriority", "PagePriority"];
    // KB4073119 (bits 0 and 1: Spectre v2, Meltdown, SSBD) and the Downfall opt-out (bit 25). Other bits turn protections on.
    internal const int MitigationsOffBits = 0x2000003;

    private const string Control = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control";
    private const string Kernel = Control + @"\Session Manager\kernel";
    private const string MemoryManagement = Control + @"\Session Manager\Memory Management";
    private const string Wer = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\Windows Error Reporting";
    private const string KeyboardClass = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\kbdclass\Parameters";
    private const string MouseClass = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\mouclass\Parameters";
    private const string Csrss = ImageOptions + @"\csrss.exe\PerfOptions";
    private const string Dwm = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\Dwm";
    private const string Mouse = @"HKEY_CURRENT_USER\Control Panel\Mouse";
    private const string Services = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\";
    private const string Autologger = Control + @"\WMI\Autologger\";
    // Definition of "Minimum processor state": ValueMax is the highest value any plan may use (Windows default 100).
    private const string MinProcessorState = Control + @"\Power\PowerSettings\54533251-82be-4824-96c1-47b60b740d00\893dee8e-2bef-41e0-89c6-b55d0929964c";
    internal const int DefaultProcessorStateMax = 100;
    internal const int DefaultSvcHostSplitThreshold = 0x380000;
    // A clean Windows 11 stores this value for the keyboard; the mouse driver uses it without storing it.
    internal const int DefaultInputQueueSize = 100;
    private const string WerMachine = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\Windows Error Reporting";
    private const string WerUser = @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\Windows Error Reporting";
    internal static readonly string[] BcdTimerValues = ["useplatformclock", "disabledynamictick", "useplatformtick", "tscsyncpolicy"];
    private static readonly string[] RawMouseThrottleValues = ["RawMouseThrottleEnabled", "RawMouseThrottleForced", "RawMouseThrottleDuration", "RawMouseThrottleLeeway"];

    private static readonly HashSet<string> LocalizedNo = new(StringComparer.OrdinalIgnoreCase)
    {
        "No", "Nein", "Non", "Não", "Nej", "Nee", "Nei", "Nie", "Ne", "Nu", "Nem", "Ei", "Нет", "Ні", "Не", "Όχι", "Hayır", "לא", "لا", "いいえ", "아니요", "否", "Nē", "ไม่ใช่"
    };

    // bcdedit needs administrator rights; without them the timer check reports NeedsAdministrator.
    private const string ScanScript = """
        $ErrorActionPreference = 'SilentlyContinue'
        $bcd = $null
        $output = & bcdedit.exe /enum '{current}' 2>$null
        if ($LASTEXITCODE -eq 0) {
            $bcd = @($output | ForEach-Object { if ($_ -match '^(\w+)\s+(\S.*?)\s*$') { [pscustomobject]@{ Name = $Matches[1]; Value = $Matches[2] } } })
        }
        $vmp = (Get-CimInstance -ClassName Win32_OptionalFeature -Filter "Name='VirtualMachinePlatform'").InstallState
        [pscustomobject]@{ Bcd = $bcd; BcdRead = $null -ne $bcd; AutoTuning = [string](Get-NetTCPSetting -SettingName Internet).AutoTuningLevelLocal; Vmp = $vmp } | ConvertTo-Json -Compress
        """ + PowerShellService.AsciiJson;

    public async Task<IReadOnlyList<TweakCheck>> ScanAsync(bool elevated)
    {
        var result = await PowerShellService.Instance.ExecuteScriptAsync(ScanScript, elevated, TimeSpan.FromMinutes(1));
        if (!result.Success) throw new InvalidOperationException(result.Error);
        using var document = JsonDocument.Parse(result.Output);
        var root = document.RootElement;
        Dictionary<string, string>? bcd = null;
        if (JsonRead.Bool(root, "BcdRead"))
        {
            bcd = new(StringComparer.OrdinalIgnoreCase);
            foreach (var option in JsonRead.Items(root, "Bcd")) bcd[JsonRead.Text(option, "Name")] = JsonRead.Text(option, "Value");
        }
        var (programs, policies, plan, nvidia) = await Task.Run(() => (ReadProgramOptions(), ReadQosPolicies(), ReadPowerPlan(),
            // Scan, not Read: a driver that refuses must leave the NVIDIA rows out, not end the whole check.
            NvidiaSettingsService.Instance.Scan().States.Cast<NvidiaSettingState>().ToList()));
        // Win32_OptionalFeature: 1 is enabled, 2 disabled.
        var vmp = JsonRead.Int(root, "Vmp");
        return
        [
            .. Evaluate(name => RegistryService.Instance.GetRegistryValue(name.Key, name.Value), bcd, JsonRead.Text(root, "AutoTuning"), SecurityTweaks.SetByTweakHub),
            .. EvaluateSelectable(programs, policies, RegistryService.Instance.BackedUpValues, SecurityTweaks.CfgOffByTweakHub),
            .. EvaluateChoices(plan, vmp is null ? null : vmp == 1, nvidia)
        ];
    }

    private static (Guid Id, string Name, uint? Personality)? ReadPowerPlan()
    {
        if (PowerPlanService.GetPlans().FirstOrDefault(plan => plan.Active) is not { } active) return null;
        return (active.Id, active.Name, PowerPlanService.ReadValue(active.Id, PowerPlanService.NoSubgroup, PowerPlanService.Personality)?.Ac);
    }

    /// <summary>
    /// Settings that are a legitimate choice but not what TweakHub recommends: listed for review and changed on the page that owns them,
    /// which can also undo the change. A state that could not be read is left out.
    /// </summary>
    internal static List<TweakCheck> EvaluateChoices((Guid Id, string Name, uint? Personality)? plan, bool? virtualMachinePlatform,
        IReadOnlyList<NvidiaSettingState>? nvidia)
    {
        static TweakCheck Choice(string id, bool deviates, string current) =>
            new(id, deviates ? TweakCheckStatus.Review : TweakCheckStatus.Ok, current, []);
        var checks = new List<TweakCheck>();
        // Personality 1 is "High performance": Ultimate performance and most copies of both keep it.
        if (plan is { } active)
            checks.Add(Choice("PowerPlan", active.Personality == 1 || PowerService.IsBuiltInPerformancePlan(active.Id), active.Name));
        if (virtualMachinePlatform is { } enabled)
            checks.Add(Choice("VirtualMachinePlatform", enabled, L.Get(enabled ? "Devices:NvidiaOn" : "Devices:NvidiaOff")));
        NvidiaSettingState? Nvidia(uint id) => nvidia?.FirstOrDefault(state => state.Setting.Id == id && state.Supported);
        if (Nvidia(NvidiaSettingsService.PowerMode) is { } power)
            // 1 is PREFERRED_PSTATE_PREFER_MAX.
            checks.Add(Choice("NvidiaPowerMode", power.Current.Value == 1, power.CurrentText));
        if (Nvidia(NvidiaSettingsService.GameFilters) is { } ansel)
            // ANSEL_ENABLE is on unless it was set to off.
            checks.Add(Choice("NvidiaAnsel", ansel.Current.Value != 0, ansel.CurrentText));
        return checks;
    }

    private static List<ProgramOptions> ReadProgramOptions()
    {
        var programs = new List<ProgramOptions>();
        using var root = Registry.LocalMachine.OpenSubKey(ImageOptions[(ImageOptions.IndexOf('\\') + 1)..]);
        foreach (var program in root?.GetSubKeyNames() ?? [])
        {
            using var key = OpenReadable(root!, program);
            if (key is null) continue;
            var path = $@"{ImageOptions}\{program}";
            using var performance = OpenReadable(key, "PerfOptions");
            programs.Add(new(path, program, key.GetValue("MitigationOptions"), PriorityValues
                .Where(name => performance?.GetValue(name) is not null).ToDictionary(name => name, name => performance!.GetValue(name)!)));
            // Rules for one full path live in subkeys that name it in FilterFullPath.
            foreach (var filter in key.GetSubKeyNames().Where(name => !name.Equals("PerfOptions", StringComparison.OrdinalIgnoreCase)))
            {
                using var filtered = OpenReadable(key, filter);
                if (filtered?.GetValue("FilterFullPath") is string fullPath)
                    programs.Add(new($@"{path}\{filter}", fullPath, filtered.GetValue("MitigationOptions"), new Dictionary<string, object>()));
            }
        }
        return programs;
    }

    private static List<(string KeyPath, string Name, string Program, string Dscp, string Throttle)> ReadQosPolicies()
    {
        var policies = new List<(string, string, string, string, string)>();
        using var root = Registry.LocalMachine.OpenSubKey(QosPolicies[(QosPolicies.IndexOf('\\') + 1)..]);
        foreach (var name in root?.GetSubKeyNames() ?? [])
        {
            using var key = OpenReadable(root!, name);
            if (key is null) continue;
            string Text(string value) => Convert.ToString(key.GetValue(value), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            policies.Add(($@"{QosPolicies}\{name}", name, Text("Application Name"), Text(Dscp), Text(Throttle)));
        }
        return policies;
    }

    private static RegistryKey? OpenReadable(RegistryKey parent, string name)
    {
        try { return parent.OpenSubKey(name); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { return null; }
    }

    private const string Dscp = "DSCP Value";
    private const string Throttle = "Throttle Rate";

    /// <summary>Per-program and per-policy entries. They work as intended for whoever set them, so they are listed for review, never as damage.</summary>
    internal static List<TweakCheck> EvaluateSelectable(IReadOnlyList<ProgramOptions> programs,
        IReadOnlyList<(string KeyPath, string Name, string Program, string Dscp, string Throttle)> policies,
        IReadOnlyList<(string KeyPath, string ValueName)> backups, Func<string, bool>? cfgOffByTweakHub = null)
    {
        bool Chosen(string keyPath) => cfgOffByTweakHub?.Invoke(keyPath) == true;
        static string Priority(KeyValuePair<string, object> value) => $"{value.Key}={value.Value}";
        static bool Limits(string value) => value.Length > 0 && value != "-1";
        // The csrss entry has its own check above.
        var priorities = programs.Where(program => program.Priorities.Count > 0 && !program.Program.Equals("csrss.exe", StringComparison.OrdinalIgnoreCase))
            .Select(program => new TweakCheckItem(program.Program, string.Join(", ", program.Priorities.Select(Priority)),
                program.Priorities.Keys.Select(name => new RegistryValueChange(program.KeyPath + @"\PerfOptions", name, null)).ToList()));
        var cfg = programs.Where(program => MitigationOptions.IsOff(program.Mitigations, MitigationOptions.ControlFlowGuard))
            .Select(program => new TweakCheckItem(program.Program, "CFG=off" + (Chosen(program.KeyPath) ? " · " + L.Get("Devices:CheckItemSetByTweakHub") : string.Empty),
                [MitigationOptions.ToDefault(program.KeyPath, program.Mitigations!, MitigationOptions.ControlFlowGuard)]));
        // "-1" is how the policy editor stores "not specified", so the rule stays but stops marking or limiting traffic.
        var qos = policies.Where(policy => Limits(policy.Dscp) || Limits(policy.Throttle))
            .Select(policy => new TweakCheckItem(policy.Name,
                string.Join(", ", new[] { policy.Program, $"DSCP={policy.Dscp}", $"Throttle={policy.Throttle}" }.Where(text => text.Length > 0)),
                new[] { (Name: Dscp, Value: policy.Dscp), (Name: Throttle, Value: policy.Throttle) }.Where(value => Limits(value.Value))
                    .Select(value => new RegistryValueChange(policy.KeyPath, value.Name, "-1", RegistryValueKind.String)).ToList()));

        TweakCheck Check(string id, IEnumerable<TweakCheckItem> found, Func<(string KeyPath, string ValueName), bool> owns, bool restart = false)
        {
            var items = found.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToList();
            return new(id, items.Count > 0 ? TweakCheckStatus.Review : TweakCheckStatus.Ok, "", [], RequiresRestart: restart)
            {
                Items = items,
                Managed = backups.Where(owns).Select(value => new RegistryValueChange(value.KeyPath, value.ValueName, null)).ToList()
            };
        }
        static bool Under(string path, string root) => path.StartsWith(root + @"\", StringComparison.OrdinalIgnoreCase);
        return
        [
            Check("ProgramPriority", priorities, value => Under(value.KeyPath, ImageOptions)
                && value.KeyPath.EndsWith(@"\PerfOptions", StringComparison.OrdinalIgnoreCase) && !value.KeyPath.Equals(Csrss, StringComparison.OrdinalIgnoreCase)),
            Check("ProgramCfg", cfg, value => Under(value.KeyPath, ImageOptions) && value.ValueName.Equals("MitigationOptions", StringComparison.OrdinalIgnoreCase)
                // Undo is for repairs made here; an exception the user set in Registry Tweaks is undone there.
                && !Chosen(value.KeyPath)),
            Check("QosPolicies", qos, value => Under(value.KeyPath, QosPolicies), restart: true)
        ];
    }

    /// <summary>Pure evaluation so the rules can be tested without touching the registry.</summary>
    internal static List<TweakCheck> Evaluate(Func<KeyValuePair<string, string>, object?> read, IReadOnlyDictionary<string, string>? bcd, string autoTuning,
        Func<string, string, bool>? setByTweakHub = null)
    {
        object? Value(string key, string name) => read(new(key, name));
        bool Exists(string key, string name) => Value(key, name) is not null;
        RegistryValueChange Delete(string key, string name) => new(key, name, null);
        List<RegistryValueChange> DeleteExisting(string key, params string[] names) =>
            names.Where(name => Exists(key, name)).Select(name => Delete(key, name)).ToList();
        // For values where 0 is what Windows does without them.
        List<RegistryValueChange> DeleteNonZero(string key, params string[] names) =>
            names.Where(name => Value(key, name) is { } value && value is not 0).Select(name => Delete(key, name)).ToList();
        // A queue smaller than the default can drop input; the default itself and larger ones are not reported.
        List<RegistryValueChange> Shrunk(string key, string name) =>
            Value(key, name) is int size && (uint)size < DefaultInputQueueSize ? [Delete(key, name)] : [];
        // A policy can come from the company that manages the PC, so on its own it is listed for review.
        List<RegistryValueChange> errorReportingOff = new[] { Wer, WerMachine, WerUser }
            .Where(key => Value(key, "Disabled") is int and 1).Select(key => Delete(key, "Disabled")).ToList();
        TweakCheck Check(string id, IReadOnlyList<RegistryValueChange> repair, string current, bool restart = false,
            TweakCheckStatus found = TweakCheckStatus.Flagged) =>
            new(id, repair.Count > 0 ? found : TweakCheckStatus.Ok, current, repair, RequiresRestart: restart);
        string Show(string key, params string[] names) => string.Join(", ",
            names.Where(name => Exists(key, name)).Select(name => $"{name}={Value(key, name)}"));
        TweakCheck ReadOnlyCheck(string id, string prefix, string valueName, int disabled, params string[] names)
        {
            var values = names.Select(name => (Name: name, Value: Value(prefix + name, valueName))).ToArray();
            var flagged = values.Any(item => item.Value is int value && value == disabled);
            return new(id, flagged ? TweakCheckStatus.Flagged : TweakCheckStatus.Ok,
                string.Join(", ", values.Where(item => item.Value is not null).Select(item => $"{item.Name}: {valueName}={item.Value}")), [])
            {
                ReadOnlyValues = names.Select(name => new RegistryValueChange(prefix + name, valueName, null)).ToArray()
            };
        }

        // Boot options are only readable by an administrator; null means "not read", which is not the same as "default".
        TweakCheck Boot(string id, Func<string, string, string?> repairFor, TweakCheckStatus found = TweakCheckStatus.Flagged)
        {
            if (bcd is null) return new(id, TweakCheckStatus.NeedsAdministrator, "", []);
            var changed = bcd.Select(option => (option.Key, option.Value, Repair: repairFor(option.Key, option.Value))).Where(option => option.Repair is not null).ToList();
            return new(id, changed.Count > 0 ? found : TweakCheckStatus.Ok,
                string.Join(", ", changed.Select(option => $"{option.Key}={option.Value}")), [],
                string.Join("\n", changed.Select(option => option.Repair)), RequiresRestart: true);
        }
        static string Remove(string name) => $"& bcdedit.exe /deletevalue '{{current}}' {name}";
        static bool Is(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase);
        // bcdedit writes Yes and No in the Windows language, so a boot option counts as on unless it reads as a "No".
        static bool On(string value) => !LocalizedNo.Contains(value);
        List<RegistryValueChange> MitigationsRepair()
        {
            // Microsoft uses the same value to turn extra protections on: keep those bits and only clear the ones that switch them off.
            if (Value(MemoryManagement, "FeatureSettingsOverride") is not int value || (value & MitigationsOffBits) == 0) return [];
            var kept = value & ~MitigationsOffBits;
            return kept == 0 ? DeleteExisting(MemoryManagement, "FeatureSettingsOverride", "FeatureSettingsOverrideMask")
                : [new(MemoryManagement, "FeatureSettingsOverride", kept)];
        }
        List<RegistryValueChange> SystemMitigationsRepair()
        {
            var repair = new List<RegistryValueChange>();
            if (Value(Kernel, "MitigationOptions") is { } options && MitigationOptions.IsOff(options, MitigationOptions.SystemWide))
                repair.Add(MitigationOptions.ToDefault(Kernel, options, MitigationOptions.SystemWide));
            if (Value(Kernel, "DisableExceptionChainValidation") is int and not 0) repair.Add(Delete(Kernel, "DisableExceptionChainValidation"));
            if (Value(MemoryManagement, "MoveImages") is 0) repair.Add(Delete(MemoryManagement, "MoveImages"));
            return repair;
        }

        var checks = new List<TweakCheck>
        {
            // "No" and "Default" are what Windows does when the option is absent.
            Boot("BcdTimers", (name, value) => BcdTimerValues.Contains(name, StringComparer.OrdinalIgnoreCase)
                && (Is(name, "tscsyncpolicy") ? !Is(value, "Default") : On(value)) ? Remove(name) : null),
            MitigationsRepair().Count > 0 && setByTweakHub?.Invoke(MemoryManagement, "FeatureSettingsOverride") == true
                // Undo restores the value from before; a repair would only delete it.
                ? new("Mitigations", TweakCheckStatus.Review, Show(MemoryManagement, "FeatureSettingsOverride", "FeatureSettingsOverrideMask"), [], RequiresRestart: true) { SetByTweakHub = true }
                : Check("Mitigations", MitigationsRepair(),
                Show(MemoryManagement, "FeatureSettingsOverride", "FeatureSettingsOverrideMask"), restart: true),
            autoTuning.Length == 0 || autoTuning.Equals("Normal", StringComparison.OrdinalIgnoreCase)
                ? new("AutoTuning", TweakCheckStatus.Ok, autoTuning, [])
                : new("AutoTuning", TweakCheckStatus.Flagged, autoTuning, [], "& netsh.exe interface tcp set global autotuninglevel=normal"),
            Check("SvcHostSplit",
                // Only a raised threshold groups services; tools write values above 2 GB that read as negative numbers.
                Value(Control, "SvcHostSplitThresholdInKB") is int split && (uint)split > DefaultSvcHostSplitThreshold
                    ? [new(Control, "SvcHostSplitThresholdInKB", DefaultSvcHostSplitThreshold)] : [],
                Show(Control, "SvcHostSplitThresholdInKB"), restart: true),
            Check("ThreadDpc", Value(Kernel, "ThreadDpcEnable") is 0 ? [Delete(Kernel, "ThreadDpcEnable")] : [], Show(Kernel, "ThreadDpcEnable"), restart: true),
            Check("ErrorReporting", errorReportingOff,
                string.Join(", ", errorReportingOff.Select(change => $"{change.KeyPath[..change.KeyPath.IndexOf('\\')]}: Disabled=1")),
                found: errorReportingOff.All(change => change.KeyPath == Wer) ? TweakCheckStatus.Review : TweakCheckStatus.Flagged),
            Check("InputQueues", [.. Shrunk(KeyboardClass, "KeyboardDataQueueSize"), .. Shrunk(MouseClass, "MouseDataQueueSize")],
                string.Join(", ", new[] { Show(KeyboardClass, "KeyboardDataQueueSize"), Show(MouseClass, "MouseDataQueueSize") }.Where(text => text.Length > 0)),
                restart: true),
            Check("CsrssPriority", DeleteExisting(Csrss, PriorityValues), Show(Csrss, PriorityValues), restart: true),
            DeleteNonZero(Dwm, "OverlayTestMode").Count > 0 && setByTweakHub?.Invoke(Dwm, "OverlayTestMode") == true
                ? new("Mpo", TweakCheckStatus.Review, Show(Dwm, "OverlayTestMode"), [], RequiresRestart: true) { SetByTweakHub = true }
                : Check("Mpo", DeleteNonZero(Dwm, "OverlayTestMode"), Show(Dwm, "OverlayTestMode"), restart: true),
            Check("MemoryManagement",
                [
                    .. Value(MemoryManagement, "DisablePagingExecutive") is int and 1 ? [new RegistryValueChange(MemoryManagement, "DisablePagingExecutive", 0)] : Array.Empty<RegistryValueChange>(),
                    .. Value(MemoryManagement, "LargeSystemCache") is int and 1 ? [new RegistryValueChange(MemoryManagement, "LargeSystemCache", 0)] : Array.Empty<RegistryValueChange>(),
                    .. DeleteNonZero(MemoryManagement, "IoPageLockLimit", "CacheUnmapBehindLengthInMB")
                ],
                Show(MemoryManagement, "DisablePagingExecutive", "LargeSystemCache", "IoPageLockLimit", "CacheUnmapBehindLengthInMB"), restart: true),
            Check("RawMouseThrottle", DeleteExisting(Mouse, RawMouseThrottleValues), Show(Mouse, RawMouseThrottleValues)),
            Check("GlobalTimer", DeleteNonZero(Kernel, "GlobalTimerResolutionRequests"), Show(Kernel, "GlobalTimerResolutionRequests"), restart: true),
            Check("ProcessorStateRange",
                Value(MinProcessorState, "ValueMax") is int max && max < DefaultProcessorStateMax
                    ? [new(MinProcessorState, "ValueMax", DefaultProcessorStateMax)] : [],
                Show(MinProcessorState, "ValueMax"), restart: true),
            Boot("BcdHardware", (name, value) => name.ToLowerInvariant() switch
            {
                "x2apicpolicy" or "configaccesspolicy" when !Is(value, "Default") => Remove(name),
                "usephysicaldestination" or "usefirmwarepcisettings" when On(value) => Remove(name),
                "xsavedisable" when value != "0" => Remove(name),
                _ => null
            }),
            Boot("BcdLimits", (name, _) => name.ToLowerInvariant() is "numproc" or "truncatememory" or "removememory" ? Remove(name) : null),
            Boot("BcdSecurity", (name, value) => name.ToLowerInvariant() switch
            {
                "nointegritychecks" or "disableelamdrivers" when On(value) => Remove(name),
                "nx" when Is(value, "AlwaysOff") => "& bcdedit.exe /set '{current}' nx OptIn",
                _ => null
            }),
            Boot("BcdHypervisor", (name, value) => Is(name, "hypervisorlaunchtype") && Is(value, "Off")
                ? "& bcdedit.exe /set '{current}' hypervisorlaunchtype auto" : null, TweakCheckStatus.Review),
            Check("SystemMitigations", SystemMitigationsRepair(), string.Join(", ", SystemMitigationsRepair()
                .Select(change => $"{change.ValueName}={(Value(change.KeyPath, change.ValueName) is byte[] bytes ? Convert.ToHexString(bytes) : Value(change.KeyPath, change.ValueName))}")), restart: true),
            Check("DpcSettings", DeleteExisting(Kernel, DpcValues), Show(Kernel, DpcValues), restart: true),
            // Level 3 is the default; a longer TdrDelay is left alone because rendering programs ask for it.
            Check("GpuTimeout", Value(GraphicsDrivers, "TdrLevel") is int and not 3 ? [Delete(GraphicsDrivers, "TdrLevel")] : [],
                Show(GraphicsDrivers, "TdrLevel"), restart: true),
            Check("NvmeDriver", DeleteExisting(NvmeDevice, NvmeValues), Show(NvmeDevice, NvmeValues), restart: true),
            Check("ModernStandby", Value(PowerControl, "PlatformAoAcOverride") is 0 ? [Delete(PowerControl, "PlatformAoAcOverride")] : [],
                Show(PowerControl, "PlatformAoAcOverride"), restart: true, TweakCheckStatus.Review)
        };
        return checks.Select(check => check with { Managed = ManagedValues(check.Id) }).Concat([
            ReadOnlyCheck("DiagnosticServices", Services, "Start", 4, "DPS", "WdiServiceHost", "WdiSystemHost"),
            ReadOnlyCheck("SystemEventLogging", Autologger, "Start", 0, "EventLog-System", "EventLog-Application", "EventLog-Security")
        ]).ToList();
    }

    private static RegistryValueChange[] ManagedValues(string id)
    {
        static RegistryValueChange[] Values(string key, params string[] names) => names.Select(name => new RegistryValueChange(key, name, null)).ToArray();
        return id switch
        {
            "Mitigations" => Values(MemoryManagement, "FeatureSettingsOverride", "FeatureSettingsOverrideMask"),
            "SvcHostSplit" => Values(Control, "SvcHostSplitThresholdInKB"),
            "ThreadDpc" => Values(Kernel, "ThreadDpcEnable"),
            "ErrorReporting" => [.. Values(Wer, "Disabled"), .. Values(WerMachine, "Disabled"), .. Values(WerUser, "Disabled")],
            "InputQueues" => [.. Values(KeyboardClass, "KeyboardDataQueueSize"), .. Values(MouseClass, "MouseDataQueueSize")],
            "CsrssPriority" => Values(Csrss, PriorityValues),
            "Mpo" => Values(Dwm, "OverlayTestMode"),
            "MemoryManagement" => Values(MemoryManagement, "DisablePagingExecutive", "LargeSystemCache", "IoPageLockLimit", "CacheUnmapBehindLengthInMB"),
            "RawMouseThrottle" => Values(Mouse, RawMouseThrottleValues),
            "GlobalTimer" => Values(Kernel, "GlobalTimerResolutionRequests"),
            "ProcessorStateRange" => Values(MinProcessorState, "ValueMax"),
            "SystemMitigations" => [.. Values(Kernel, "MitigationOptions", "DisableExceptionChainValidation"), .. Values(MemoryManagement, "MoveImages")],
            "DpcSettings" => Values(Kernel, DpcValues),
            "GpuTimeout" => Values(GraphicsDrivers, "TdrLevel"),
            "NvmeDriver" => Values(NvmeDevice, NvmeValues),
            "ModernStandby" => Values(PowerControl, "PlatformAoAcOverride"),
            _ => []
        };
    }

    public async Task<PowerShellResult> RepairAsync(TweakCheck check)
    {
        var changes = check.Items.Count > 0 ? check.Items.Where(item => item.IsSelected).SelectMany(item => item.Repair).ToList() : check.Repair.ToList();
        if (check.Items.Count > 0 && changes.Count == 0) return new PowerShellResult { Success = false, Error = L.Get("Devices:CheckSelectFirst") };
        if (changes.Count > 0)
        {
            var success = await RegistryService.Instance.ApplyValuesWithBackupAsync(changes);
            return new PowerShellResult { Success = success, Error = success ? string.Empty : L.Get("Devices:RepairVerifyFailed") };
        }
        return await PowerShellService.Instance.ExecuteScriptAsync(StopOnFailure(check.RepairScript ?? string.Empty), requireAdministrator: true, TimeSpan.FromMinutes(2));
    }

    // The script's exit code is only the last command's: a command that fails must not be hidden by the next one.
    internal static string StopOnFailure(string script) =>
        string.Join("\n", script.Split('\n').Select(command => command + "\nif ($LASTEXITCODE) { exit $LASTEXITCODE }"));

    public Task<bool> UndoAsync(TweakCheck check) =>
        RegistryService.Instance.RestoreValuesAsync(check.Managed
            .Where(change => RegistryService.Instance.HasBackup(change.KeyPath, change.ValueName)).ToList());
}
