using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using TweakHub.Models;

namespace TweakHub.Services;

internal sealed record InstalledTool(string? Location, string? Executable);

internal sealed class InstalledToolInventory
{
    // Installed apps TweakHub can open. Keyed by WinGet ID, or by name for cards that download a GitHub
    // installer; those are recognised only by the installer's own uninstall key.
    private static readonly Dictionary<string, (string Executable, string? UninstallId)> Launchers = new()
    {
        ["lostindark.DriverStoreExplorer"] = (@"^Rapr\.exe$", null),
        ["GlennDelahoy.SnappyDriverInstallerOrigin"] = (@"^SDIO(?:_(?:x64_)?R[0-9]+)?\.exe$", null),
        ["Blinue.Magpie"] = (@"^Magpie\.exe$", null),
        ["Reshade.Setup.AddonsSupport"] = (@"^(ReShade_Setup_[0-9.]+_Addon|Reshade\.Setup\.AddonsSupport)\.exe$", null),
        ["RHI"] = (@"^RHI\.exe$", "{05342962-55F5-4BA3-BFD3-DBA01D2B8BCB}_is1"),
        ["MFG SUPER MOTION"] = (@"^Mfg Super Motion\.exe$", "{6B2C3E1A-8D47-4F7B-9C55-2A1E7D90B3F4}_is1")
    };

    internal static bool HasLauncher(ExternalTool tool) => LauncherFor(tool) is not null;

    private static (string Executable, string? UninstallId)? LauncherFor(ExternalTool tool) =>
        !tool.IsCustom && Launchers.TryGetValue(string.IsNullOrWhiteSpace(tool.WingetId) ? tool.Name : tool.WingetId, out var launcher)
            ? launcher : null;

    internal sealed record Entry(string? Id, string? Name, string? Location, string? Executable, string? DisplayIcon = null);

    internal static async Task<Entry[]> ReadAsync()
    {
        const string script = """
            $entries = @(
                foreach ($hive in @('LocalMachine', 'CurrentUser')) {
                    foreach ($view in @('Registry64', 'Registry32')) {
                        $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey($hive, $view)
                        try {
                            $root = $base.OpenSubKey('SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall')
                            if ($null -eq $root) { continue }
                            try {
                                foreach ($id in $root.GetSubKeyNames()) {
                                    try {
                                        $key = $root.OpenSubKey($id)
                                        if ($null -eq $key) { continue }
                                        try {
                                            [pscustomobject]@{ Id = $id; Name = [string]$key.GetValue('DisplayName'); Location = [string]$key.GetValue('InstallLocation'); DisplayIcon = [string]$key.GetValue('DisplayIcon') }
                                        } finally { $key.Dispose() }
                                    } catch { }
                                }
                            } finally { $root.Dispose() }
                        } finally { $base.Dispose() }
                    }
                }
                foreach ($folder in @("$env:LOCALAPPDATA\Microsoft\WinGet\Packages", "$env:ProgramFiles\WinGet\Packages")) {
                    Get-ChildItem -LiteralPath $folder -Directory -ErrorAction SilentlyContinue | ForEach-Object {
                        $package = $_
                        [pscustomobject]@{ Id = $package.Name; Location = $package.FullName }
                        if ($package.Name -match '^(lostindark\.DriverStoreExplorer|GlennDelahoy\.SnappyDriverInstallerOrigin)(_|$)') {
                            Get-ChildItem -LiteralPath $package.FullName -File -Recurse -Filter '*.exe' -ErrorAction SilentlyContinue |
                                Where-Object Name -Match '^(Rapr|SDIO|SDIO_(x64_)?R[0-9]+)\.exe$' |
                                ForEach-Object { [pscustomobject]@{ Id = $package.Name; Executable = $_.FullName } }
                        }
                    }
                }
                $shell = New-Object -ComObject WScript.Shell
                foreach ($folder in @([Environment]::GetFolderPath('Programs'), [Environment]::GetFolderPath('CommonPrograms'))) {
                    if (-not $folder) { continue }
                    Get-ChildItem -LiteralPath $folder -File -Recurse -Filter '*.lnk' -ErrorAction SilentlyContinue |
                        Where-Object BaseName -Match '^(Rapr|Driver Store Explorer|SDIO|Snappy Driver Installer Origin)( \([0-9]+\))?$' |
                        ForEach-Object {
                            try {
                                $id = if ($_.BaseName -match '^(Rapr|Driver Store Explorer)') { 'lostindark.DriverStoreExplorer' }
                                      else { 'GlennDelahoy.SnappyDriverInstallerOrigin' }
                                [pscustomobject]@{ Id = $id; Executable = $shell.CreateShortcut($_.FullName).TargetPath }
                            } catch { }
                        }
                }
            )
            ConvertTo-Json -Compress -InputObject $entries
            """;
        var result = await PowerShellService.Instance.ExecuteScriptAsync(script + PowerShellService.AsciiJson, timeout: TimeSpan.FromSeconds(30));
        if (!result.Success) return [];
        try { return JsonSerializer.Deserialize<Entry[]>(result.Output) ?? []; }
        catch (JsonException) { return []; }
    }

    internal static InstalledTool? Find(ExternalTool tool, IEnumerable<Entry> entries)
    {
        var launcher = LauncherFor(tool);
        var byWinget = !string.IsNullOrWhiteSpace(tool.WingetId);
        if (!byWinget && launcher?.UninstallId is null) return null;
        var matches = entries.Where(entry => byWinget
            ? string.Equals(entry.Id, tool.WingetId, StringComparison.OrdinalIgnoreCase) ||
              entry.Id?.StartsWith(tool.WingetId + "_", StringComparison.OrdinalIgnoreCase) == true ||
              !tool.IsCustom && string.Equals(entry.Name, tool.Name, StringComparison.OrdinalIgnoreCase)
            : string.Equals(entry.Id, launcher!.Value.UninstallId, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (!byWinget && matches.Length == 0) return null;

        var folders = matches.Select(entry => entry.Location).OfType<string>().Where(IsLocalPath).Where(Directory.Exists)
            .Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var paths = matches.Select(entry => entry.Executable).OfType<string>().Where(IsLocalPath)
            .Concat(launcher is null ? [] : folders.SelectMany(ExecutablesIn))
            .Where(path => launcher is { } found &&
                Regex.IsMatch(Path.GetFileName(path), found.Executable, RegexOptions.IgnoreCase) && File.Exists(path))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (Environment.Is64BitOperatingSystem && paths.Any(path => Path.GetFileName(path).StartsWith("SDIO_x64_", StringComparison.OrdinalIgnoreCase)))
            paths = paths.Where(path => !Regex.IsMatch(Path.GetFileName(path), @"^SDIO_R[0-9]+\.exe$", RegexOptions.IgnoreCase)).ToArray();

        var locations = paths.Length > 0 ? paths.Select(Path.GetDirectoryName).OfType<string>() : folders;
        var distinctLocations = locations.Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        if (paths.Length == 0 && distinctLocations.Length == 0 && !matches.Any(entry => entry.Name is { Length: > 0 }))
            return null;
        return new(distinctLocations.Length == 1 ? distinctLocations[0] : null, paths.Length == 1 ? paths[0] : null);
    }

    internal static bool IsLocalPath(string path) => path.Length > 3 && char.IsAsciiLetter(path[0])
        && path[1] == ':' && path[2] == '\\' && !path.Contains('"') && !path.Any(char.IsControl);

    private static IEnumerable<string> ExecutablesIn(string folder) => Directory.EnumerateFiles(folder, "*.exe",
        new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true });
}
