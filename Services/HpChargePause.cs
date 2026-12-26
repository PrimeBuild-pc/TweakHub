using TweakHub.Localization;

namespace TweakHub.Services;

/// <summary>
/// HP firmware can pause and resume charging on command (type 0x2B of the BIOS WMI interface), but forgets the level to
/// stop at. A task running as SYSTEM watches the level and gives the command. When the task is stopped, charging resumes.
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

    /// <summary>Whether charging should be paused. Between the two levels nothing changes, so it does not switch on and off.</summary>
    internal const string WantFunction =
        "function Want($p,$ac,$paused){" +
        "if($p -gt 100){return $paused};" +
        "if($p -le $start){return $false};" +
        "if($ac -and $p -ge $stop){return $true};" +
        "return $paused};";

    internal static string BuildScript(int start, int stop) =>
        $"$start={start};$stop={stop};" + Firmware + WantFunction +
        "Add-Type -AssemblyName System.Windows.Forms;" + ScheduledTaskXml.FindConsole +
        "$last=$null;do{try{" +
        "$s=[System.Windows.Forms.SystemInformation]::PowerStatus;$p=[int](100*$s.BatteryLifePercent);$ac=$s.PowerLineStatus -eq 'Online';" +
        // The firmware may forget the pause during sleep, so its state is read every time. On battery there is nothing to do.
        "if($ac -or ($p -le $start -and $last -ne $false)){$paused=Test-Pause;$last=Want $p $ac $paused;if($last -ne $paused){Set-Pause $last}}" +
        "}catch{}}until($console.WaitForExit(30000));Set-Pause $false";

    /// <summary>PowerShell lines that set $r.pause, and $r.current when the task exists. They need no administrator.</summary>
    internal const string Read = $$"""
        $r.pause = [bool](Get-CimClass -Namespace root/wmi -ClassName hpqBIntM -ErrorAction SilentlyContinue)
        try {
            $scheduler = New-Object -ComObject Schedule.Service
            $scheduler.Connect()
            if ($scheduler.GetFolder('\').GetTask('{{TaskName}}').Xml -match '\$start=(\d{1,3});\$stop=(\d{1,3});') { $r.current = "Custom:$($Matches[1])-$($Matches[2])" }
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
            Set-Pause $false
            if (Test-Pause) { throw 'HP firmware: charging is still paused' }
        }
        """;

    internal static string Install(int start, int stop)
    {
        if (start < 40 || stop > 95 || start >= stop) throw new ArgumentOutOfRangeException(nameof(stop));
        var xml = ScheduledTaskXml.Build(L.Get("Battery:LimitTitle"), null, ScheduledTaskXml.PowerShellArguments(BuildScript(start, stop)));
        // Everyone may read the task, so TweakHub can show the limit without asking for administrator approval.
        return Remove + $$"""

            try { $null = Test-Pause } catch { throw {{PowerShellService.Literal(L.Get("Battery:LimitUnsupported"))}} }
            $task = $folder.RegisterTask('{{TaskName}}', {{PowerShellService.Literal(xml)}}, 6, 'S-1-5-18', $null, 5, 'D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FR;;;BU)')
            $null = $task.Run($null)
            Start-Sleep -Seconds 5
            if ($folder.GetTask('{{TaskName}}').State -ne 4) { throw {{PowerShellService.Literal(L.Get("Tweaks:TweakVerificationFailed"))}} }
            """;
    }
}
