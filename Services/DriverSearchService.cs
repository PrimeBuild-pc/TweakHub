using System.Text.Json;

namespace TweakHub.Services;

internal static class DriverSearchService
{
    internal sealed record Candidate(string Title, string Manufacturer, string HardwareId);
    internal sealed record Result(string State, Candidate[] Candidates, string Detail);

    internal static IEnumerable<PnpDeviceInfo> Problems(IEnumerable<PnpDeviceInfo> devices) =>
        devices.Where(d => !d.Present || d.Problem != 0 || d.Category == DeviceCategory.Problem)
            .OrderBy(d => !d.Present ? 3 : d.Problem == 28 ? 0 : d.Problem == 22 ? 2 : 1)
            .ThenBy(d => d.DisplayName, StringComparer.CurrentCultureIgnoreCase);

    internal const string SearchScript = """
        $ErrorActionPreference = 'Stop'
        try {
            if ((Get-Service wuauserv).StartType -eq 'Disabled') { throw 'wuauserv: Disabled' }
            $searcher = (New-Object -ComObject Microsoft.Update.Session).CreateUpdateSearcher()
            $found = $searcher.Search("IsInstalled=0 and Type='Driver' and IsHidden=0")
            if ($found.ResultCode -ne 2) { throw "WUA ResultCode $($found.ResultCode)" }
            $rows = @(foreach ($item in $found.Updates) {
                [pscustomobject]@{Title=$item.Title; Manufacturer=$item.DriverManufacturer; HardwareId=$item.DriverHardwareID}
            })
            $result = @{ State='Complete'; Candidates=$rows; Detail='' }
        } catch {
            $errorCode = $_.Exception.GetBaseException().HResult.ToString('X8')
            $state = if ($errorCode -eq '80240025') { 'Policy' } else { 'Unavailable' }
            $result = @{ State=$state; Candidates=@(); Detail="$errorCode - $($_.Exception.Message)" }
        }
        $result | ConvertTo-Json -Compress -Depth 4
        """;

    internal static Result Match(Result search, IEnumerable<string> deviceIds)
    {
        if (search.State != "Complete") return search;
        var ids = deviceIds.Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (ids.Count == 0) return new("Unavailable", [], "");
        var candidates = search.Candidates.Where(c => ids.Contains(c.HardwareId)).ToArray();
        return new(candidates.Length == 0 ? "None" : "Found", candidates, "");
    }

    public static async Task<Result> SearchAsync(PnpDeviceInfo device)
    {
        var ids = DeviceTree.HardwareIds(device.Id).Concat(DeviceTree.CompatibleIds(device.Id)).ToArray();
        if (!device.Present || device.IsDisabled || ids.Length == 0) return new("Unavailable", [], "");
        var response = await PowerShellService.Instance.ExecuteScriptAsync(SearchScript + PowerShellService.AsciiJson, timeout: TimeSpan.FromMinutes(3));
        if (!response.Success) return new("Unavailable", [], response.Error);
        try { return Match(JsonSerializer.Deserialize<Result>(response.Output)!, ids); }
        catch (JsonException ex) { return new("Unavailable", [], ex.Message); }
    }
}
