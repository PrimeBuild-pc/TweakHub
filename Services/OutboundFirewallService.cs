using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TweakHub.Localization;

namespace TweakHub.Services;

public sealed record OutboundApp(string Path, string Signature)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string? Warning => OutboundFirewallService.WarningFor(Path, Signature);
    public bool HasWarning => Warning is not null;
}

public sealed record BlockedApp(string Path, int Count, string LastDestination)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Details => L.Format("Security:OutboundBlockedDetails", Count, LastDestination);
}

public sealed record OutboundState(bool Blocking, bool RevertPending, string? Refusal, IReadOnlyList<OutboundApp> Apps);

/// <summary>Previous values, saved before the first block so Turn off restores exactly what was there.</summary>
public sealed class OutboundBackup
{
    public Dictionary<string, string> Profiles { get; set; } = [];
    public string Audit { get; set; } = "";
}

/// <summary>
/// Opt-in outbound blocking with Windows Firewall: default outbound action Block on all three profiles,
/// with allow rules only in the TweakHub group. Never imports or exports a whole firewall policy.
/// </summary>
public sealed class OutboundFirewallService
{
    public static OutboundFirewallService Instance { get; } = new(AppDataPath.UndoPath);

    internal const string Group = "TweakHub Outbound";
    internal const string RevertTask = "TweakHub Outbound Revert";
    internal const int RevertSeconds = 60;
    // Filtering Platform Connection: failure auditing writes event 5157 for each blocked connection.
    internal const string AuditSubcategory = "{0CCE9226-69AE-11D9-BED3-505054503030}";
    internal static readonly string[] Profiles = ["Domain", "Private", "Public"];

    /// <summary>Windows services that need the internet; each gets a rule scoped to its own service SID.</summary>
    internal static readonly string[] EssentialServices = ["wuauserv", "BITS", "DoSvc", "UsoSvc", "W32Time", "CryptSvc", "NlaSvc", "WinDefend"];
    /// <summary>SYSTEM, LOCAL SERVICE and NETWORK SERVICE: a program without administrator rights cannot run as these.</summary>
    internal const string SystemAccounts = "D:(A;;CC;;;SY)(A;;CC;;;LS)(A;;CC;;;NS)";

    private static readonly string[] ScriptHosts =
        ["powershell.exe", "pwsh.exe", "cmd.exe", "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe", "svchost.exe", "conhost.exe"];

    private readonly string _path;
    private readonly Func<string, Task<PowerShellResult>> _run;

    internal OutboundFirewallService(string dataPath, Func<string, Task<PowerShellResult>>? run = null)
    {
        _path = Path.Combine(dataPath, "outbound-firewall.json");
        _run = run ?? (script => PowerShellService.Instance.ExecuteScriptAsync(script, requireAdministrator: true, timeout: TimeSpan.FromMinutes(2)));
    }

    public bool HasBackup => File.Exists(_path);

    internal static string? WarningFor(string path, string signature)
    {
        var name = Path.GetFileName(path);
        if (ScriptHosts.Contains(name, StringComparer.OrdinalIgnoreCase)) return L.Get("Security:OutboundWarnScriptHost");
        var userWritable = path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\Temp\", StringComparison.OrdinalIgnoreCase);
        if (userWritable && !string.Equals(signature, "Valid", StringComparison.OrdinalIgnoreCase)) return L.Get("Security:OutboundWarnUnsigned");
        if (Regex.IsMatch(path, @"\\(app-)?\d+(\.\d+){1,3}\\|\\WindowsApps\\", RegexOptions.IgnoreCase)) return L.Get("Security:OutboundWarnVersioned");
        return null;
    }

    internal const string StatusScript = """
        $ErrorActionPreference = 'Stop'
        $profiles = @(Get-NetFirewallProfile -PolicyStore ActiveStore | ForEach-Object {
            [pscustomobject]@{ Name = [string]$_.Name; Enabled = [string]$_.Enabled; Outbound = [string]$_.DefaultOutboundAction; Local = [string]$_.AllowLocalFirewallRules } })
        $policy = @('DomainProfile','PrivateProfile','PublicProfile' | Where-Object {
            $key = Get-ItemProperty -LiteralPath "HKLM:\SOFTWARE\Policies\Microsoft\WindowsFirewall\$_" -ErrorAction SilentlyContinue
            $null -ne $key -and ($null -ne $key.DefaultOutboundAction -or $null -ne $key.EnableFirewall) }).Count -gt 0
        $thirdParty = @(Get-CimInstance -Namespace root/SecurityCenter2 -ClassName FirewallProduct -ErrorAction SilentlyContinue | ForEach-Object displayName)
        # User rules have a program and no service; the essential rules have a service or a local-user condition instead.
        $apps = @(Get-NetFirewallRule -Group 'TweakHub Outbound' -ErrorAction SilentlyContinue |
            Where-Object { ($_ | Get-NetFirewallServiceFilter).Service -eq 'Any' } | Get-NetFirewallApplicationFilter |
            Where-Object { $_.Program -and $_.Program -ne 'Any' } |
            ForEach-Object { $p = [Environment]::ExpandEnvironmentVariables($_.Program)
                [pscustomobject]@{ Path = $p; Signature = if (Test-Path -LiteralPath $p) { [string](Get-AuthenticodeSignature -LiteralPath $p).Status } else { 'Missing' } } })
        $task = $null -ne (Get-ScheduledTask -TaskName 'TweakHub Outbound Revert' -ErrorAction SilentlyContinue)
        [pscustomobject]@{ Profiles = $profiles; Policy = $policy; ThirdParty = $thirdParty; Apps = $apps; RevertPending = $task } | ConvertTo-Json -Compress -Depth 4
        """ + PowerShellService.AsciiJson;

    internal static OutboundState ParseStatus(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var outbound = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? refusal = null;
        foreach (var profile in JsonRead.Items(root, "Profiles"))
        {
            var name = JsonRead.Text(profile, "Name");
            outbound[name] = JsonRead.Text(profile, "Outbound");
            if (!string.Equals(JsonRead.Text(profile, "Enabled"), "True", StringComparison.OrdinalIgnoreCase)) refusal ??= L.Get("Security:OutboundRefuseOff");
            if (string.Equals(JsonRead.Text(profile, "Local"), "False", StringComparison.OrdinalIgnoreCase)) refusal ??= L.Get("Security:OutboundRefuseLocalRules");
        }
        if (JsonRead.Bool(root, "Policy")) refusal ??= L.Get("Security:OutboundRefusePolicy");
        var thirdParty = JsonRead.Texts(root, "ThirdParty").Where(name => !string.IsNullOrWhiteSpace(name)).ToList();
        if (thirdParty.Count > 0) refusal ??= L.Format("Security:OutboundRefuseThirdParty", string.Join(", ", thirdParty));
        var apps = JsonRead.Items(root, "Apps")
            .Select(item => new OutboundApp(JsonRead.Text(item, "Path"), JsonRead.Text(item, "Signature")))
            .DistinctBy(app => app.Path, StringComparer.OrdinalIgnoreCase).OrderBy(app => app.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var blocking = outbound.Count == Profiles.Length && outbound.Values.All(value => string.Equals(value, "Block", StringComparison.OrdinalIgnoreCase));
        return new OutboundState(blocking, JsonRead.Bool(root, "RevertPending"), refusal, apps);
    }

    private OutboundBackup LoadBackup() => JsonStore.Load<OutboundBackup>(_path);

    public async Task<OutboundState> GetStateAsync()
    {
        var result = await _run(StatusScript);
        if (!result.Success) throw new InvalidOperationException(result.Error);
        return ParseStatus(result.Output);
    }

    private static string Quote(string value) => PowerShellService.Literal(value);

    internal static string ValidateProgram(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException(L.Get("Security:OutboundOnlyLocalExe"));
        var full = Path.GetFullPath(path);
        if (!full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || full.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException(L.Get("Security:OutboundOnlyLocalExe"));
        return full;
    }

    internal static string AllowScript(string path) => $$"""
        $ErrorActionPreference = 'Stop'
        $program = {{Quote(ValidateProgram(path))}}
        if (-not (Test-Path -LiteralPath $program -PathType Leaf)) { throw 'File not found.' }
        if (-not (Get-NetFirewallRule -Group 'TweakHub Outbound' -ErrorAction SilentlyContinue | Get-NetFirewallApplicationFilter | Where-Object { $_.Program -eq $program })) {
            New-NetFirewallRule -DisplayName ('TweakHub Outbound: ' + [IO.Path]::GetFileName($program)) -Group 'TweakHub Outbound' -Direction Outbound -Action Allow -Program $program | Out-Null
        }
        """;

    internal static string RemoveScript(string path) => $$"""
        $ErrorActionPreference = 'Stop'
        $program = {{Quote(ValidateProgram(path))}}
        Get-NetFirewallRule -Group 'TweakHub Outbound' -ErrorAction SilentlyContinue |
            Where-Object { ($_ | Get-NetFirewallApplicationFilter).Program -eq $program } | Remove-NetFirewallRule
        """;

    internal static string RestoreCommand(OutboundBackup backup)
    {
        var builder = new StringBuilder();
        foreach (var name in Profiles)
        {
            var value = backup.Profiles.GetValueOrDefault(name, "NotConfigured");
            if (value is not ("Allow" or "Block" or "NotConfigured")) value = "NotConfigured";
            builder.Append($"Set-NetFirewallProfile -Name {name} -DefaultOutboundAction {value}; ");
        }
        return builder.ToString();
    }

    internal static string AuditRestoreCommand(OutboundBackup backup) =>
        $"auditpol /set /subcategory:'{AuditSubcategory}' /failure:{(backup.Audit.Contains("Failure", StringComparison.OrdinalIgnoreCase) ? "enable" : "disable")} | Out-Null; ";

    internal static string EnableScript(OutboundBackup backup)
    {
        // The revert runs as SYSTEM from an encoded command: no script file that a user could rewrite.
        var revert = RestoreCommand(backup) + AuditRestoreCommand(backup)
            + "Get-NetFirewallRule -Group '" + Group + "' -ErrorAction SilentlyContinue | Remove-NetFirewallRule; "
            + $"Unregister-ScheduledTask -TaskName '{RevertTask}' -Confirm:$false";
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(revert));
        var services = string.Join(",", EssentialServices.Select(name => $"'{name}'"));
        return $$"""
            $ErrorActionPreference = 'Stop'
            foreach ($service in @({{services}})) {
                if (-not (Get-Service -Name $service -ErrorAction SilentlyContinue)) { continue }
                $name = "TweakHub Outbound: service $service"
                if (Get-NetFirewallRule -DisplayName $name -ErrorAction SilentlyContinue) { continue }
                $program = if ($service -eq 'WinDefend') { 'Any' } else { '%SystemRoot%\system32\svchost.exe' }
                New-NetFirewallRule -DisplayName $name -Group 'TweakHub Outbound' -Direction Outbound -Action Allow -Program $program -Service $service | Out-Null
            }
            # Delivery Optimization and Defender connect outside their service SID; programs run as the user stay blocked.
            if (-not (Get-NetFirewallRule -DisplayName 'TweakHub Outbound: Windows system accounts' -ErrorAction SilentlyContinue)) {
                New-NetFirewallRule -DisplayName 'TweakHub Outbound: Windows system accounts' -Group 'TweakHub Outbound' -Direction Outbound -Action Allow -LocalUser '{{SystemAccounts}}' | Out-Null
            }
            auditpol /set /subcategory:'{{AuditSubcategory}}' /failure:enable | Out-Null
            $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument '-NoProfile -NonInteractive -EncodedCommand {{encoded}}'
            $trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).AddSeconds({{RevertSeconds}})
            $settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
            Register-ScheduledTask -TaskName '{{RevertTask}}' -Action $action -Trigger $trigger -Settings $settings -Principal (New-ScheduledTaskPrincipal -UserId 'SYSTEM' -RunLevel Highest) -Force | Out-Null
            Set-NetFirewallProfile -All -DefaultOutboundAction Block
            """;
    }

    internal const string ConfirmScript = """
        $ErrorActionPreference = 'Stop'
        Unregister-ScheduledTask -TaskName 'TweakHub Outbound Revert' -Confirm:$false -ErrorAction SilentlyContinue
        """;

    internal static string DisableScript(OutboundBackup backup) => $$"""
        $ErrorActionPreference = 'Stop'
        Unregister-ScheduledTask -TaskName '{{RevertTask}}' -Confirm:$false -ErrorAction SilentlyContinue
        {{RestoreCommand(backup)}}
        {{AuditRestoreCommand(backup)}}
        Get-NetFirewallRule -Group 'TweakHub Outbound' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
        """;

    internal const string ReadBackupScript = """
        $ErrorActionPreference = 'Stop'
        [pscustomobject]@{
            Profiles = @(Get-NetFirewallProfile | ForEach-Object { [pscustomobject]@{ Name = [string]$_.Name; Outbound = [string]$_.DefaultOutboundAction } })
            Audit = [string]((auditpol /get /subcategory:'{0CCE9226-69AE-11D9-BED3-505054503030}' /r | ConvertFrom-Csv).'Inclusion Setting')
        } | ConvertTo-Json -Compress -Depth 3
        """ + PowerShellService.AsciiJson;

    internal static OutboundBackup ParseBackup(string json)
    {
        using var document = JsonDocument.Parse(json);
        var backup = new OutboundBackup { Audit = JsonRead.Text(document.RootElement, "Audit") };
        foreach (var profile in JsonRead.Items(document.RootElement, "Profiles"))
            backup.Profiles[JsonRead.Text(profile, "Name")] = JsonRead.Text(profile, "Outbound");
        return backup;
    }

    /// <summary>Saves the previous values once, then blocks with a revert scheduled <see cref="RevertSeconds"/> seconds later.</summary>
    public async Task EnableAsync()
    {
        var state = await GetStateAsync();
        if (state.Refusal is not null) throw new InvalidOperationException(state.Refusal);
        if (!HasBackup)
        {
            var read = await _run(ReadBackupScript);
            if (!read.Success) throw new InvalidOperationException(read.Error);
            var backup = ParseBackup(read.Output);
            // Already blocked by someone else: Turn off must not leave it blocked by restoring "Block".
            if (backup.Profiles.Values.Any(value => value == "Block")) throw new InvalidOperationException(L.Get("Security:OutboundAlreadyBlocked"));
            JsonStore.Save(_path, backup);
        }
        var result = await _run(EnableScript(LoadBackup()));
        if (!result.Success) throw new InvalidOperationException(result.Error);
    }

    /// <summary>Keeps the block: cancels the timed revert. False when it already ran.</summary>
    public async Task<bool> ConfirmAsync()
    {
        var result = await _run(ConfirmScript);
        if (!result.Success) throw new InvalidOperationException(result.Error);
        return (await GetStateAsync()).Blocking;
    }

    public async Task DisableAsync()
    {
        var result = await _run(DisableScript(LoadBackup()));
        if (!result.Success) throw new InvalidOperationException(result.Error);
        File.Delete(_path);
    }

    public async Task AllowAsync(string path)
    {
        var result = await _run(AllowScript(path));
        if (!result.Success) throw new InvalidOperationException(result.Error);
    }

    public async Task RemoveAsync(string path)
    {
        var result = await _run(RemoveScript(path));
        if (!result.Success) throw new InvalidOperationException(result.Error);
    }

    internal const string BlockedScript = """
        $ErrorActionPreference = 'Stop'
        $events = @(Get-WinEvent -FilterHashtable @{ LogName = 'Security'; Id = 5157; StartTime = (Get-Date).AddHours(-1) } -MaxEvents 2000 -ErrorAction SilentlyContinue)
        @($events | ForEach-Object {
            $data = @{}; ([xml]$_.ToXml()).Event.EventData.Data | ForEach-Object { $data[$_.Name] = $_.'#text' }
            if ($data.Direction -eq '%%14593' -and $data.Application) { [pscustomobject]@{ Application = $data.Application; Destination = "$($data.DestAddress):$($data.DestPort)" } }
        } | Group-Object Application | ForEach-Object { [pscustomobject]@{ Application = $_.Name; Count = $_.Count; Last = $_.Group[0].Destination } }) | ConvertTo-Json -Compress
        """ + PowerShellService.AsciiJson;

    /// <summary>Outbound connections blocked in the last hour, from Security event 5157, by application.</summary>
    public async Task<IReadOnlyList<BlockedApp>> GetBlockedAsync(IReadOnlyCollection<string> allowed)
    {
        var result = await _run(BlockedScript);
        if (!result.Success) throw new InvalidOperationException(result.Error);
        return ParseBlocked(string.IsNullOrWhiteSpace(result.Output) ? "[]" : result.Output, DevicePathMap(), allowed);
    }

    internal static IReadOnlyList<BlockedApp> ParseBlocked(string json, IReadOnlyDictionary<string, string> devices, IReadOnlyCollection<string> allowed)
    {
        using var document = JsonDocument.Parse(json);
        return JsonRead.Items(document.RootElement)
            .Select(item => new BlockedApp(ToDosPath(JsonRead.Text(item, "Application"), devices), JsonRead.Int(item, "Count") ?? 0, JsonRead.Text(item, "Last")))
            .Where(app => app.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Path.IsPathRooted(app.Path)
                && !allowed.Contains(app.Path, StringComparer.OrdinalIgnoreCase))
            .OrderByDescending(app => app.Count).ToList();
    }

    internal static string ToDosPath(string devicePath, IReadOnlyDictionary<string, string> devices)
    {
        foreach (var (device, drive) in devices)
            if (devicePath.StartsWith(device + @"\", StringComparison.OrdinalIgnoreCase))
                return drive + devicePath[device.Length..];
        return devicePath;
    }

    private static Dictionary<string, string> DevicePathMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var buffer = new StringBuilder(1024);
        foreach (var drive in Environment.GetLogicalDrives())
        {
            var letter = drive.TrimEnd('\\');
            if (QueryDosDevice(letter, buffer, buffer.Capacity) > 0) map[buffer.ToString()] = letter;
        }
        return map;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDevice(string deviceName, StringBuilder targetPath, int max);
}
