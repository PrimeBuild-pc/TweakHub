# Non-elevated child started by flex-probe.ps1 (as TweakHub starts scripts that need no UAC): does it keep the package context?
param([string]$Out)
$log = Join-Path $Out 'probe.txt'
function L($m) { Add-Content -LiteralPath $log -Value ("[plain {0:HH:mm:ss}] {1}" -f (Get-Date), $m) }
Add-Type -Namespace Q -Name N -MemberDefinition '[DllImport("kernel32.dll", CharSet=CharSet.Unicode)] public static extern int GetCurrentPackageFullName(ref int len, System.Text.StringBuilder name);'
$len = 256; $sb = New-Object System.Text.StringBuilder 256
L "package identity: rc=$([Q.N]::GetCurrentPackageFullName([ref]$len, $sb)) name=$sb"
L ("integrity: " + ((whoami /groups | Select-String 'Mandatory Label') -replace '\s+', ' '))
New-Item 'HKCU:\Software\TweakHubProbeChild' -Force | Out-Null
New-ItemProperty 'HKCU:\Software\TweakHubProbeChild' -Name v -Value 1 -PropertyType DWord -Force | Out-Null
L 'wrote HKCU\Software\TweakHubProbeChild\v'
