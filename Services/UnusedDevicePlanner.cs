using System.Text.RegularExpressions;
using TweakHub.Localization;

namespace TweakHub.Services;

public enum DevicePreset { Standard, Gaming }
public enum PlanDecision { Recommended, Review, Excluded }

/// <summary>The headphones and microphone the user keeps, as endpoint ids from Core Audio; Skipped keeps every audio device.</summary>
public sealed record AudioChoice(string? OutputId, string? MicId, bool Skipped);

public sealed record PlanItem(PnpDeviceInfo Device, PlanDecision Decision, string ReasonKey, string? CautionKey = null);

/// <summary>Turns the unused-device reasons into a preview: what to disable, what to review, what is never offered.</summary>
public static class UnusedDevicePlanner
{
    private static readonly HashSet<string> ExcludedClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "DiskDrive", "SCSIAdapter", "HDC", "Storage", "Volume", "VolumeSnapshot", "Display", "Keyboard", "Mouse", "HIDClass", "Firmware", "Processor", "Computer"
    };

    private static readonly Regex UsbComposite = new(@"^USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}\\", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // A paired device keeps its node even while switched off.
    private static readonly Regex PairedBluetooth = new(@"^BTH(ENUM|LE)\\DEV_", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static string EndpointNode(string endpointId) => @"SWD\MMDEVAPI\" + endpointId;

    /// <summary>The id and its parents up to the root. Bounded and cycle-safe: a corrupt parent loop must not hang the preview.</summary>
    private static IEnumerable<string> Chain(string id, IReadOnlyDictionary<string, PnpDeviceInfo> byId)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var current = id; current.Length > 0 && seen.Count < 32 && seen.Add(current); current = byId.TryGetValue(current, out var device) ? device.Parent : string.Empty)
            yield return current;
    }

    internal static IReadOnlyList<PlanItem> Plan(IReadOnlyList<PnpDeviceInfo> devices, DeviceService.UsageContext context,
        DevicePreset preset, AudioState? audio, AudioChoice choice)
    {
        var byId = DeviceService.ById(devices);
        var defaults = (audio?.Endpoints ?? []).Where(endpoint => endpoint.Defaults != AudioRoles.None).ToList();
        bool IsMapped(string id) => byId.TryGetValue(EndpointNode(id), out var node) && node.Present
            && byId.TryGetValue(node.Parent, out var host) && host.Present;
        var chosen = new[] { choice.OutputId, choice.MicId }.OfType<string>().ToList();
        var usableAudio = audio is not null && !choice.Skipped && !string.IsNullOrEmpty(choice.OutputId)
            && audio.Endpoints.Any(endpoint => !endpoint.Capture && endpoint.Id.Equals(choice.OutputId, StringComparison.OrdinalIgnoreCase))
            && (choice.MicId is null || audio.Endpoints.Any(endpoint => endpoint.Capture && endpoint.Id.Equals(choice.MicId, StringComparison.OrdinalIgnoreCase)))
            && chosen.All(IsMapped) && defaults.All(endpoint => IsMapped(endpoint.Id));
        var spared = DeviceService.WithAudio(context with { SpareGpuAudio = new HashSet<string>(), SpareOnboardAudio = new HashSet<string>() },
            devices, usableAudio ? chosen : []) with { NoPairedBluetooth = !devices.Any(device => PairedBluetooth.IsMatch(device.Id)) };

        var roots = devices.Where(device => device.Present && (device.Class is "DiskDrive" or "Volume" or "Storage" or "Keyboard" or "Mouse" or "HIDClass")).Select(device => device.Id).ToList();
        if (context.BestNic is { } nic) roots.Add(nic.Id);
        roots.AddRange(chosen.Select(EndpointNode));
        var protectedIds = roots.SelectMany(root => Chain(root, byId)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // A PnP batch must preserve the defaults for all Windows roles, even when the user chose different endpoints.
        var defaultHosts = defaults
            .SelectMany(endpoint => Chain(EndpointNode(endpoint.Id), byId)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var plan = new List<PlanItem>();
        foreach (var device in devices)
        {
            // The reason is judged as if the device were healthy, so a device that is off or absent is still listed as Excluded.
            if (DeviceService.UnusedReason(device with { Present = true, Problem = 0, Status = "OK" }, spared) is not { } reason) continue;
            var excluded = !device.Present || device.Problem != 0 || device.Status != "OK" ? "PlanExcludedState"
                : device.Rule?.Advice == DeviceAdvice.Avoid || device.Service.StartsWith("USBHUB", StringComparison.OrdinalIgnoreCase) ? "PlanExcludedAvoid"
                : ExcludedClasses.Contains(device.Class) && reason != "Devices:UnusedCardReader" ? "PlanExcludedClass"
                : protectedIds.Contains(device.Id) ? "PlanExcludedProtected"
                : defaultHosts.Contains(device.Id) ? "PlanExcludedAudioDefault" : null;
            if (excluded is not null) { plan.Add(new(device, PlanDecision.Excluded, "Devices:" + excluded)); continue; }

            var (decision, caution) = Decide(device, reason, context, preset);
            plan.Add(new(device, decision, reason, caution));
        }
        return plan;
    }

    private static (PlanDecision Decision, string? Caution) Decide(PnpDeviceInfo device, string reason, DeviceService.UsageContext context,
        DevicePreset preset)
    {
        var gaming = preset == DevicePreset.Gaming;
        switch (reason)
        {
            case "Devices:UnusedRemoteDesktop":
                return context.LocalSession ? (PlanDecision.Recommended, null) : (PlanDecision.Review, "Devices:CautionRemoteSession");
            case "Devices:UnusedNic":
                var nic = context.Nics.FirstOrDefault(item => item.Id.Equals(device.Id, StringComparison.OrdinalIgnoreCase));
                return context.BoundNics.Contains(device.Id) ? (PlanDecision.Review, "Devices:CautionNicBound")
                    // A modem is the way online when Wi-Fi is missing: the user decides.
                    : nic?.Cellular == true ? (PlanDecision.Review, "Devices:CautionWireless")
                    : gaming ? (PlanDecision.Recommended, nic?.Wireless == true ? "Devices:CautionWireless" : "Devices:CautionCable")
                    : (PlanDecision.Review, null);
            case "Devices:UnusedGpuAudio" or "Devices:UnusedAmdStreamingAudio" or "Devices:UnusedOnboardAudio":
                return (gaming ? PlanDecision.Recommended : PlanDecision.Review, null);
            case "Devices:UnusedVirtualNic":
                return (PlanDecision.Review, "Devices:CautionVirtualNic");
            case "Devices:UnusedBluetooth":
                return (PlanDecision.Review, "Devices:CautionBluetooth");
            case "Devices:UnusedVirtualPrinter":
                return (PlanDecision.Review, "Devices:CautionVirtualPrinter");
            case "Devices:UnusedCamera":
                return (PlanDecision.Review, "Devices:CautionCamera");
            case "Devices:UnusedCardReader":
                return (PlanDecision.Review, "Devices:CautionCardReader");
            case "Devices:UnusedAlways" or "Devices:UnusedVpn":
                return (PlanDecision.Recommended, null);
            default: // another account's VPN, an unreadable profile, a slower second connection, a legacy port
                return (PlanDecision.Review, null);
        }
    }

    internal static bool StillMatches(PlanItem approved, PlanItem? current) =>
        current is { Decision: not PlanDecision.Excluded }
        && approved.Decision == current.Decision && approved.ReasonKey == current.ReasonKey && approved.CautionKey == current.CautionKey
        && approved.Device.Class.Equals(current.Device.Class, StringComparison.OrdinalIgnoreCase)
        && approved.Device.Parent.Equals(current.Device.Parent, StringComparison.OrdinalIgnoreCase)
        && approved.Device.Service.Equals(current.Device.Service, StringComparison.OrdinalIgnoreCase);

    /// <summary>The headset (or the default playback device) and the microphone that belongs to it, ready to confirm or change.</summary>
    internal static AudioChoice Suggest(AudioState audio, IReadOnlyList<PnpDeviceInfo> devices)
    {
        var byId = DeviceService.ById(devices);
        var renders = audio.Endpoints.Where(endpoint => !endpoint.Capture).ToList();
        var headsets = renders.Where(endpoint => endpoint.FormFactor is 3 or 5).ToList();
        // Several headsets and none is the default: the user chooses.
        var output = headsets.Count == 1 ? headsets[0]
            : headsets.Count > 1 ? headsets.FirstOrDefault(endpoint => endpoint.Defaults.HasFlag(AudioRoles.Console))
            : renders.FirstOrDefault(endpoint => endpoint.Defaults.HasFlag(AudioRoles.Console));
        var captures = audio.Endpoints.Where(endpoint => endpoint.Capture).ToList();
        var together = output is null ? null : PhysicalKey(output.Id, byId);
        var mic = (together is null ? null : captures.FirstOrDefault(endpoint => PhysicalKey(endpoint.Id, byId) == together))
            ?? captures.FirstOrDefault(endpoint => endpoint.Defaults.HasFlag(AudioRoles.Communications))
            ?? captures.FirstOrDefault(endpoint => endpoint.Defaults.HasFlag(AudioRoles.Console));
        return new(output?.Id, mic?.Id, false);
    }

    // The USB device (same VID/PID) the endpoint belongs to, else its direct parent: a headset's output and microphone share one.
    private static string? PhysicalKey(string endpointId, IReadOnlyDictionary<string, PnpDeviceInfo> byId)
    {
        var parents = Chain(EndpointNode(endpointId), byId).Skip(1).ToList();
        return parents.FirstOrDefault(UsbComposite.IsMatch) ?? parents.FirstOrDefault();
    }

    /// <summary>"USB", "Bluetooth", "HDMI/DP" or "Integrated" from the endpoint's parents; empty when none says.</summary>
    internal static string BusLabel(string endpointId, IReadOnlyList<PnpDeviceInfo> devices)
    {
        var byId = DeviceService.ById(devices);
        var chain = Chain(EndpointNode(endpointId), byId).ToList();
        // A Bluetooth headset also sits below the adapter's USB device, so Bluetooth is checked first.
        if (chain.Any(id => id.StartsWith(@"BTHENUM\", StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"BTHLE\", StringComparison.OrdinalIgnoreCase))) return "Bluetooth";
        if (chain.Any(id => id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase))) return "USB";
        if (chain.FirstOrDefault(id => id.StartsWith(@"INTELAUDIO\", StringComparison.OrdinalIgnoreCase)) is { } smartSound) return SmartSoundLabel(smartSound);
        if (chain.FirstOrDefault(id => id.StartsWith(@"HDAUDIO\", StringComparison.OrdinalIgnoreCase)) is not { } function) return string.Empty;
        return byId.GetValueOrDefault(function) is { } found && byId.GetValueOrDefault(found.Parent) is { } controller && DeviceService.OnGpu(devices, controller)
            ? "HDMI/DP" : L.Get("Devices:BusIntegrated");
    }

    // Intel Smart Sound (recent laptops) puts its own bus in place of HDAUDIO: FUNC_ is a codec, Intel's own being the HDMI/DP one,
    // and LINKTYPE_ the link it drives: 02 built-in microphones, 03 Bluetooth, 06 USB. Any other link stays unnamed.
    private static string SmartSoundLabel(string id)
    {
        bool Has(string part) => id.Contains(part, StringComparison.OrdinalIgnoreCase);
        return Has("&LINKTYPE_03&") ? "Bluetooth" : Has("&LINKTYPE_06&") ? "USB" : Has(@"\FUNC_") && Has("&VEN_8086") ? "HDMI/DP"
            : Has(@"\FUNC_") || Has("&LINKTYPE_02&") ? L.Get("Devices:BusIntegrated") : string.Empty;
    }

    /// <summary>"Name (bus)" for the pair shown in the dialogs; the "none" text when no endpoint is chosen.</summary>
    internal static string EndpointText(AudioState audio, string? endpointId, IReadOnlyList<PnpDeviceInfo> devices)
    {
        if (audio.Endpoints.FirstOrDefault(endpoint => endpoint.Id.Equals(endpointId, StringComparison.OrdinalIgnoreCase)) is not { } found) return L.Get("Devices:AudioPairNone");
        return BusLabel(found.Id, devices) is { Length: > 0 } bus ? $"{found.Name} ({bus})" : found.Name;
    }
}
