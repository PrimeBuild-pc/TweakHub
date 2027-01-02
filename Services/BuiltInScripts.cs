using System.IO;
using System.Text.RegularExpressions;
using TweakHub.Localization;

namespace TweakHub.Services
{
    /// <summary>
    /// The built-in scripts: what each runs, whether it needs administrator rights, how many minutes it may take and
    /// whether playbooks may include it. The Scripts page and playbooks read this one table, so they cannot disagree.
    /// Playbooks take only unattended scripts; interactive, troubleshooting and reset scripts stay out.
    /// </summary>
    internal static class BuiltInScripts
    {
        public static readonly IReadOnlyDictionary<string, (bool Administrator, int Minutes, bool Playbook)> All =
            new Dictionary<string, (bool, int, bool)>
            {
                ["winget"] = (false, 15, false),
                ["gaming-runtimes"] = (false, 45, true),
                ["dotnet-developer-setup"] = (false, 120, true),
                ["ctt-winutil"] = (true, 30, false),
                ["change-local-password"] = (true, 10, false),
                ["dism-sfc-chkdsk"] = (true, 90, false),
                ["component-cleanup"] = (true, 60, true),
                ["temp-cleanup"] = (true, 30, true),
                ["shader-cache-cleanup"] = (false, 15, true),
                ["driver-backup"] = (true, 30, true),
                ["driver-restore"] = (true, 30, false),
                ["network-reset"] = (true, 15, false),
                ["network-services-repair"] = (true, 10, false),
                ["network-services-undo"] = (true, 10, false),
                ["windows-update-reset"] = (true, 20, false),
                ["microsoft-store-repair"] = (false, 20, false),
                ["gaming-services-repair"] = (true, 30, false),
                ["print-spooler-repair"] = (true, 10, false),
                ["onedrive-repair"] = (false, 15, false),
                ["wsl-setup"] = (true, 45, true),
                ["vmp-disable"] = (true, 20, false),
                ["vmp-enable"] = (true, 20, false),
                ["empty-standby-list"] = (true, 10, false),
                ["battery-health"] = (true, 5, false),
                ["remove-windows-ai"] = (true, 30, true),
                ["adobe-hosts-block"] = (true, 10, true),
                ["adobe-hosts-unblock"] = (true, 10, false),
            };

        public static IEnumerable<string> PlaybookIds => All.Where(script => script.Value.Playbook).Select(script => script.Key);

        private static string LoadWinGetScript()
        {
            var path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Scripts", "WinGetInstall.ps1");
            return System.IO.File.Exists(path)
                ? System.IO.File.ReadAllText(path)
                : throw new FileNotFoundException(L.Get("Scripts:WingetScriptMissingPreview"), path);
        }

        // The bundled bodies use standalone comments. Keep shell directives and leave the original script untouched.
        internal static string Preview(string id) => Regex.Replace(Body(id),
            @"^[ \t]*#(?!requires\b)[^\r\n]*(?:\r?\n|\z)", string.Empty,
            RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Trim();

        // The caller's folders, resolved before elevation. Portable: the backup travels with TweakHub on the USB drive;
        // installed: Documents, because gigabytes of drivers do not belong in the roaming AppData profile.
        internal static string DriverBackupPath => AppDataPath.IsPortable
            ? Path.Combine(AppDataPath.BasePath, "Drivers")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "TweakHub", "Drivers");

        /// <summary>Adds every driver package of a backup folder to Windows and installs it on matching devices.</summary>
        internal static string DriverRestoreScript(string source) => "$source = " + PowerShellService.Literal(source) + @"
$ErrorActionPreference = 'Stop'
$packages = @(Get-ChildItem -LiteralPath $source -Filter *.inf -Recurse -File)
if ($packages.Count -eq 0) { throw ""No driver package (.inf) found in $source"" }
""Installing $($packages.Count) driver packages from $source...""
& pnputil.exe /add-driver (Join-Path $source '*.inf') /subdirs /install
$code = $LASTEXITCODE
# 3010: a restart finishes the installation. 259: packages were added to the driver store but no device present needed them.
if ($code -notin 0, 259, 3010) { throw ""pnputil failed with exit code $code"" }
if ($code -eq 3010) { 'VERIFIED:Drivers installed. Restart Windows to finish.' } else { ""VERIFIED:$($packages.Count) driver packages added to Windows."" }
";

        private static string VirtualMachinePlatformScript(bool enable)
        {
            var (command, wanted, word) = enable ? ("Enable", "'Enabled', 'EnablePending'", "on") : ("Disable", "'Disabled', 'DisablePending'", "off");
            var all = enable ? " -All" : "";
            return $@"
# Source: https://support.microsoft.com/en-us/topic/a255f612-2949-4373-a566-ff6f3f474613
$ErrorActionPreference = 'Stop'
$name = 'VirtualMachinePlatform'
if ((Get-WindowsOptionalFeature -Online -FeatureName $name).State -in {wanted}) {{ Write-Output 'VERIFIED:Virtual Machine Platform is already {word}.'; return }}
{command}-WindowsOptionalFeature -Online -FeatureName $name{all} -NoRestart | Out-Null
if ((Get-WindowsOptionalFeature -Online -FeatureName $name).State -notin {wanted}) {{ throw 'Virtual Machine Platform could not be turned {word}.' }}
Write-Output 'VERIFIED:Virtual Machine Platform is {word}. Restart Windows to finish.'
";
        }

        /// <summary>The PowerShell a built-in script runs.</summary>
        public static string Body(string id) => id switch
        {
            "winget" => LoadWinGetScript(),
            // Shown as the preview only: the Scripts page runs the hash-approved copy through ThirdPartyScriptService.
            "ctt-winutil" => ThirdPartyScriptService.WinUtil.Command,
            "gaming-runtimes" => @"
$packages = @(
    'Microsoft.VCRedist.2005.x86', 'Microsoft.VCRedist.2005.x64',
    'Microsoft.VCRedist.2008.x86', 'Microsoft.VCRedist.2008.x64',
    'Microsoft.VCRedist.2010.x86', 'Microsoft.VCRedist.2010.x64',
    'Microsoft.VCRedist.2012.x86', 'Microsoft.VCRedist.2012.x64',
    'Microsoft.VCRedist.2013.x86', 'Microsoft.VCRedist.2013.x64',
    'Microsoft.VCRedist.2015+.x86', 'Microsoft.VCRedist.2015+.x64',
    'Microsoft.DirectX', 'CreativeTechnology.OpenAL', 'Microsoft.XNARedist',
    'Nvidia.PhysX', 'Nvidia.PhysXLegacy'
)
foreach ($package in $packages) {
    Write-Output ""Installing $package...""
    & winget.exe install --id $package --exact --silent --accept-source-agreements --accept-package-agreements --disable-interactivity
    if ($LASTEXITCODE -ne 0) { throw ""$package failed with exit code $LASTEXITCODE"" }
}
",
            "dotnet-developer-setup" => @"
$packages = 'Git.Git', 'Microsoft.DotNet.SDK.10'
foreach ($package in $packages) {
    Write-Output ""Installing $package...""
    & winget.exe install --id $package --exact --silent --accept-source-agreements --accept-package-agreements --disable-interactivity
    if ($LASTEXITCODE -ne 0) { throw ""$package failed with exit code $LASTEXITCODE"" }
}
Write-Output 'Installing Visual Studio Community with the .NET desktop workload...'
& winget.exe install --id Microsoft.VisualStudio.2022.Community --exact --silent --accept-source-agreements --accept-package-agreements --disable-interactivity --override '--wait --quiet --add Microsoft.VisualStudio.Workload.ManagedDesktop --includeRecommended'
if ($LASTEXITCODE -ne 0) { throw ""Visual Studio failed with exit code $LASTEXITCODE"" }
",
            "change-local-password" => @"
try {
    $targetUser = if ($env:TWEAKHUB_TARGET_USER) { $env:TWEAKHUB_TARGET_USER } else { $env:USERNAME }
    $account = Get-LocalUser -Name $targetUser -ErrorAction Stop
    if ($account.PrincipalSource -ne 'Local') { throw 'The current account is not a local Windows account.' }
    & net.exe user $targetUser '*'
    if ($LASTEXITCODE -ne 0) { throw ""net user failed with exit code $LASTEXITCODE"" }
    Write-Host '`nPassword changed successfully.' -ForegroundColor Green
} catch {
    Write-Host ""`n$($_.Exception.Message)"" -ForegroundColor Red
    Read-Host 'Press Enter to close'
    exit 1
}
Read-Host 'Press Enter to close'
",
            "dism-sfc-chkdsk" => @"
$commands = @(
    @{ Executable = 'DISM.exe'; Arguments = @('/Online', '/Cleanup-Image', '/CheckHealth') },
    @{ Executable = 'DISM.exe'; Arguments = @('/Online', '/Cleanup-Image', '/ScanHealth') },
    @{ Executable = 'DISM.exe'; Arguments = @('/Online', '/Cleanup-Image', '/RestoreHealth') },
    @{ Executable = 'sfc.exe'; Arguments = @('/scannow') },
    @{ Executable = 'chkdsk.exe'; Arguments = @($env:SystemDrive, '/scan') }
)
foreach ($command in $commands) {
    $executable = $command.Executable
    $arguments = $command.Arguments
    Write-Output ""`n> $executable $arguments""
    & $executable @arguments
    if ($LASTEXITCODE -ne 0) { throw ""$executable failed with exit code $LASTEXITCODE"" }
}
",
            "component-cleanup" => @"
& DISM.exe " + CleanupService.ComponentCleanupArguments + @"
if ($LASTEXITCODE -ne 0) { throw ""DISM failed with exit code $LASTEXITCODE"" }
",
            // The caller's temp folder: a standard user elevates as another account, whose GetTempPath is not theirs.
            "temp-cleanup" => "$userTemp = " + PowerShellService.Literal(Path.GetTempPath()) + @"
$ErrorActionPreference = 'Stop'
# Only files untouched for a day, so running installers and apps keep their current temp files.
$cutoff = (Get-Date).AddDays(-1)
$script:freed = 0
function Clear-Folder([string]$path) {
    foreach ($item in Get-ChildItem -LiteralPath $path -Force -ErrorAction SilentlyContinue) {
        # Never follow junctions or symbolic links out of the temp folder.
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
        if ($item.PSIsContainer) {
            Clear-Folder $item.FullName
            try { [IO.Directory]::Delete($item.FullName) } catch { }
        } elseif ($item.LastWriteTime -lt $cutoff) {
            try { Remove-Item -LiteralPath $item.FullName -Force -ErrorAction Stop; $script:freed += $item.Length } catch { }
        }
    }
}
foreach ($folder in @($userTemp, (Join-Path $env:SystemRoot 'Temp')) | Select-Object -Unique) {
    if (Test-Path -LiteralPath $folder) { Clear-Folder $folder }
}
" + CleanupService.DeliveryDeleteCommand + @" -Force -ErrorAction SilentlyContinue
'Freed {0:N1} MB of temporary files. Files in use or newer than one day were kept.' -f ($script:freed / 1MB)
",
            // Caches the GPU driver rebuilds on its own; files a running game holds open are skipped.
            "shader-cache-cleanup" => @"
$ErrorActionPreference = 'Stop'
$local = [Environment]::GetFolderPath('LocalApplicationData')
$low = Join-Path $env:USERPROFILE 'AppData\LocalLow'
$roots = @(
    'D3DSCache', 'AMD\DxCache', 'AMD\DxcCache', 'AMD\DX9Cache', 'AMD\VkCache', 'AMD\GLCache', 'AMD\OglCache',
    'NVIDIA\DXCache', 'NVIDIA\GLCache', 'Intel\ShaderCache' | ForEach-Object { Join-Path $local $_ }
) + @('AMD\DxCache', 'AMD\DxcCache', 'AMD\VkCache', 'NVIDIA\PerDriverVersion\DXCache', 'NVIDIA\PerDriverVersion\GLCache',
    'Intel\ShaderCache' | ForEach-Object { Join-Path $low $_ })
$script:freed = 0
$script:kept = 0
function Clear-Folder([string]$path) {
    foreach ($item in Get-ChildItem -LiteralPath $path -Force -ErrorAction SilentlyContinue) {
        # Never follow junctions or symbolic links out of the cache folder.
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
        if ($item.PSIsContainer) { Clear-Folder $item.FullName; continue }
        try { Remove-Item -LiteralPath $item.FullName -Force -ErrorAction Stop; $script:freed += $item.Length } catch { $script:kept++ }
    }
}
foreach ($root in $roots) {
    if (Test-Path -LiteralPath $root) { Clear-Folder $root }
}
'Freed {0:N1} MB of GPU shader caches. {1} files in use were kept.' -f ($script:freed / 1MB), $script:kept
",
            "driver-backup" => "$destination = " + PowerShellService.Literal(DriverBackupPath) + @"
$ErrorActionPreference = 'Stop'
$target = Join-Path $destination ('{0}-{1}' -f $env:COMPUTERNAME, (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $target -Force | Out-Null
& pnputil.exe /export-driver * $target
if ($LASTEXITCODE -ne 0) { throw ""pnputil failed with exit code $LASTEXITCODE"" }
$count = @(Get-ChildItem -LiteralPath $target -Filter *.inf -Recurse -File).Count
if ($count -eq 0) { throw 'pnputil exported no third-party driver package.' }
""VERIFIED:$count driver packages exported to $target""
",
            // The page asks for the folder; the preview shows the default backup location.
            "driver-restore" => DriverRestoreScript(DriverBackupPath),
            "network-reset" => @"
& ipconfig.exe /flushdns
if ($LASTEXITCODE -ne 0) { throw ""ipconfig failed with exit code $LASTEXITCODE"" }
& netsh.exe winsock reset
if ($LASTEXITCODE -ne 0) { throw ""Winsock reset failed with exit code $LASTEXITCODE"" }
$reset = @(& netsh.exe int ip reset)
$reset
if ($LASTEXITCODE -ne 0) {
    # Windows keeps one of its own registry keys that netsh may not rewrite, even as administrator, and netsh then
    # reports failure after resetting everything else. That single refusal, in the system language, is not one.
    $denied = (New-Object ComponentModel.Win32Exception 5).Message.TrimEnd('.')
    if (@($reset | Where-Object { $_.Trim().TrimEnd('.') -eq $denied }).Count -ne 1) { throw ""TCP/IP reset failed with exit code $LASTEXITCODE"" }
    'One protected Windows setting cannot be rewritten (access denied). All other TCP/IP components were reset.'
}
",
            "network-services-repair" => NetworkServices.RepairScript(),
            "network-services-undo" => NetworkServices.UndoScript(),
            "windows-update-reset" => @"
$services = 'bits', 'wuauserv', 'cryptsvc'
$stamp = Get-Date -Format yyyyMMddHHmmss
try {
    Stop-Service $services -Force -ErrorAction Stop
    $caches = (Join-Path $env:SystemRoot 'SoftwareDistribution'), (Join-Path $env:SystemRoot 'System32\catroot2')
    foreach ($cache in $caches) {
        if (Test-Path $cache) {
            $newName = '{0}.tweakhub-{1}' -f [IO.Path]::GetFileName($cache), $stamp
            Rename-Item $cache $newName -ErrorAction Stop
        }
    }
} finally {
    foreach ($service in $services) { Start-Service $service -ErrorAction Continue }
}
Write-Output 'Windows Update caches recreated.'
",
            "microsoft-store-repair" => @"
# Source: https://support.microsoft.com/account-billing/microsoft-store-doesn-t-open-126a875d-8b72-def1-0af6-d325276a058b
function Test-Store {
    $package = Get-AppxPackage Microsoft.WindowsStore -ErrorAction SilentlyContinue
    if (-not $package -or $package.Status -ne 'Ok' -or -not (Test-Path (Join-Path $package.InstallLocation 'AppxManifest.xml'))) { return $false }
    Start-Process 'ms-windows-store:'
    Start-Sleep -Seconds 5
    return [bool](Get-Process WinStore.App -ErrorAction SilentlyContinue)
}
if (Test-Store) { Write-Output 'VERIFIED:Microsoft Store is registered and opens.'; return }
& wsreset.exe
if (Test-Store) { Write-Output 'VERIFIED:Microsoft Store cache was reset and the app opens.'; return }
$package = Get-AppxPackage Microsoft.WindowsStore -ErrorAction SilentlyContinue
if ($package) { $package | Reset-AppxPackage }
if (Test-Store) { Write-Output 'VERIFIED:Microsoft Store was reset and opens.'; return }
if ($package) { Add-AppxPackage -DisableDevelopmentMode -Register (Join-Path $package.InstallLocation 'AppxManifest.xml') }
if (-not (Test-Store)) { throw 'Microsoft Store was reset and re-registered, but it still does not open. Run the DISM + SFC repair next.' }
Write-Output 'VERIFIED:Microsoft Store was re-registered and opens.'
",
            "gaming-services-repair" => @"
# Source: https://support.xbox.com/help/games-apps/troubleshooting/gaming-services-repair-tool
function Test-GamingServices {
    $package = Get-AppxPackage Microsoft.GamingServices -ErrorAction SilentlyContinue
    $services = @(Get-Service GamingServices,GamingServicesNet -ErrorAction SilentlyContinue)
    return $package -and $package.Status -eq 'Ok' -and $services.Count -eq 2
}
if (Test-GamingServices) { Write-Output 'VERIFIED:Xbox Gaming Services package and services are registered.'; return }
$tool = Join-Path $env:TEMP 'TweakHub-GamingRepairTool.exe'
try {
    Invoke-WebRequest 'https://aka.ms/GamingRepairTool' -OutFile $tool -UseBasicParsing
    $signature = Get-AuthenticodeSignature $tool
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'Microsoft') {
        throw 'The Gaming Services Repair Tool does not have the expected valid Microsoft signature.'
    }
    $process = Start-Process $tool -Wait -PassThru
    if ($process.ExitCode -notin 0, 3010) { throw ""Gaming Services Repair Tool failed with exit code $($process.ExitCode)."" }
    if (Test-GamingServices) { Write-Output 'VERIFIED:Xbox Gaming Services package and services were repaired.'; return }
    'Microsoft.GamingServices','Microsoft.GamingApp' | ForEach-Object {
        Get-AppxPackage $_ -ErrorAction SilentlyContinue | Reset-AppxPackage
    }
    $process = Start-Process $tool -Wait -PassThru
    if ($process.ExitCode -notin 0, 3010) { throw ""Gaming Services Repair Tool retry failed with exit code $($process.ExitCode)."" }
    if (-not (Test-GamingServices)) { throw 'Gaming Services is still unavailable. Restart Windows, then run this fix again.' }
    Write-Output 'VERIFIED:Xbox Gaming Services packages were reset and both services are registered.'
} finally {
    Remove-Item $tool -Force -ErrorAction SilentlyContinue
}
",
            "print-spooler-repair" => @"
# Source: https://support.microsoft.com/windows/hardware/printer/fix-printer-connection-and-printing-problems-in-windows
Get-Service Spooler -ErrorAction Stop | Out-Null
Stop-Service Spooler -Force
$queue = Join-Path $env:WINDIR 'System32\spool\PRINTERS'
Get-ChildItem $queue -Force -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction Stop
Set-Service Spooler -StartupType Automatic
Start-Service Spooler
if ((Get-Service Spooler).Status -ne 'Running' -or (Get-ChildItem $queue -Force -ErrorAction SilentlyContinue)) {
    throw 'Print Spooler did not return to a running state with an empty queue.'
}
Write-Output 'VERIFIED:Print Spooler is running and the print queue is empty.'
",
            "onedrive-repair" => @"
# Source: https://support.microsoft.com/onedrive/reset-onedrive
$paths = @(
    (Join-Path $env:LOCALAPPDATA 'Microsoft\OneDrive\OneDrive.exe'),
    (Join-Path $env:ProgramFiles 'Microsoft OneDrive\OneDrive.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Microsoft OneDrive\OneDrive.exe')
)
$client = $paths | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $client) { throw 'OneDrive is not installed.' }
Stop-Process -Name OneDrive -Force -ErrorAction SilentlyContinue
$reset = Start-Process $client -ArgumentList '/reset' -Wait -PassThru
if ($reset.ExitCode -ne 0) { throw ""OneDrive reset failed with exit code $($reset.ExitCode)."" }
Start-Process $client
Start-Sleep -Seconds 8
if (-not (Get-Process OneDrive -ErrorAction SilentlyContinue)) { throw 'OneDrive was reset but did not restart.' }
Write-Output 'VERIFIED:OneDrive was reset and restarted. Sync connections will be rebuilt.'
",
            "vmp-disable" => VirtualMachinePlatformScript(enable: false),
            "vmp-enable" => VirtualMachinePlatformScript(enable: true),
            "wsl-setup" => @"
# Source: https://learn.microsoft.com/windows/wsl/install
$features = 'Microsoft-Windows-Subsystem-Linux', 'VirtualMachinePlatform'
$restartRequired = $false
foreach ($feature in $features) {
    $state = (Get-WindowsOptionalFeature -Online -FeatureName $feature).State
    if ($state -ne 'Enabled') {
        $result = Enable-WindowsOptionalFeature -Online -FeatureName $feature -All -NoRestart
        $restartRequired = $restartRequired -or $result.RestartNeeded
    }
}
& wsl.exe --update
if ($LASTEXITCODE -ne 0 -and -not $restartRequired) { throw ""WSL update failed with exit code $LASTEXITCODE."" }
& wsl.exe --set-default-version 2
if ($LASTEXITCODE -ne 0 -and -not $restartRequired) { throw ""Setting WSL 2 as default failed with exit code $LASTEXITCODE."" }
$distros = @(& wsl.exe --list --quiet) -replace ""`0"", ''
if (-not ($distros -match '^Ubuntu')) {
    & wsl.exe --install --distribution Ubuntu --no-launch
    if ($LASTEXITCODE -ne 0 -and -not $restartRequired) { throw ""Ubuntu installation failed with exit code $LASTEXITCODE."" }
}
if ($restartRequired) { Write-Output 'VERIFIED:WSL features were enabled. Restart Windows to finish setup, then launch Ubuntu once.'; return }
& wsl.exe --status | Out-Null
if ($LASTEXITCODE -ne 0 -or -not ((@(& wsl.exe --list --quiet) -replace ""`0"", '') -match '^Ubuntu')) {
    throw 'WSL commands completed, but WSL 2 or Ubuntu could not be verified.'
}
Write-Output 'VERIFIED:WSL 2 is available and Ubuntu is registered.'
",
            "empty-standby-list" => @"
$ErrorActionPreference = 'Stop'
$command = Get-Command RAMMap64.exe, RAMMap.exe -ErrorAction SilentlyContinue | Select-Object -First 1
$executable = $command.Source
if (-not $executable) {
    $packageRoot = Join-Path $env:LOCALAPPDATA 'Microsoft\WinGet\Packages'
    $executable = Get-ChildItem $packageRoot -Filter 'RAMMap*.exe' -Recurse -ErrorAction SilentlyContinue |
        Where-Object Name -Match '^RAMMap(64)?\.exe$' |
        Select-Object -ExpandProperty FullName -First 1
}
if (-not $executable) { throw 'RAMMap was not found. Install Microsoft RAMMap from External Tools first.' }
$process = Start-Process -FilePath $executable -ArgumentList '-Et' -Wait -PassThru
if ($process.ExitCode -ne 0) { throw ""RAMMap failed with exit code $($process.ExitCode)"" }
Write-Output 'Standby list emptied once. Do not schedule this operation.'
",
            // Crosses the firmware's capacity data with a live measurement: drain and voltage sag under a short
            // all-core load, which a worn pack shows even when its reported capacity still looks fine.
            "battery-health" => @"
$ErrorActionPreference = 'Stop'
$report = Join-Path $env:TEMP ""tweakhub-battery-$PID.xml""
# Hidden window: on a PC without a usable battery service powercfg prints its error there, not in the result.
$powercfg = Start-Process powercfg.exe -ArgumentList ""/batteryreport /xml /output `""$report`"""" -Wait -PassThru -WindowStyle Hidden
if ($powercfg.ExitCode -eq 0) {
    try { [xml]$xml = Get-Content -LiteralPath $report -Raw } finally { Remove-Item -LiteralPath $report -ErrorAction SilentlyContinue }
    $packs = @($xml.BatteryReport.Batteries.Battery)
} else {
    # powercfg can be unavailable (disabled services): the same firmware data, read from the battery driver.
    $static = @(Get-CimInstance -Namespace root\wmi -ClassName BatteryStaticData -ErrorAction SilentlyContinue)
    $charged = @(Get-CimInstance -Namespace root\wmi -ClassName BatteryFullChargedCapacity -ErrorAction SilentlyContinue)
    $counts = @(Get-CimInstance -Namespace root\wmi -ClassName BatteryCycleCount -ErrorAction SilentlyContinue)
    $packs = @(for ($i = 0; $i -lt $static.Count; $i++) {
        [pscustomobject]@{ Manufacturer = $static[$i].ManufactureName; Id = $static[$i].DeviceName; Chemistry = '';
            DesignCapacity = $static[$i].DesignedCapacity; FullChargeCapacity = $charged[$i].FullChargedCapacity; CycleCount = $counts[$i].CycleCount }
    })
}
if ($packs.Count -eq 0) { throw 'No battery found.' }
$design = ($packs | ForEach-Object { [double]$_.DesignCapacity } | Measure-Object -Sum).Sum
$full = ($packs | ForEach-Object { [double]$_.FullChargeCapacity } | Measure-Object -Sum).Sum
$cycles = ($packs | ForEach-Object { [int]$_.CycleCount } | Measure-Object -Maximum).Maximum
if ($design -le 0 -or $full -le 0) { throw 'The battery firmware does not report its design or full charge capacity.' }
foreach ($pack in $packs) { (""Battery: $($pack.Manufacturer) $($pack.Id) $($pack.Chemistry)"").Trim() }
$wear = [Math]::Min(100, 100 * $full / $design)
""Design capacity: $([Math]::Round($design / 1000, 1)) Wh. Full charge capacity: $([Math]::Round($full / 1000, 1)) Wh ($([Math]::Round($wear))% of design).""
if ($full -gt $design * 1.05) { 'The firmware reports more than the design capacity: a new pack, or a gauge that needs a full charge and discharge to recalibrate.' }
if ($cycles -gt 0) { ""Charge cycles: $cycles"" } else { 'Charge cycles: not reported by the firmware' }

function Read-Battery {
    $s = @(Get-CimInstance -Namespace root\wmi -ClassName BatteryStatus)
    [pscustomobject]@{
        Online = [bool]($s | Where-Object PowerOnline)
        Rate = ($s | Measure-Object DischargeRate -Sum).Sum
        Volts = ($s | Measure-Object Voltage -Average).Average / 1000
        Remaining = ($s | Measure-Object RemainingCapacity -Sum).Sum
    }
}
function Measure-Window([int]$seconds) {
    $samples = @(1..$seconds | ForEach-Object { Start-Sleep -Seconds 1; Read-Battery })
    [pscustomobject]@{
        Watts = ($samples | Measure-Object Rate -Average).Average / 1000
        Volts = ($samples | Measure-Object Volts -Average).Average
        Online = [bool]($samples | Where-Object Online)
    }
}

$score = $wear
$notes = @()
if ($cycles -gt 1000) { $score -= 10; $notes += 'over 1000 cycles (-10)' } elseif ($cycles -gt 500) { $score -= 5; $notes += 'over 500 cycles (-5)' }
$start = Read-Battery
if ($start.Online) {
    'The charger is connected: the load test was skipped. Unplug it and run the test again for the drain and voltage measurement.'
} else {
    'Measuring at idle for 15 seconds, then under full CPU load for 45 seconds...'
    $idle = Measure-Window 15
    $until = [DateTime]::UtcNow.AddSeconds(45)
    $workers = foreach ($i in 1..[Environment]::ProcessorCount) {
        $shell = [powershell]::Create().AddScript({ param($until) while ([DateTime]::UtcNow -lt $until) { for ($n = 0; $n -lt 100000; $n++) { $x = [Math]::Sqrt($n) } } }).AddArgument($until)
        [pscustomobject]@{ Shell = $shell; Handle = $shell.BeginInvoke() }
    }
    try {
        Start-Sleep -Seconds 15
        $load = Measure-Window 30
    } finally {
        foreach ($worker in $workers) { $worker.Shell.Stop(); $worker.Shell.Dispose() }
    }
    $end = Read-Battery
    if ($idle.Online -or $load.Online) {
        'The charger was connected during the test: the load measurement was discarded.'
    } elseif ($idle.Watts -le 0 -or $load.Watts -le 0) {
        'The firmware does not report the discharge rate: the load measurement is not available.'
    } else {
        ""Power draw: $([Math]::Round($idle.Watts, 1)) W at idle, $([Math]::Round($load.Watts, 1)) W under load.""
        ""Estimated runtime from a full charge: $([Math]::Round($full / 1000 / $idle.Watts, 1)) h at idle, $([Math]::Round($full / 1000 / $load.Watts, 1)) h under load.""
        # Pack resistance from the voltage sag between the two currents, per series cell (about 3.7 V each).
        $current = $load.Watts / $load.Volts - $idle.Watts / $idle.Volts
        if ($current -gt 0.3 -and $idle.Volts -gt 0) {
            $cells = [Math]::Max(1, [Math]::Round($idle.Volts / 3.8))
            $resistance = 1000 * ($idle.Volts - $load.Volts) / $current / $cells
            if ($resistance -gt 0) {
                ""Voltage sag: $([Math]::Round($idle.Volts, 2)) V to $([Math]::Round($load.Volts, 2)) V, about $([Math]::Round($resistance)) mOhm per cell.""
                if ($resistance -gt 200) { $score -= 10; $notes += 'high internal resistance (-10)' } elseif ($resistance -gt 120) { $score -= 5; $notes += 'raised internal resistance (-5)' }
            }
        }
        # Gauges move in coarse steps: flag only a drop far beyond the energy the test actually used.
        $used = ($idle.Watts * 15 + $load.Watts * 45) * 1000 / 3600
        $dropped = $start.Remaining - $end.Remaining
        if ($dropped -gt 3 * $used + $full / 100) {
            $score -= 10; $notes += 'charge level falls faster than the energy used (-10)'
            ""The charge level fell $([Math]::Round($dropped)) mWh while the test used about $([Math]::Round($used)) mWh: a weak cell or a gauge that needs recalibration.""
        }
    }
}
$score = [Math]::Max(0, [Math]::Round($score))
$grade = if ($score -ge 80) { 'good' } elseif ($score -ge 60) { 'fair, expect shorter runtime' } else { 'worn, replacement recommended' }
if ($notes.Count) { ""Deductions: $($notes -join ', ')"" }
""Battery health: $score% ($grade)""
",
            "remove-windows-ai" => @"
$ErrorActionPreference = 'Stop'
function Get-AiSettingsVisibility($Current) {
    if ($null -eq $Current -or ($Current -is [string] -and $Current.Length -eq 0)) { return 'hide:aicomponents' }
    if ($Current -isnot [string] -or $Current -notmatch '^(hide|showonly):') { return $null }

    $prefix = $Matches[1]
    $entries = @($Current.Substring($prefix.Length + 1).Split(';') | Where-Object { $_ -ne '' })
    $hasAi = @($entries | Where-Object { $_.Trim() -eq 'aicomponents' }).Count -gt 0
    if ($prefix -eq 'hide') {
        if ($hasAi) { return $Current }
        if ($entries.Count -eq 0) { return $prefix + ':aicomponents' }
        return $Current.TrimEnd(';') + ';aicomponents'
    }
    if ($entries.Count -eq 0) { return $null }
    if (-not $hasAi) { return $Current }
    $others = @($entries | Where-Object { $_.Trim() -ne 'aicomponents' })
    if ($others.Count -eq 0) { return $null }
    return $prefix + ':' + ($others -join ';')
}

$policyPath = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer'
$policyKey = Get-Item -LiteralPath $policyPath -ErrorAction SilentlyContinue
$currentVisibility = if ($policyKey) { $policyKey.GetValue('SettingsPageVisibility') }
$visibility = Get-AiSettingsVisibility $currentVisibility
if ($null -eq $visibility) {
    Write-Warning 'Settings page visibility was left unchanged because the current policy could not be merged.'
} elseif ($visibility -cne $currentVisibility) {
    # New-Item -Force on an existing key deletes its values and subkeys: create the key only when it is missing.
    if (-not (Test-Path -LiteralPath $policyPath)) { New-Item -Path $policyPath -Force | Out-Null }
    New-ItemProperty -LiteralPath $policyPath -Name SettingsPageVisibility -PropertyType String -Value $visibility -Force | Out-Null
}
$notepadPath = 'HKLM:\SOFTWARE\Policies\WindowsNotepad'
if (-not (Test-Path $notepadPath)) { New-Item $notepadPath -Force | Out-Null }
New-ItemProperty $notepadPath -Name DisableAIFeatures -PropertyType DWord -Value 1 -Force | Out-Null
$paintPath = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Paint'
if (-not (Test-Path $paintPath)) { New-Item $paintPath -Force | Out-Null }
foreach ($name in 'DisableCocreator', 'DisableGenerativeFill', 'DisableImageCreator') {
    New-ItemProperty $paintPath -Name $name -PropertyType DWord -Value 1 -Force | Out-Null
}
Get-AppxPackage -AllUsers '*Copilot*' | ForEach-Object { Remove-AppxPackage -Package $_.PackageFullName -AllUsers }
Get-AppxPackage -AllUsers Microsoft.MicrosoftOfficeHub | ForEach-Object { Remove-AppxPackage -Package $_.PackageFullName -AllUsers }
Get-AppxPackage MicrosoftWindows.Client.CoreAI | ForEach-Object { Remove-AppxPackage -Package $_.PackageFullName }
if (Get-Service WSAIFabricSvc -ErrorAction SilentlyContinue) { Set-Service WSAIFabricSvc -StartupType Disabled }
if ((Get-WindowsOptionalFeature -Online -FeatureName Recall -ErrorAction SilentlyContinue).State -eq 'Enabled') {
    Disable-WindowsOptionalFeature -FeatureName Recall -Online -NoRestart | Out-Null
}
if (Get-Command winget.exe -ErrorAction SilentlyContinue) {
    $winget = Start-Process winget.exe -ArgumentList @('uninstall', '-e', '--name', 'Copilot', '--silent', '--force', '--accept-source-agreements') -Wait -PassThru -WindowStyle Hidden
    if ($winget.ExitCode -ne 0) { Write-Warning 'Copilot was not installed through WinGet or could not be removed.' }
}
Write-Output 'Available Windows AI components were disabled or removed. A restart is recommended.'
",
            "adobe-hosts-block" => @"
$ErrorActionPreference = 'Stop'
$hostsPath = Join-Path $env:SystemRoot 'System32\drivers\etc\hosts'
$start = '# TweakHub Adobe block START'
$end = '# TweakHub Adobe block END'
$pattern = '(?ms)^# TweakHub Adobe block START\r?\n.*?^# TweakHub Adobe block END\r?\n?'
$content = [IO.File]::ReadAllText($hostsPath)
$content = [regex]::Replace($content, $pattern, '')
$list = Invoke-RestMethod -Uri 'https://github.com/Ruddernation-Designs/Adobe-URL-Block-List/raw/refs/heads/master/hosts'
if ([string]::IsNullOrWhiteSpace([string]$list)) { throw 'Downloaded hosts list is empty.' }
$block = ""$start`r`n$([string]$list)`r`n$end`r`n""
[IO.File]::WriteAllText($hostsPath, $content.TrimEnd() + ""`r`n"" + $block, [Text.UTF8Encoding]::new($false))
& ipconfig.exe /flushdns | Out-Null
Write-Output 'Adobe block list added between TweakHub markers.'
",
            "adobe-hosts-unblock" => @"
$ErrorActionPreference = 'Stop'
$hostsPath = Join-Path $env:SystemRoot 'System32\drivers\etc\hosts'
$pattern = '(?ms)^# TweakHub Adobe block START\r?\n.*?^# TweakHub Adobe block END\r?\n?'
$content = [IO.File]::ReadAllText($hostsPath)
$updated = [regex]::Replace($content, $pattern, '')
[IO.File]::WriteAllText($hostsPath, $updated, [Text.UTF8Encoding]::new($false))
& ipconfig.exe /flushdns | Out-Null
Write-Output 'TweakHub Adobe block removed.'
",
            _ => throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown built-in script.")
        };
    }
}
