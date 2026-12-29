using TweakHub.Localization;

namespace TweakHub.Services;

/// <summary>
/// HP firmware can pause and resume charging on command (type 0x2B of the BIOS WMI interface), but forgets the level to
/// stop at. A task running as SYSTEM watches the level and gives the command. When the task is stopped, charging resumes.
/// The task does not run while the PC sleeps; Modern Standby stops it too, after a few seconds. So it keeps Windows awake until
/// the limit is reached, and pauses the charge at the level it has when the user puts the PC to sleep earlier.
/// </summary>
internal static class HpChargePause
{
    internal const string TaskName = "TweakHub Charge Limit";

    internal static readonly string[] Windows = ["Custom:75-80", "Custom:65-70", "Custom:55-60", "Custom:85-90"];

    // Only automatic (0) and pause (5) are ever written. Some firmware wants four empty bytes when reading, some none.
    private const string Firmware =
        "function Send-Hp($method,$command,$data){" +
        "$p=@{Sign=[byte[]](83,69,67,85);Command=[uint32]$command;CommandType=[uint32]43;Size=[uint32]$data.Length};" +
        "if($data.Length){$p.hpqBData=[byte[]]$data};" +
        "$in=New-CimInstance -Namespace root/wmi -ClassName hpqBDataIn -ClientOnly -Property $p;" +
        "$i=@(Get-CimInstance -Namespace root/wmi -ClassName hpqBIntM -ErrorAction Stop)[0];" +
        "$o=(Invoke-CimMethod -InputObject $i -MethodName $method -Arguments @{InData=$in} -ErrorAction Stop).OutData;" +
        "if($o.rwReturnCode -ne 0){throw ('HP firmware: '+$o.rwReturnCode)};$o.Data};" +
        "function Test-Pause{try{$d=Send-Hp hpqBIOSInt4 1 @(0,0,0,0)}catch{$d=Send-Hp hpqBIOSInt4 1 @()};@($d)[0] -in 4,5};" +
        "function Set-Pause($on){$null=Send-Hp hpqBIOSInt0 2 @(0,(5*[int]$on),0,0)};";

    /// <summary>
    /// Whether charging should be paused. Between the two levels nothing changes, so it does not switch on and off.
    /// While the PC sleeps ($held) it is paused at any level.
    /// </summary>
    internal const string WantFunction =
        "function Want($p,$ac,$paused,$held){" +
        "if($held -and $ac){return $true};" +
        "if($p -gt 100){return $paused};" +
        "if($p -le $start){return $false};" +
        "if($ac -and $p -ge $stop){return $true};" +
        "return $paused};";

    /// <summary>
    /// Pauses or resumes, and returns whether Windows has to stay awake; the screen may turn off. $held: the pause is only there
    /// because the PC went to sleep while charging, so waking undoes it. A charger connected during sleep does not count: an
    /// empty battery must still charge, and Windows goes back to sleep even when asked to stay awake, so the limit may not hold
    /// until the PC wakes. $free: that pause still has to be undone, and stays set until the firmware did it.
    /// </summary>
    internal const string TurnFunction =
        "$last=$null;$held=$false;$slept=$false;$free=$false;" +
        "function Turn($p,$ac,$charging,$sleep){" +
        "if(-not $sleep){$script:slept=$false};if($script:held -and -not ($sleep -and $ac)){$script:held=$false;$script:free=$true};" +
        // The firmware may forget the pause during sleep, so its state is read every time. On battery there is nothing to do.
        "if($ac -or $script:free -or ($p -le $start -and $script:last -ne $false)){" +
        "$set=Test-Pause;$paused=$set -and -not $script:free;" +
        "if($sleep -and $ac -and -not ($script:slept -or $paused)){$script:held=$true};" +
        "$script:last=Want $p $ac $paused $script:held;if($script:last -ne $set){Set-Pause $script:last};$script:free=$false};" +
        "$script:slept=$sleep;" +
        "$ac -and $charging -and -not $script:last -and $p -lt $stop};" +
        // A single firmware error does not let the PC fall asleep half charged.
        "$stay=$false;$failed=0;function Stay($p,$ac,$charging,$sleep){" +
        "try{$script:stay=Turn $p $ac $charging $sleep;$script:failed=0}catch{if(++$script:failed -gt 3){$script:stay=$false}};$ac -and $script:stay};";

    // Classic sleep (S3): Windows calls On before it sleeps (4) and after it wakes (7, 18), and waits for the answer, so the
    // pause has to be set before On returns. Modern Standby tells only the programs of the signed-in user. There the change of
    // session in the event log is the sign: 2 is asleep, 1 only the screen off. The task then has about five seconds before
    // Windows stops it. No wake: 2 to 1, a short activity during sleep; reason 5, the screen that a newly connected charger
    // turns on for five seconds; 3, hibernation. Waiting for Handled keeps a wake from being lost when a sleep follows at once.
    // ~ stands for a double quote, which a command line argument cannot contain.
    private const string Sleep =
        "Add-Type -ReferencedAssemblies System.Core -TypeDefinition ('using System;using System.Threading;using System.Runtime.InteropServices;using System.Text.RegularExpressions;using System.Diagnostics.Eventing.Reader;public static class Sleep{" +
        "delegate uint Callback(IntPtr context,uint type,IntPtr setting);struct Recipient{public Callback Function;public IntPtr Context;}" +
        "[DllImport(~powrprof.dll~)]static extern uint PowerRegisterSuspendResumeNotification(uint flags,ref Recipient recipient,out IntPtr handle);" +
        "[DllImport(~kernel32.dll~)]static extern uint SetThreadExecutionState(uint state);" +
        "static Recipient recipient;static IntPtr handle;static EventLogWatcher log;static volatile bool suspended,standby;public static bool Now{get{return suspended||standby;}}" +
        "public static AutoResetEvent Changed=new AutoResetEvent(false);public static ManualResetEvent Handled=new ManualResetEvent(false);" +
        "static uint On(IntPtr context,uint type,IntPtr setting){if(type==4||type==7||type==18){" +
        "suspended=type==4;Handled.Reset();Changed.Set();if(suspended)Handled.WaitOne(5000);}return 0;}" +
        "public static void Session(string xml){if(!Regex.IsMatch(xml,~PreviousSessionType.>2<.*NextSessionType.>1<|NextSessionType.>3<|Reason.>5<~))standby=Regex.IsMatch(xml,~NextSessionType.>2<~);Handled.Reset();Changed.Set();}" +
        "public static void Watch(){recipient.Function=On;if(PowerRegisterSuspendResumeNotification(2,ref recipient,out handle)!=0)throw new Exception();" +
        "log=new EventLogWatcher(new EventLogQuery(~System~,PathType.LogName,~*[System[Provider[@Name=''Microsoft-Windows-Kernel-Power''] and EventID=566]]~));" +
        "log.EventRecordWritten+=(sender,e)=>{try{Session(e.EventRecord.ToXml());Handled.WaitOne(1000);}catch{}};log.Enabled=true;}" +
        // ES_CONTINUOUS, with ES_SYSTEM_REQUIRED or without. Windows drops the request by itself when the process ends.
        "public static void Prevent(bool on){SetThreadExecutionState(on?0x80000001:0x80000000);}}').Replace([char]126,[char]34);" +
        "[Sleep]::Watch();";

    internal static string BuildScript(int start, int stop) =>
        $"$start={start};$stop={stop};" + Firmware + WantFunction + TurnFunction + "$ErrorActionPreference='Stop';" +
        "Add-Type -AssemblyName System.Windows.Forms;" + Sleep + ScheduledTaskXml.FindConsole +
        "$exit=New-Object Threading.ManualResetEvent $false;$exit.SafeWaitHandle=New-Object Microsoft.Win32.SafeHandles.SafeWaitHandle $console.Handle,$false;" +
        "do{$sleep=[Sleep]::Now;try{$s=[System.Windows.Forms.SystemInformation]::PowerStatus;" +
        // .NET turns an unknown level into 100%.
        "$b=[int]$s.BatteryChargeStatus;$p=if($b -eq 255){255}else{[int](100*$s.BatteryLifePercent)};" +
        "[Sleep]::Prevent((Stay $p ($s.PowerLineStatus -eq 'Online') (($b -band 8) -ne 0) $sleep))" +
        // A turn that began before the PC started to sleep must not answer for it.
        "}catch{[Sleep]::Prevent($false)};if([Sleep]::Now -eq $sleep){$null=[Sleep]::Handled.Set()}" +
        "}until([Threading.WaitHandle]::WaitAny([Threading.WaitHandle[]]@($exit,[Sleep]::Changed),30000) -eq 0);Set-Pause $false";

    /// <summary>PowerShell lines that set $r.pause, and $r.current when the task exists. They need no administrator.</summary>
    internal const string Read = $$"""
        $r.pause = [bool](Get-CimClass -Namespace root/wmi -ClassName hpqBIntM -ErrorAction SilentlyContinue)
        try {
            $scheduler = New-Object -ComObject Schedule.Service
            $scheduler.Connect()
            $task = $scheduler.GetFolder('\').GetTask('{{TaskName}}')
            # 4 is running: a task that was disabled or ended limits nothing.
            if ($task.State -eq 4 -and $task.Xml -match '\$start=(\d{1,3});\$stop=(\d{1,3});') { $r.current = "Custom:$($Matches[1])-$($Matches[2])" }
        } catch { }
        """;

    /// <summary>Deletes the task, if there is one, and lets the battery charge normally again.</summary>
    internal const string Remove = Firmware + $$"""

        $scheduler = New-Object -ComObject Schedule.Service
        $scheduler.Connect()
        $folder = $scheduler.GetFolder('\')
        $task = try { $folder.GetTask('{{TaskName}}') } catch { $null }
        if ($task) {
            $task.Stop(0)
            $folder.DeleteTask('{{TaskName}}', 0)
        }
        # Deleting the task elsewhere does not end the copy that is running: it stops when its console does.
        Get-CimInstance Win32_Process -Filter "Name='conhost.exe'" | Where-Object { $_.CommandLine -match '\$start=\d+;\$stop=\d+;function Send-Hp' } |
            ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
        $paused = try { Test-Pause } catch { $false }
        if ($task -or $paused) {
            Set-Pause $false
            if (Test-Pause) { throw 'HP firmware: charging is still paused' }
        }
        """;

    internal static string Install(int start, int stop)
    {
        if (start < 40 || stop > 95 || start >= stop) throw new ArgumentOutOfRangeException(nameof(stop));
        var xml = ScheduledTaskXml.Build(L.Get("Battery:LimitTitle"), null, ScheduledTaskXml.PowerShellArguments(BuildScript(start, stop)));
        // Everyone may read the task, so TweakHub can show the limit without asking for administrator approval.
        return Firmware + $"\ntry {{ $null = Test-Pause }} catch {{ throw {PowerShellService.Literal(L.Get("Battery:LimitUnsupported"))} }}\n" + Remove + $$"""

            try {
            $task = $folder.RegisterTask('{{TaskName}}', {{PowerShellService.Literal(xml)}}, 6, 'S-1-5-18', $null, 5, 'D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FR;;;BU)')
            $null = $task.Run($null)
            Start-Sleep -Seconds 5
            if ($folder.GetTask('{{TaskName}}').State -ne 4) { throw {{PowerShellService.Literal(L.Get("Tweaks:TweakVerificationFailed"))}} }
            } catch {
                try { $folder.DeleteTask('{{TaskName}}', 0) } catch { }
                Set-Pause $false
                throw
            }
            """;
    }
}
