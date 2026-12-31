using TweakHub.Localization;
using TweakHub.Models;

namespace TweakHub.Services;

/// <summary>
/// Fixes for people who have a specific display or driver problem, shown on their own panel. They are not optimizations:
/// they are never recommended, captured in playbooks or counted as active tweaks, but they are applied, restored and
/// verified like any other registry tweak.
/// </summary>
internal static class TroubleshootingFixes
{
    internal const string HagsOffId = "troubleshoot_hags_off";
    private const string FlipModelId = "optimize_flip_model";
    internal const string Dwm = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\Dwm";
    internal const string GraphicsDrivers = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
    private const string HwSchMode = "HwSchMode";

    internal static IReadOnlyList<PerformanceTweak> Create() =>
    [
        Fix("troubleshoot_mpo", "Mpo", Dwm, "OverlayTestMode", 5, TweakCost.Small),
        Fix("troubleshoot_overlays", "Overlays", GraphicsDrivers, "DisableOverlays", 1, TweakCost.Small),
        Fix("troubleshoot_overlay_min_fps", "OverlayFps", Dwm, "OverlayMinFPS", 0, TweakCost.Small,
            "https://learn.microsoft.com/en-us/windows/win32/dwm/registry-values"),
        Fix("troubleshoot_tdr_delay", "Tdr", GraphicsDrivers, "TdrDelay", 10, TweakCost.Small,
            "https://learn.microsoft.com/en-us/windows-hardware/drivers/display/tdr-registry-keys"),
        Fix(HagsOffId, "Hags", GraphicsDrivers, HwSchMode, 1, TweakCost.High)
    ];

    private static PerformanceTweak Fix(string id, string key, string path, string valueName, int value,
        TweakCost cost, string? documentation = null) => new()
    {
        Id = id,
        Name = L.Get($"Devices:Troubleshooting{key}Name"),
        Description = L.Get($"Devices:Troubleshooting{key}Symptom"),
        TradeOff = L.Get($"Devices:Troubleshooting{key}SideEffect"),
        Type = TweakType.Registry,
        RegistryPath = path,
        RegistryKey = valueName,
        EnabledValue = value,
        RiskLevel = 3,
        Evidence = documentation is null ? TweakEvidence.Anecdotal : TweakEvidence.Documented,
        Cost = cost,
        DocumentationUri = documentation is null ? null : new(documentation),
        RequiresRestart = true
    };

    /// <summary>
    /// The independent flip tweak turns GPU scheduling on and the fix here turns it off, through the same value. Whichever
    /// wrote it last owns its backup: the other one can neither overwrite nor restore it.
    /// </summary>
    internal static bool HwSchModeTaken(string tweakId, string keyPath, string valueName, Func<string, string, object?> lastWrite)
    {
        int? other = tweakId switch { HagsOffId => 2, FlipModelId => 1, _ => null };
        return other is not null && valueName.Equals(HwSchMode, StringComparison.OrdinalIgnoreCase)
            && keyPath.Equals(GraphicsDrivers, StringComparison.OrdinalIgnoreCase)
            && Equals(lastWrite(keyPath, valueName), other);
    }

    internal static bool HwSchModeTaken(string tweakId, string keyPath, string valueName) =>
        HwSchModeTaken(tweakId, keyPath, valueName, (path, name) => RegistryService.Instance.LastVerifiedWrite(path, name)?.Value);
}
