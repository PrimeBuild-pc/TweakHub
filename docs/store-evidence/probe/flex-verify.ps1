# Runs OUTSIDE any package, as the same user: what Windows and other apps actually see after flex-probe.ps1.
param([Parameter(Mandatory)][string]$Pfn, [string]$Out = 'C:\vt2\results')
$o = Join-Path $Out 'verify.txt'
function L($m) { Add-Content -LiteralPath $o -Value $m }
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
L "=== verify $Pfn at $(Get-Date -Format s), build $([Environment]::OSVersion.Version) ==="
function Show-Value($key, $name, $expect) {
    $v = (Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue).$name
    L ("{0,-9} real hive {1}\{2} = {3}" -f $expect, $key, $name, $(if ($null -eq $v) { '<missing>' } else { $v }))
}
Show-Value 'HKCU:\Control Panel\Mouse' 'TweakHubProbe' 'listed'
Show-Value 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' 'TweakHubProbe' 'listed'
Show-Value 'HKCU:\Control Panel\Keyboard' 'TweakHubProbe' 'unlisted'
Show-Value 'HKCU:\Software\TweakHubProbeUnlisted' 'TweakHubProbe' 'unlisted'
Show-Value 'HKCU:\Software\TweakHubProbeHku' 'TweakHubProbe' 'unl-HKU'
Show-Value 'HKCU:\Control Panel\Desktop' 'TweakHubProbeHku' 'list-HKU'
Show-Value 'HKCU:\Software\TweakHubProbeChild' 'v' 'child'
Show-Value 'HKLM:\SOFTWARE\TweakHubProbe' 'reg' 'elevated'
Show-Value 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' 'TweakHubProbeRestored' 'elevated'
Show-Value 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' 'TweakHubProbeDeleted' 'elevated'
$real = Join-Path $env:LOCALAPPDATA 'TweakHub\Store\Data'
foreach ($f in 'registry-backup.json', 'undo.json') { L "file $f real path: $(Test-Path (Join-Path $real $f))" }
L "new third-party folder file real: $(Test-Path (Join-Path $env:LOCALAPPDATA 'TweakHubProbeOther\new.txt'))"
L "existing cache file still at real path (delete virtualized if True): $(Test-Path (Join-Path $env:LOCALAPPDATA 'NVIDIA\DXCache\probe-delete.bin'))"
L "new file in existing cache folder real: $(Test-Path (Join-Path $env:LOCALAPPDATA 'NVIDIA\DXCache\probe-new.bin'))"
L "private package hive exists: $(Test-Path (Join-Path $env:LOCALAPPDATA "Packages\$Pfn\SystemAppData\Helium\User.dat"))"
Get-ChildItem (Join-Path $env:LOCALAPPDATA "Packages\$Pfn\LocalCache") -Recurse -File -Force -ErrorAction SilentlyContinue |
    ForEach-Object { L "in package LocalCache: $($_.FullName.Substring($env:LOCALAPPDATA.Length))" }
Get-Content (Join-Path $Out 'probe.txt') -ErrorAction SilentlyContinue | ForEach-Object { L "  $_" }
