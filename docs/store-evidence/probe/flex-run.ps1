# In the guest, elevated (PowerShell Direct). Installs the test-signed Store package, then runs flex-probe.ps1 inside it
# from a scheduled task in the user's interactive session with the LIMITED (medium integrity) UAC token, like a normal
# TweakHub start. The user must be signed in on the VM console. UAC is set to elevate administrators without a prompt
# for the run (the request still goes through the UAC service and the linked token) and put back afterwards.
param([Parameter(Mandatory)][string]$Msix, [Parameter(Mandatory)][string]$Cer, [Parameter(Mandatory)][string]$User)
$ErrorActionPreference = 'Stop'
$dir = 'C:\vt2'; $out = "$dir\results"
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force $out | Out-Null
Import-Certificate -FilePath $Cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null
Get-AppxPackage LorenzoMassafra.TweakHub | Remove-AppxPackage
Add-AppxPackage -Path $Msix
$pkg = Get-AppxPackage LorenzoMassafra.TweakHub
"installed $($pkg.PackageFullName)"
# Clean state, plus one existing third-party cache file the probe deletes.
Remove-Item (Join-Path $env:LOCALAPPDATA 'TweakHub'), (Join-Path $env:LOCALAPPDATA 'TweakHubProbeOther') -Recurse -Force -ErrorAction SilentlyContinue
foreach ($k in 'HKCU:\Software\TweakHubProbeUnlisted', 'HKCU:\Software\TweakHubProbeHku', 'HKCU:\Software\TweakHubProbeChild', 'HKLM:\SOFTWARE\TweakHubProbe') { Remove-Item $k -Recurse -Force -ErrorAction SilentlyContinue }
foreach ($k in 'HKCU:\Control Panel\Mouse', 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced', 'HKCU:\Control Panel\Keyboard', 'HKCU:\Control Panel\Desktop', 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run') {
    foreach ($n in 'TweakHubProbe', 'TweakHubProbeHku', 'TweakHubProbeRestored', 'TweakHubProbeDeleted') { Remove-ItemProperty $k -Name $n -ErrorAction SilentlyContinue }
}
$cache = Join-Path $env:LOCALAPPDATA 'NVIDIA\DXCache'; New-Item -ItemType Directory -Force $cache | Out-Null
Set-Content (Join-Path $cache 'probe-delete.bin') 'x'; Remove-Item (Join-Path $cache 'probe-new.bin') -ErrorAction SilentlyContinue

$policy = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
$consent = (Get-ItemProperty $policy).ConsentPromptBehaviorAdmin
Set-ItemProperty $policy ConsentPromptBehaviorAdmin 0
try {
    $inner = "Invoke-CommandInDesktopPackage -PackageFamilyName '$($pkg.PackageFamilyName)' -AppId App -Command powershell.exe -Args '-NoProfile -ExecutionPolicy Bypass -File $dir\flex-probe.ps1 -Out $out'"
    $action = New-ScheduledTaskAction -Execute powershell.exe -Argument "-NoProfile -ExecutionPolicy Bypass -Command `"$inner`""
    $principal = New-ScheduledTaskPrincipal -UserId $User -LogonType Interactive -RunLevel Limited
    Register-ScheduledTask -TaskName TweakHubFlexProbe -Action $action -Principal $principal -Force | Out-Null
    Start-ScheduledTask -TaskName TweakHubFlexProbe
    for ($i = 0; $i -lt 120 -and !((Test-Path "$out\probe.txt") -and (Select-String "$out\probe.txt" -Pattern 'probe done' -Quiet)); $i++) { Start-Sleep 1 }
    "task result: $((Get-ScheduledTaskInfo TweakHubFlexProbe).LastTaskResult)"
} finally {
    Unregister-ScheduledTask -TaskName TweakHubFlexProbe -Confirm:$false -ErrorAction SilentlyContinue
    Set-ItemProperty $policy ConsentPromptBehaviorAdmin $consent
}
& "$dir\flex-verify.ps1" -Pfn $pkg.PackageFamilyName -Out $out
Get-Content "$out\verify.txt"
