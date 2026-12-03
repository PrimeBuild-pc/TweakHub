# Elevated child started by flex-probe.ps1 through runas, as TweakHub starts its hash-checked PowerShell scripts.
param([string]$Out, [string]$Data, [string]$Sid)
$log = Join-Path $Out 'probe.txt'
function L($m) { Add-Content -LiteralPath $log -Value ("[child {0:HH:mm:ss}] {1}" -f (Get-Date), $m) }
Add-Type -Namespace C -Name N -MemberDefinition '[DllImport("kernel32.dll", CharSet=CharSet.Unicode)] public static extern int GetCurrentPackageFullName(ref int len, System.Text.StringBuilder name);'
$len = 256; $sb = New-Object System.Text.StringBuilder 256
L "package identity: rc=$([C.N]::GetCurrentPackageFullName([ref]$len, $sb)) name=$sb"
L ("integrity: " + ((whoami /groups | Select-String 'Mandatory Label') -replace '\s+', ' '))
L ("child sees UI backup: " + (Test-Path (Join-Path $Data 'registry-backup.json')))
Set-Content -LiteralPath (Join-Path $Data 'undo.json') -Value '{"probe":"undo"}'
# Startup page in the Store build: a user Run value removed and restored by the elevated child through HKEY_USERS\<SID>.
$hive = [Microsoft.Win32.RegistryKey]::OpenBaseKey('Users', 'Registry64')
$run = $hive.CreateSubKey("$Sid\Software\Microsoft\Windows\CurrentVersion\Run")
$run.SetValue('TweakHubProbeRestored', 'C:\Windows\System32\notepad.exe', 'String')
$run.SetValue('TweakHubProbeDeleted', 'C:\Windows\System32\notepad.exe', 'String')
$run.DeleteValue('TweakHubProbeDeleted')
$run.Close()
L 'child wrote and deleted user Run values through HKEY_USERS'
exit 0
