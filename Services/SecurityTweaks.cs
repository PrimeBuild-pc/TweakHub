using System.IO;
using Microsoft.Win32;
using TweakHub.Localization;
using TweakHub.Models;

namespace TweakHub.Services;

/// <summary>
/// Tweaks that switch a Windows protection off. They are the user's own choice, one at a time: no preset, playbook,
/// "apply all" or "reapply" ever turns them on (see <see cref="PerformanceTweak.LowersSecurity"/>).
/// </summary>
internal static class SecurityTweaks
{
    internal const string MemoryIntegrityId = "security_memory_integrity_off";
    internal const string VbsId = "security_vbs_off";
    internal const string CpuMitigationsId = "security_cpu_mitigations_off";
    internal const string SmbSigningId = "security_smb_signing_optional";

    private const string Control = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control";
    private const string DeviceGuard = Control + @"\DeviceGuard";
    private const string MemoryIntegrity = DeviceGuard + @"\Scenarios\HypervisorEnforcedCodeIntegrity";
    private const string DeviceGuardPolicy = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\DeviceGuard";
    private const string DeviceGuardMdm = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\PolicyManager\current\device\DeviceGuard";
    private const string MemoryIntegrityMdm = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\PolicyManager\current\device\VirtualizationBasedTechnology";
    private const string MemoryManagement = Control + @"\Session Manager\Memory Management";

    // KB4073119: 3 with mask 3 turns off the Spectre v2, Meltdown and SSBD protections; both values are needed.
    private static readonly RegistryValueChange[] CpuMitigationsOff =
        [new(MemoryManagement, "FeatureSettingsOverride", 3), new(MemoryManagement, "FeatureSettingsOverrideMask", 3)];

    internal static IReadOnlyList<RegistryValueChange> Changes(string id) => id == CpuMitigationsId ? CpuMitigationsOff : [];

    internal static TweakCategory Category()
    {
        static PerformanceTweak Tweak(string id, string text, string path, string name, string documentation) => new()
        {
            Id = id, Name = L.Get($"Tweaks:{text}Name"), Description = L.Get($"Tweaks:{text}Description"), TradeOff = L.Get($"Tweaks:{text}Lost"),
            DocumentationUri = new(documentation), Evidence = TweakEvidence.Documented, Cost = TweakCost.High, Type = TweakType.Registry, RegistryPath = path, RegistryKey = name, EnabledValue = 0,
            RiskLevel = 5, LowersSecurity = true, RequiresRestart = true
        };
        const string codeIntegrity = "https://learn.microsoft.com/en-us/windows/security/hardware-security/enable-virtualization-based-protection-of-code-integrity";
        var mitigations = Tweak(CpuMitigationsId, "CpuMitigationsOff", "", "",
            "https://support.microsoft.com/en-us/topic/kb4073119-windows-client-guidance-for-it-pros-to-protect-against-silicon-based-microarchitectural-and-speculative-execution-side-channel-vulnerabilities-35820a8a-ae13-1299-88cc-357f104f5b11");
        mitigations.EnabledValue = null;
        return new TweakCategory
        {
            Name = L.Get("Tweaks:LowerSecurityName"), Description = L.Get("Tweaks:LowerSecurityDescription"), Icon = "\uE7BA",
            Tweaks =
            [
                Tweak(MemoryIntegrityId, "MemoryIntegrityOff", MemoryIntegrity, "Enabled", codeIntegrity),
                Tweak(VbsId, "VbsOff", DeviceGuard, "EnableVirtualizationBasedSecurity", codeIntegrity),
                mitigations,
                Tweak(SmbSigningId, "SmbSigningOptional", @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\LanmanWorkstation\Parameters",
                    "RequireSecuritySignature", "https://learn.microsoft.com/en-us/windows-server/storage/file-server/smb-signing")
            ]
        };
    }

    /// <summary>What the user reads before turning one on: the protection that goes away, and what not to expect.</summary>
    internal static string Confirmation(PerformanceTweak tweak) => string.Join("\n\n", new[]
    {
        tweak.TradeOff,
        tweak.Id is MemoryIntegrityId or VbsId ? L.Get("Tweaks:LowerSecurityAntiCheat") : string.Empty,
        L.Get("Tweaks:LowerSecurityConfirm")
    }.Where(text => text.Length > 0));

    /// <summary>Why Windows would ignore or undo the change; empty when it can be made. Only values that say so for certain count.</summary>
    internal static string BlockReason(string id, Func<string, string, object?> read)
    {
        if (id is not (MemoryIntegrityId or VbsId)) return string.Empty;
        bool Is(string key, string name, params int[] values) => read(key, name) is int value && values.Contains(value);

        // 1 = with UEFI lock, 2 = without. A lock is kept in firmware variables, so no registry value removes it.
        var locked = Is(DeviceGuard, "Locked", 1) || Is(DeviceGuard, "Mandatory", 1)
            || (id == MemoryIntegrityId
                ? Is(MemoryIntegrity, "Locked", 1) || Is(DeviceGuardPolicy, "HypervisorEnforcedCodeIntegrity", 1) || Is(MemoryIntegrityMdm, "HypervisorEnforcedCodeIntegrity", 1)
                : Is(Control + @"\Lsa", "LsaCfgFlags", 1) || Is(DeviceGuardPolicy, "LsaCfgFlags", 1) || Is(DeviceGuardMdm, "LsaCfgFlags", 1));
        if (locked) return L.Get("Tweaks:LowerSecurityUefiLock");
        var policy = id == MemoryIntegrityId
            ? Is(DeviceGuardPolicy, "HypervisorEnforcedCodeIntegrity", 2) || Is(MemoryIntegrityMdm, "HypervisorEnforcedCodeIntegrity", 2)
            : Is(DeviceGuardPolicy, "EnableVirtualizationBasedSecurity", 1) || Is(DeviceGuardMdm, "EnableVirtualizationBasedSecurity", 1);
        if (policy) return L.Get("Tweaks:LowerSecurityPolicy");
        // Memory integrity needs VBS and starts it by itself.
        return id == VbsId && Is(MemoryIntegrity, "Enabled", 1) ? L.Get("Tweaks:VbsMemoryIntegrityFirst") : string.Empty;
    }

    internal static string BlockReason(string id) => BlockReason(id, RegistryService.Instance.GetRegistryValue);

    /// <summary>The value is still the one TweakHub wrote, so it is the user's choice and not damage of unknown origin.</summary>
    internal static bool SetByTweakHub(string keyPath, string valueName) =>
        RegistryService.Instance.LastVerifiedWrite(keyPath, valueName) is { Value: not null } last && RegistryService.Instance.Matches(last);

    internal static bool MemoryIntegrityOffByTweakHub() =>
        RegistryService.Instance.GetRegistryValue(MemoryIntegrity, "Enabled") is 0 && SetByTweakHub(MemoryIntegrity, "Enabled");

    // --- Control Flow Guard off for one program the user picks ---

    internal static string ProgramKey(string program) => $@"{TweakCheckService.ImageOptions}\{program}";

    /// <summary>
    /// The file name to use, or null when it must not be changed: Windows applies these options by file name, so a program
    /// that shares its name with a part of Windows would weaken Windows too.
    /// </summary>
    internal static string? CfgProgram(string path, Func<string, bool> exists)
    {
        var name = Path.GetFileName(path);
        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.Length <= 4) return null;
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
        if (Path.GetFullPath(path).StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase)) return null;
        return new[] { windows, Path.Combine(windows, "System32"), Path.Combine(windows, "SysWOW64") }
            .Any(folder => exists(Path.Combine(folder, name))) ? null : name;
    }

    internal static Task<string?> TurnCfgOffAsync(string program) => RegistryService.Instance.ApplyValuesWithDetailsAsync(
        [MitigationOptions.ToOff(ProgramKey(program), RegistryService.Instance.GetRegistryValue(ProgramKey(program), MitigationOptions.ValueName),
            MitigationOptions.ControlFlowGuard)]);

    internal static Task<string?> RestoreCfgAsync(string program) => RegistryService.Instance.RestoreValuesWithDetailsAsync(
        [new(ProgramKey(program), MitigationOptions.ValueName, null)]);

    internal static bool CfgOffByTweakHub(string keyPath) =>
        SetByTweakHub(keyPath, MitigationOptions.ValueName)
        && MitigationOptions.IsOff(RegistryService.Instance.GetRegistryValue(keyPath, MitigationOptions.ValueName), MitigationOptions.ControlFlowGuard);

    /// <summary>Programs whose CFG the user turned off here and nobody changed since.</summary>
    internal static List<string> CfgPrograms() => RegistryService.Instance.BackedUpValues
        .Where(value => value.ValueName.Equals(MitigationOptions.ValueName, StringComparison.OrdinalIgnoreCase)
            && value.KeyPath.StartsWith(TweakCheckService.ImageOptions + "\\", StringComparison.OrdinalIgnoreCase) && CfgOffByTweakHub(value.KeyPath))
        .Select(value => value.KeyPath[(TweakCheckService.ImageOptions.Length + 1)..])
        .Where(program => !program.Contains('\\')).Order(StringComparer.OrdinalIgnoreCase).ToList();
}
