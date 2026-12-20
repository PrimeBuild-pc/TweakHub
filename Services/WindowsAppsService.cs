using System.IO;
using System.Text.Json;

namespace TweakHub.Services;

internal sealed record WindowsAppCatalogEntry(string Name, string Family, string ProductId, string RemovalImpactKey);

internal sealed record WindowsAppPackage(string Name, string Version, string Family, string FullName, string Location, bool Protected)
{
    public WindowsAppCatalogEntry? Catalog => WindowsAppsService.Catalog.FirstOrDefault(
        entry => entry.Family.Equals(Family, StringComparison.OrdinalIgnoreCase));

    public bool CanRemove => Catalog is not null && !Protected && ManifestPath is not null;

    // Restrict registration to the exact package directory Windows reported on the default app volume.
    public string? ManifestPath
    {
        get
        {
            if (string.IsNullOrEmpty(FullName) || Path.GetFileName(FullName) != FullName) return null;
            var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps", FullName);
            return expected.Equals(Location, StringComparison.OrdinalIgnoreCase) ? Path.Combine(expected, "AppxManifest.xml") : null;
        }
    }
}

internal sealed record WindowsAppChange(string Family, bool Success, string Detail);

internal static class WindowsAppsService
{
    internal static IReadOnlyList<WindowsAppCatalogEntry> Catalog { get; } =
    [
        new("MSN News", "Microsoft.BingNews_8wekyb3d8bbwe", "9WZDNCRFHVFW", "Devices:InventoryAppImpactNews"),
        new("MSN Weather", "Microsoft.BingWeather_8wekyb3d8bbwe", "9WZDNCRFJ3Q2", "Devices:InventoryAppImpactWeather"),
        new("Microsoft Solitaire Collection", "Microsoft.MicrosoftSolitaireCollection_8wekyb3d8bbwe", "9WZDNCRFHWD2", "Devices:InventoryAppImpactSolitaire"),
        new("Feedback Hub", "Microsoft.WindowsFeedbackHub_8wekyb3d8bbwe", "9NBLGGH4R32N", "Devices:InventoryAppImpactFeedback")
    ];

    private const string Protection = """
        function Test-ProtectedApp($app) {
            return ($app.NonRemovable -or $app.IsFramework -or $app.IsResourcePackage -or $app.IsPartOfSystem -or
                [string]$app.SignatureKind -eq 'System' -or
                ([string]$app.InstallLocation).StartsWith("$env:SystemRoot\", [StringComparison]::OrdinalIgnoreCase))
        }
        """;

    internal static Task<WindowsAppPackage[]> ListAsync() => ReadJsonAsync<WindowsAppPackage>(Protection + """

        $apps = @(Get-AppxPackage -PackageTypeFilter Main -ErrorAction Stop | Where-Object { -not $_.IsFramework -and -not $_.IsResourcePackage } |
            ForEach-Object {
                [pscustomobject]@{ Name = [string]$_.Name; Version = [string]$_.Version; Family = [string]$_.PackageFamilyName
                    FullName = [string]$_.PackageFullName; Location = [string]$_.InstallLocation; Protected = [bool](Test-ProtectedApp $_) }
            })
        ConvertTo-Json -InputObject $apps -Compress
        """);

    internal static Task<WindowsAppChange[]> RemoveAsync(IReadOnlyList<WindowsAppPackage> packages)
    {
        if (packages.Count == 0 || packages.Any(package => !package.CanRemove))
            throw new InvalidOperationException("The selected apps do not support batch removal.");

        var targets = string.Join(",\n", packages.Select(package =>
            $"@{{Family={PowerShellService.Literal(package.Family)}; FullName={PowerShellService.Literal(package.FullName)}; Location={PowerShellService.Literal(package.Location)}}}"));
        return ReadJsonAsync<WindowsAppChange>(Protection + $$"""

            $targets = @(
                {{targets}}
            )
            $results = @(foreach ($target in $targets) {
                $success = $false
                $detail = ''
                try {
                    $family = @(Get-AppxPackage -PackageTypeFilter Main,Bundle -ErrorAction Stop |
                        Where-Object { $_.PackageFamilyName -eq $target.Family })
                    $app = $family | Where-Object { $_.PackageFullName -eq $target.FullName -and $_.InstallLocation -eq $target.Location }
                    if ($app -and -not (Test-ProtectedApp $app)) {
                        $bundle = @($family | Where-Object { $_.IsBundle })
                        if ($bundle.Count -le 1 -and ($bundle.Count -eq 0 -or -not (Test-ProtectedApp $bundle[0]))) {
                            $removal = if ($bundle.Count -eq 1) { $bundle[0] } else { $app }
                            Remove-AppxPackage -Package $removal.PackageFullName -Confirm:$false -ErrorAction Stop
                            $success = -not (Get-AppxPackage -PackageTypeFilter Main -ErrorAction Stop |
                                Where-Object { $_.PackageFamilyName -eq $target.Family })
                        }
                    }
                } catch { $detail = $_.Exception.Message }
                [pscustomobject]@{ Family = $target.Family; Success = $success; Detail = $detail }
            })
            ConvertTo-Json -InputObject $results -Compress
            """);
    }

    internal static async Task<WindowsAppChange> RestoreAsync(WindowsAppPackage package)
    {
        var manifest = package.ManifestPath;
        if (!package.CanRemove || !File.Exists(manifest)) return new(package.Family, false, "");
        var results = await ReadJsonAsync<WindowsAppChange>($$"""
            $family = {{PowerShellService.Literal(package.Family)}}
            $manifest = {{PowerShellService.Literal(manifest!)}}
            $success = $false
            $detail = ''
            try {
                $current = Get-AppxPackage -PackageTypeFilter Main -ErrorAction Stop | Where-Object { $_.PackageFamilyName -eq $family }
                if (-not $current -and (Test-Path -LiteralPath $manifest -PathType Leaf -ErrorAction Stop)) {
                    Add-AppxPackage -Path $manifest -Register -DisableDevelopmentMode -ErrorAction Stop
                }
                $success = [bool](Get-AppxPackage -PackageTypeFilter Main -ErrorAction Stop | Where-Object { $_.PackageFamilyName -eq $family })
            } catch { $detail = $_.Exception.Message }
            ConvertTo-Json -InputObject @([pscustomobject]@{ Family = $family; Success = $success; Detail = $detail }) -Compress
            """);
        return results.Single();
    }

    private static async Task<T[]> ReadJsonAsync<T>(string script)
    {
        var result = await PowerShellService.Instance.ExecuteScriptAsync("$ErrorActionPreference = 'Stop'\n" + script + PowerShellService.AsciiJson,
            timeout: TimeSpan.FromMinutes(3));
        if (!result.Success) throw new InvalidOperationException((result.Error.Length > 0 ? result.Error : result.Output).Trim());
        return JsonSerializer.Deserialize<T[]>(result.Output) ?? [];
    }
}
