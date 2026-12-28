using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace TweakHub.Services;

/// <summary>A core network service as the registry describes it. Locked: a Deny entry stops Windows itself from writing the key.</summary>
internal sealed record NetworkServiceState(string Name, int? Start, bool Locked)
{
    /// <summary>Why the repair cannot unlock this key; empty when it can.</summary>
    public string Obstacle { get; init; } = string.Empty;
    public bool Disabled => Start == 4;
}

/// <summary>
/// Services the Windows network stack is built on. Some optimizers disable them and add Deny entries to their registry keys, so that
/// neither Windows Update nor "winsock reset" can put them back.
/// </summary>
internal static class NetworkServices
{
    internal const int NetSetupProblem = 56;
    internal const string Root = @"SYSTEM\CurrentControlSet\Services";
    internal const string BackupKey = @"SOFTWARE\TweakHub\NetworkServices";

    /// <summary>
    /// Windows 11 defaults, read on an unmodified build 26200 and compared with Microsoft's service guidance where it lists them.
    /// Core: without it the network, the firewall or the network settings stop working. The others only cost a feature.
    /// </summary>
    internal static readonly (string Name, int Start, bool Core)[] Defaults =
    [
        ("NetSetupSvc", 3, true), ("Dhcp", 2, true), ("Dnscache", 2, true), ("NlaSvc", 3, true), ("nsi", 2, true), ("netprofm", 3, true),
        ("Netman", 3, true), ("BFE", 2, true), ("mpssvc", 2, true), ("Wcmsvc", 2, true), ("WlanSvc", 2, false),
        ("Ndu", 2, false), ("NdisCap", 1, false), ("lltdio", 2, false), ("rspndr", 2, false), ("MsLldp", 2, false)
    ];

    // The accounts Windows uses to manage services. A Deny entry for any other account is not what blocks the key.
    private const string BlockingSid = @"^S-1-(1-0|5-(11|18|19|20|32-544|32-545|80-.+))$";

    internal const string InheritedObstacle = "inherited from the parent key";
    internal const string PermissionObstacle = "also blocks changing the permissions";

    internal static bool IsCore(string name) => Defaults.Any(service => service.Core && service.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    internal static NetworkServiceState[] Read() => Read(Registry.LocalMachine, Root);

    internal static NetworkServiceState[] Read(RegistryKey hive, string root)
    {
        var states = new List<NetworkServiceState>();
        foreach (var (name, _, _) in Defaults)
        {
            try
            {
                using var key = hive.OpenSubKey($@"{root}\{name}");
                if (key is null) continue;
                var (locked, obstacle) = Lock(key);
                states.Add(new(name, key.GetValue("Start") as int?, locked) { Obstacle = obstacle });
            }
            // Every account can read these keys on a normal Windows.
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException) 
            {
                states.Add(new(name, null, true) { Obstacle = PermissionObstacle });
            }
        }
        return [.. states];
    }

    // The accounts of the administrator who runs the repair.
    private const string AdministratorSid = "^S-1-(1-0|5-(11|32-544|32-545))$";

    private static (bool Locked, string Obstacle) Lock(RegistryKey key)
    {
        var security = key.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        var deny = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<RegistryAccessRule>()
            .Where(rule => rule.AccessControlType == AccessControlType.Deny && Matches(rule, BlockingSid)).ToArray();
        // An owner can change the permissions whatever they say.
        var administratorsOwn = security.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner && owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
        var needed = RegistryRights.QueryValues | (administratorsOwn ? 0 : RegistryRights.ReadPermissions | RegistryRights.ChangePermissions);
        return (deny.Length > 0,
            deny.Any(rule => rule.IsInherited) ? InheritedObstacle
            : deny.Any(rule => Matches(rule, AdministratorSid) && (rule.RegistryRights & needed) != 0) ? PermissionObstacle
            : string.Empty);

        static bool Matches(RegistryAccessRule rule, string accounts) => System.Text.RegularExpressions.Regex.IsMatch(rule.IdentityReference.Value, accounts);
    }

    /// <summary>
    /// Removes only blocking Deny entries and only touches a start type that says "disabled". The first original state is kept.
    /// Entries it cannot remove safely make it fail for that service, before anything is changed: inherited ones belong to a key that every
    /// service shares, and ones that deny the permissions themselves would need another owner or a privilege that ignores them.
    /// </summary>
    internal static string RepairScript(string hive = "LocalMachine", string root = Root, string backup = BackupKey) => $$"""
        {{Shared(hive, root, backup)}}
        $defaults = [ordered]@{ {{string.Join("; ", Defaults.Select(service => $"'{service.Name}' = {service.Start}"))}} }
        $changed = 0; $failed = @()
        foreach ($name in $defaults.Keys) {
            try {
                $key = $hive.OpenSubKey("$root\$name")
                if (-not $key) { continue }
                $deny = Get-Deny $key; $start = $key.GetValue('Start'); $key.Close()
                if ($deny.Count -eq 0 -and $start -ne 4) { continue }
                if (@($deny | Where-Object IsInherited).Count -gt 0) {
                    throw "a Deny entry is {{InheritedObstacle}}, which all services share. Nothing was changed; remove it there" }
                if ($deny.Count -gt 0) {
                    $key = try { $hive.OpenSubKey("$root\$name", 'ReadWriteSubTree', 'ReadPermissions, ChangePermissions') } catch {
                        throw 'a Deny entry {{PermissionObstacle}}. Nothing was changed' }
                    $security = $key.GetAccessControl('Access')
                }

                # Nothing is changed before the original state can be read back.
                $saved = $hive.CreateSubKey("$backup\$name")
                # A key can have no start type: then none is saved, and undo does not write one (0 would mean "start at boot").
                if ($null -eq $saved.GetValue('Deny')) {
                    if ($null -ne $start) { $saved.SetValue('Start', [int]$start, 'DWord') }
                    $saved.SetValue('Deny', [string[]]@($deny | ForEach-Object { "$($_.IdentityReference.Value);$([int]$_.RegistryRights);$([int]$_.InheritanceFlags);$([int]$_.PropagationFlags)" }), 'MultiString')
                }
                if (($null -ne $start -and $null -eq $saved.GetValue('Start')) -or $null -eq $saved.GetValue('Deny')) { throw 'the original state could not be saved' }
                $saved.Close()

                if ($deny.Count -gt 0) {
                    foreach ($rule in $deny) { $security.RemoveAccessRuleSpecific($rule) }
                    $key.SetAccessControl($security); $key.Close()
                }
                if ($start -eq 4) { Set-Start $name $defaults[$name] }

                $key = $hive.OpenSubKey("$root\$name")
                $left = Get-Deny $key
                $now = $key.GetValue('Start'); $key.Close()
                if ($left.Count -gt 0 -or $now -eq 4) { throw 'the key is still blocked or the service is still disabled' }
                Write-Output "${name}: start $start -> $now, Deny entries removed: $($deny.Count)"
                $changed++
            } catch { $failed += "${name}: $($_.Exception.Message)" }
        }
        if ($failed.Count -gt 0) { throw ("Not repaired:`n" + ($failed -join "`n")) }
        if ($changed -eq 0) { Write-Output 'VERIFIED:No network service is disabled or locked; nothing was changed.' }
        else { Write-Output "VERIFIED:$changed network services are enabled and unlocked. Restart Windows." }
        """;

    /// <summary>Puts back the start type and the Deny entries saved by the repair. It can only add Deny entries, never access.</summary>
    internal static string UndoScript(string hive = "LocalMachine", string root = Root, string backup = BackupKey) => $$"""
        {{Shared(hive, root, backup)}}
        $names = @({{string.Join(", ", Defaults.Select(service => $"'{service.Name}'"))}})
        $store = $hive.OpenSubKey($backup)
        if (-not $store) { Write-Output 'VERIFIED:There is no saved state to put back.'; return }
        $saved = @($store.GetSubKeyNames() | Where-Object { $names -contains $_ }); $store.Close()
        $failed = @()
        foreach ($name in $saved) {
            try {
                $state = $hive.OpenSubKey("$backup\$name")
                $start = $state.GetValue('Start'); $entries = @($state.GetValue('Deny')); $state.Close()
                if ($null -ne $start) {
                    if ($start -lt 0 -or $start -gt 4) { throw 'the saved start type is not valid' }
                    Set-Start $name $start
                    $key = $hive.OpenSubKey("$root\$name"); $now = $key.GetValue('Start'); $key.Close()
                    if ($now -ne $start) { throw 'the start type was not put back' }
                }
                if ($entries.Count -gt 0) {
                    $key = $hive.OpenSubKey("$root\$name", 'ReadWriteSubTree', 'ReadPermissions, ChangePermissions')
                    $security = $key.GetAccessControl('Access')
                    foreach ($entry in $entries) {
                        $part = $entry -split ';'
                        $security.AddAccessRule((New-Object Security.AccessControl.RegistryAccessRule([Security.Principal.SecurityIdentifier]$part[0],
                            [Security.AccessControl.RegistryRights][int]$part[1], [Security.AccessControl.InheritanceFlags][int]$part[2],
                            [Security.AccessControl.PropagationFlags][int]$part[3], [Security.AccessControl.AccessControlType]::Deny)))
                    }
                    $key.SetAccessControl($security)
                    # Windows can merge entries of the same account, so each one only has to be covered.
                    $back = Get-Deny $key; $key.Close()
                    foreach ($entry in $entries) {
                        $part = $entry -split ';'
                        if (-not ($back | Where-Object { $_.IdentityReference.Value -eq $part[0] -and ([int]$_.RegistryRights -band [int]$part[1]) -eq [int]$part[1] `
                            -and [int]$_.InheritanceFlags -eq [int]$part[2] -and [int]$_.PropagationFlags -eq [int]$part[3] })) { throw 'a Deny entry was not put back' }
                    }
                }
                $hive.DeleteSubKeyTree("$backup\$name")
                Write-Output "${name}: start $start, Deny entries added: $($entries.Count)"
            } catch { $failed += "${name}: $($_.Exception.Message)" }
        }
        if ($failed.Count -gt 0) { throw ("Not put back:`n" + ($failed -join "`n")) }
        Write-Output "VERIFIED:The saved state of $($saved.Count) network services is back. Restart Windows."
        """;

    private static string Shared(string hive, string root, string backup) => $$"""
        $hive = [Microsoft.Win32.RegistryKey]::OpenBaseKey({{PowerShellService.Literal(hive)}}, 'Registry64')
        $root = {{PowerShellService.Literal(root)}}
        $backup = {{PowerShellService.Literal(backup)}}
        $blocking = {{PowerShellService.Literal(BlockingSid)}}
        function Get-Deny($key) {
            , @($key.GetAccessControl('Access').GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) |
                Where-Object { $_.AccessControlType -eq 'Deny' -and $_.IdentityReference.Value -match $blocking })
        }
        function Set-Start([string]$name, [int]$value) {
            $service = $hive.OpenSubKey("$root\$name", 'ReadWriteSubTree', 'SetValue')
            $service.SetValue('Start', $value, 'DWord'); $service.Close()
        }
        """;
}
