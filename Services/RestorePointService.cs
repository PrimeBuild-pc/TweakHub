namespace TweakHub.Services;

internal static class RestorePointService
{
    internal static Task<PowerShellResult> CreateAsync()
    {
        var description = $"TweakHub - {Guid.NewGuid():N}";
        return PowerShellService.Instance.ExecuteScriptAsync($$"""
            $description = '{{description}}'
            Checkpoint-Computer -Description $description -RestorePointType MODIFY_SETTINGS -ErrorAction Stop
            if (-not (Get-ComputerRestorePoint -ErrorAction Stop | Where-Object Description -eq $description)) {
                throw 'Windows did not create the requested restore point.'
            }
            """, requireAdministrator: true, timeout: TimeSpan.FromMinutes(5));
    }
}
