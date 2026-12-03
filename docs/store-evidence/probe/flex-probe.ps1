# Runs INSIDE the Store package (Invoke-CommandInDesktopPackage), medium integrity, like TweakHub's UI process.
# Checks which writes reach Windows under the submitted Flexible Virtualization manifest (no allowElevation),
# then starts the three kinds of elevated child TweakHub uses (reg.exe, powercfg.exe, powershell.exe) through runas.
param([string]$Out = 'C:\vt2\results')
$ErrorActionPreference = 'Continue'
$log = Join-Path $Out 'probe.txt'
function L($m) { Add-Content -LiteralPath $log -Value ("[probe {0:HH:mm:ss}] {1}" -f (Get-Date), $m) }
Add-Type -Namespace P -Name N -MemberDefinition '[DllImport("kernel32.dll", CharSet=CharSet.Unicode)] public static extern int GetCurrentPackageFullName(ref int len, System.Text.StringBuilder name);'
$len = 256; $sb = New-Object System.Text.StringBuilder 256
L "package identity: rc=$([P.N]::GetCurrentPackageFullName([ref]$len, $sb)) name=$sb"
L ("integrity: " + ((whoami /groups | Select-String 'Mandatory Label') -replace '\s+', ' '))
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value

function W($key, $name) {
    # New-Item -Force would recreate (empty) an existing key: create it only when missing.
    try { if (!(Test-Path -LiteralPath $key)) { New-Item -Path $key -ErrorAction Stop | Out-Null }; New-ItemProperty -LiteralPath $key -Name $name -Value 1 -PropertyType DWord -Force -ErrorAction Stop | Out-Null; L "write OK: $key\$name" }
    catch { L "write FAILED: $key\$name : $($_.Exception.Message)" }
}
# Listed (ExcludedKeys) and unlisted HKCU keys, written by the packaged process like RegistryService does.
W 'HKCU:\Control Panel\Mouse' 'TweakHubProbe'
W 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' 'TweakHubProbe'
W 'HKCU:\Control Panel\Keyboard' 'TweakHubProbe'
W 'HKCU:\Software\TweakHubProbeUnlisted' 'TweakHubProbe'
# The same user's hive named through HKEY_USERS\<SID> (the form RegistryService scripts use).
W "Registry::HKEY_USERS\$sid\Software\TweakHubProbeHku" 'TweakHubProbe'
W "Registry::HKEY_USERS\$sid\Control Panel\Desktop" 'TweakHubProbeHku'

# Files: TweakHub's own folder (excluded), a new third-party folder, an existing third-party cache folder.
$data = Join-Path $env:LOCALAPPDATA 'TweakHub\Store\Data'
New-Item -ItemType Directory -Force $data | Out-Null
Set-Content -LiteralPath (Join-Path $data 'registry-backup.json') -Value '[{"probe":"backup"}]'
L "wrote backup: $data\registry-backup.json"
New-Item -ItemType Directory -Force (Join-Path $env:LOCALAPPDATA 'TweakHubProbeOther') | Out-Null
Set-Content -LiteralPath (Join-Path $env:LOCALAPPDATA 'TweakHubProbeOther\new.txt') -Value 'x'
$cache = Join-Path $env:LOCALAPPDATA 'NVIDIA\DXCache'
Remove-Item -LiteralPath (Join-Path $cache 'probe-delete.bin') -Force -ErrorAction SilentlyContinue
L ("cache file deleted as seen inside: " + !(Test-Path (Join-Path $cache 'probe-delete.bin')))
Set-Content -LiteralPath (Join-Path $cache 'probe-new.bin') -Value 'x'

# A non-elevated child (a script TweakHub runs without UAC) inherits the package context.
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'flex-plain.ps1') -Out $Out
L "non-elevated child exit: $LASTEXITCODE"

# Elevated children, started like RegistryService.RunElevatedReg, PowerService and PowerShellService (ShellExecute runas).
function E($file, $arguments) {
    try { $p = Start-Process $file -Verb RunAs -Wait -PassThru -WindowStyle Hidden -ArgumentList $arguments -ErrorAction Stop; L "elevated $([IO.Path]::GetFileName($file)) exit: $($p.ExitCode)" }
    catch { L "elevated $([IO.Path]::GetFileName($file)) FAILED to start: $($_.Exception.Message)" }
}
E "$env:SystemRoot\System32\reg.exe" "add HKLM\SOFTWARE\TweakHubProbe /v reg /t REG_DWORD /d 1 /f"
E "$env:SystemRoot\System32\powercfg.exe" "/getactivescheme"
E "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" ('-NoProfile -ExecutionPolicy Bypass -File "{0}" -Out "{1}" -Data "{2}" -Sid {3}' -f (Join-Path $PSScriptRoot 'flex-child.ps1'), $Out, $data, $sid)
L ("UI sees child's undo record: " + (Test-Path (Join-Path $data 'undo.json')))
L 'probe done'
