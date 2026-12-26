using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;
using TweakHub.Localization;

namespace TweakHub.Services;

public sealed record BatteryReminderSettings(bool Enabled, int Low = 30, int High = 80);

/// <summary>
/// Keeps the charge in a window on any laptop: a Windows notification says when to unplug and when to plug in.
/// The reminder is a scheduled task that contains its whole script, so it needs neither TweakHub nor any file: a portable
/// copy can be closed, moved or deleted. The task is also where the settings are stored, so every copy sees the same ones.
/// </summary>
// shortcut: one small PowerShell process stays open from sign-in; starting one every minute would cost more battery.
public sealed partial class BatteryReminderService
{
    private const string FolderPath = @"\TweakHub", AppKey = @"Software\Classes\AppUserModelId\PrimeBuild.TweakHub";
    private const int NotFound = unchecked((int)0x80070002), PathNotFound = unchecked((int)0x80070003);
    private const int CreateOrUpdate = 6, InteractiveToken = 3;

    public static BatteryReminderService Instance { get; } = new();

    private readonly string _user;
    private readonly string _name;

    internal BatteryReminderService(string prefix = "BatteryReminder")
    {
        using var identity = WindowsIdentity.GetCurrent();
        _user = identity.User!.Value;
        // One per account: the task folder is shared by everyone who uses the PC.
        _name = $"{prefix}-{_user}";
    }

    public BatteryReminderSettings Read() => ReadXml() is { } xml ? Parse(xml) : new(false);

    /// <summary>True when the task was made by another version or language of TweakHub and should be written again.</summary>
    public bool IsOutdated(BatteryReminderSettings settings) =>
        settings.Enabled && ReadXml() is { } xml && Arguments(xml) != BuildArguments(settings);

    /// <summary>Creates, updates or removes the task. Returns the error, or null.</summary>
    public string? Apply(BatteryReminderSettings settings)
    {
        try
        {
            var scheduler = Connect();
            Remove(scheduler);
            if (!settings.Enabled) return null;
            dynamic folder;
            try { folder = scheduler.GetFolder(FolderPath); }
            catch (Exception ex) when (IsMissing(ex)) { folder = scheduler.GetFolder(@"\").CreateFolder(FolderPath); }
            folder.RegisterTask(_name, BuildXml(settings), CreateOrUpdate, null, null, InteractiveToken).Run(null);
            return Parse(ReadXml() ?? string.Empty) == settings ? null : L.Get("Tweaks:TweakVerificationFailed");
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException)
        {
            return ex.Message;
        }
    }

    /// <summary>True when the user or a debloater switched off every Windows notification.</summary>
    public static bool NotificationsOff =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\PushNotifications", "ToastEnabled", null) is 0;

    private void Remove(dynamic scheduler)
    {
        dynamic folder;
        try
        {
            folder = scheduler.GetFolder(FolderPath);
            folder.GetTask(_name).Stop(0);
            folder.DeleteTask(_name, 0);
        }
        catch (Exception ex) when (IsMissing(ex)) { return; }
        if (folder.GetTasks(1).Count > 0) return;
        if (folder.GetFolders(0).Count == 0) scheduler.GetFolder(@"\").DeleteFolder(FolderPath, 0);
        Registry.CurrentUser.DeleteSubKeyTree(AppKey, throwOnMissingSubKey: false);
    }

    private string? ReadXml()
    {
        try { return Connect().GetFolder(FolderPath).GetTask(_name).Xml; }
        catch (Exception ex) when (IsMissing(ex)) { return null; }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException) { Debug.WriteLine(ex); return null; }
    }

    private static dynamic Connect()
    {
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
        scheduler.Connect();
        return scheduler;
    }

    private static bool IsMissing(Exception ex) => ex.HResult is NotFound or PathNotFound;

    private static readonly XNamespace Schema = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    private static string? Arguments(string xml) => xml.Length == 0 ? null : XDocument.Parse(xml).Descendants(Schema + "Arguments").FirstOrDefault()?.Value;

    internal static BatteryReminderSettings Parse(string xml)
    {
        var match = Thresholds().Match(Arguments(xml) ?? string.Empty);
        return match.Success ? new(true, int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value)) : new(false);
    }

    [GeneratedRegex(@"\$low=(\d{1,3});\$high=(\d{1,3});")]
    private static partial Regex Thresholds();

    internal string BuildXml(BatteryReminderSettings settings) => new XDocument(new XElement(Schema + "Task", new XAttribute("version", "1.2"),
        Node("RegistrationInfo", Node("Author", "TweakHub"), Node("Description", L.Get("Battery:ReminderTitle"))),
        Node("Triggers", Node("LogonTrigger", Node("Enabled", "true"), Node("UserId", _user))),
        Node("Principals", new XElement(Schema + "Principal", new XAttribute("id", "Author"),
            Node("UserId", _user), Node("LogonType", "InteractiveToken"), Node("RunLevel", "LeastPrivilege"))),
        // The defaults would keep the task from starting on battery and end it after three days.
        Node("Settings", Node("MultipleInstancesPolicy", "IgnoreNew"), Node("DisallowStartIfOnBatteries", "false"),
            Node("StopIfGoingOnBatteries", "false"), Node("StartWhenAvailable", "true"),
            Node("RestartOnFailure", Node("Interval", "PT1M"), Node("Count", "3")), Node("ExecutionTimeLimit", "PT0S")),
        // conhost --headless: "-WindowStyle Hidden" alone still flashes a console window at sign-in.
        Node("Actions", Node("Exec", Node("Command", @"%SystemRoot%\System32\conhost.exe"), Node("Arguments", BuildArguments(settings)))))).ToString();

    private static XElement Node(string name, params object[] content) => new(Schema + name, content);

    internal static string BuildArguments(BatteryReminderSettings settings) =>
        @"--headless %SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe -NoProfile -NonInteractive -Command """ + BuildScript(settings) + "\"";

    /// <summary>The next state: 0 nothing, 1 unplug, 2 plug in. The 3% margin keeps a level that wavers at the threshold from repeating the notification.</summary>
    internal const string NextFunction =
        "function Next($p,$ac,$last){" +
        "if($p -gt 100){return $last};" +
        "if($ac){if($p -ge $high -or ($last -eq 1 -and $p -gt $high-3)){return 1}}" +
        "elseif($p -le $low -or ($last -eq 2 -and $p -lt $low+3)){return 2};" +
        "return 0};";

    // One line without double quotes, because it is a command line argument.
    internal static string BuildScript(BatteryReminderSettings settings) =>
        $"$low={settings.Low};$high={settings.High};" + NextFunction +
        // Without this entry Windows drops the notifications of an app that has no package.
        $@"$key='HKCU:\{AppKey}';$null=New-Item $key -Force;Set-ItemProperty $key DisplayName 'TweakHub';" +
        "Add-Type -AssemblyName System.Windows.Forms;" +
        // Stopping the task only ends conhost, so the script waits on it and leaves with it.
        "$console=Get-Process -Id (Get-CimInstance Win32_Process -Filter ('ProcessId='+$PID)).ParentProcessId;" +
        "$null=[Windows.UI.Notifications.ToastNotificationManager,Windows.UI.Notifications,ContentType=WindowsRuntime];" +
        $"$titles=@('',{Text("ToastUnplug")},{Text("ToastPlugIn")});$last=0;" +
        "do{" +
        "$s=[System.Windows.Forms.SystemInformation]::PowerStatus;$p=[int](100*$s.BatteryLifePercent);" +
        "$now=Next $p ($s.PowerLineStatus -eq 'Online') $last;" +
        "if($now -and $now -ne $last){try{" +
        $"$level={Text("ToastLevel")} -f $p;$n=[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('PrimeBuild.TweakHub');" +
        // Windows drops notifications silently when they are switched off: a small window that closes after 30 seconds replaces them.
        "$off=$false;try{$off=[string]$n.Setting -ne 'Enabled'}catch{};" +
        "if($off){$null=(New-Object -ComObject WScript.Shell).Popup($titles[$now]+[Environment]::NewLine+$level,30,'TweakHub',4160)}else{" +
        "$x=[Windows.UI.Notifications.ToastNotificationManager]::GetTemplateContent('ToastText02');$t=$x.GetElementsByTagName('text');" +
        "$null=$t.Item(0).AppendChild($x.CreateTextNode($titles[$now]));$null=$t.Item(1).AppendChild($x.CreateTextNode($level));" +
        "$n.Show([Windows.UI.Notifications.ToastNotification]::new($x))}" +
        "}catch{}};" +
        "$last=$now}until($console.WaitForExit(60000))";

    private static string Text(string key) => PowerShellService.Literal(L.Get("Battery:" + key).Replace('"', '\''));
}
