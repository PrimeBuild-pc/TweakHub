using System.Text.Encodings.Web;
using System.Text.Json;

namespace TweakHub.Services;

/// <summary>
/// The "Disable unused" plan as a file to attach to an issue: planned devices, their parents and the audio roles. No device,
/// endpoint, account or machine names, and no instance part of an id (serials, Bluetooth addresses): aliases stand for them.
/// </summary>
internal static class UnusedPlanReport
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Build(IReadOnlyList<PnpDeviceInfo> devices, DeviceService.UsageContext context, DevicePreset preset,
        AudioState? audio, AudioChoice choice, string appVersion, string windowsBuild)
    {
        var byId = DeviceService.ById(devices);
        var plan = UnusedDevicePlanner.Plan(devices, context, preset, audio, choice);
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var nodes = new List<PnpDeviceInfo>();
        string? Alias(string id)
        {
            if (!byId.TryGetValue(id, out var device)) return null;
            if (aliases.TryGetValue(id, out var known)) return known;
            var alias = aliases[id] = "D" + (aliases.Count + 1);
            nodes.Add(device);
            return alias;
        }

        foreach (var item in plan) Alias(item.Device.Id);
        var endpoints = (audio?.Endpoints ?? []).Select(endpoint => new
        {
            device = Alias(@"SWD\MMDEVAPI\" + endpoint.Id), capture = endpoint.Capture, formFactor = endpoint.FormFactor,
            defaults = endpoint.Defaults.ToString(),
            chosen = !choice.Skipped && (endpoint.Id == choice.OutputId || endpoint.Id == choice.MicId)
        }).ToList();
        // Parents added while walking join the list and are walked in turn; a loop ends at the first known id.
        var parents = new List<string?>();
        for (var i = 0; i < nodes.Count; i++) parents.Add(Alias(nodes[i].Parent));

        var planned = plan.ToDictionary(item => item.Device.Id, StringComparer.OrdinalIgnoreCase);
        return JsonSerializer.Serialize(new
        {
            schema = 1, appVersion, windowsBuild, preset = preset.ToString(), audioSkipped = choice.Skipped,
            devices = nodes.Select((device, i) =>
            {
                var item = planned.GetValueOrDefault(device.Id);
                return new
                {
                    alias = aliases[device.Id], parent = parents[i], @class = device.Class, hardwareId = HardwareId(device.Id),
                    service = device.Service, present = device.Present, problem = device.Problem,
                    decision = item?.Decision.ToString(), reason = item?.ReasonKey, caution = item?.CautionKey
                };
            }),
            audio = endpoints
        }, Indented);
    }

    // The second part of an id names the model only for these; elsewhere it can carry an address or a per-PC GUID.
    internal static string HardwareId(string id)
    {
        var parts = id.Split('\\');
        var model = parts[0].ToUpperInvariant() is "PCI" or "USB" or "HDAUDIO" or "ACPI" or "ROOT"
            || id.StartsWith(@"SWD\MSRRAS\", StringComparison.OrdinalIgnoreCase);
        return model && parts.Length > 1 ? parts[0] + "\\" + parts[1] : parts[0];
    }
}
