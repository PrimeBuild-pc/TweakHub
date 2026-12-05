using System.IO;
using System.Text.Json;

namespace TweakHub.Services;

internal static class HardwareReportService
{
    private const string ResourceName = "TweakHub.Scripts.Collect-TweakHub-Hardware.cmd";
    private const string PayloadMarker = "\n# POWERSHELL PAYLOAD\n";

    public static async Task ExportAsync(string path)
    {
        using var resource = typeof(HardwareReportService).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("Hardware collector resource was not found.");
        using var reader = new StreamReader(resource);
        var source = (await reader.ReadToEndAsync().ConfigureAwait(false)).ReplaceLineEndings("\n");
        var marker = source.IndexOf(PayloadMarker, StringComparison.Ordinal);
        if (marker < 0) throw new InvalidOperationException("Hardware collector payload was not found.");

        var payload = source[(marker + PayloadMarker.Length)..];
        var command = "& {\n" + payload + "\n} -JsonOnly | ConvertTo-Json -Depth 12" + PowerShellService.AsciiJson;
        var result = await PowerShellService.Instance.ExecuteScriptAsync(command, timeout: TimeSpan.FromMinutes(5))
            .ConfigureAwait(false);
        if (!result.Success) throw new InvalidOperationException("Hardware collection failed.");

        using var report = JsonDocument.Parse(result.Output);
        if (!report.RootElement.TryGetProperty("Devices", out var devices) || devices.GetArrayLength() == 0)
            throw new InvalidDataException("Hardware report has no devices.");

        JsonStore.Save(path, report.RootElement);
    }
}
