using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using TweakHub.Localization;

namespace TweakHub.Services;

public sealed record BatteryReminderSettings(bool Enabled, int Low = 30, int High = 80);

/// <summary>
/// Keeps the charge in a window on any laptop: a card in the corner of the screen says when to unplug and when to plug in.
/// The reminder is a scheduled task that contains its whole script, so it needs neither TweakHub nor any file: a portable
/// copy can be closed, moved or deleted. The task is also where the settings are stored, so every copy sees the same ones.
/// </summary>
// shortcut: one small PowerShell process stays open from sign-in; starting one every minute would cost more battery.
public sealed partial class BatteryReminderService
{
    private const string FolderPath = @"\TweakHub";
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
        settings.Enabled && ReadXml() is { } xml && ScheduledTaskXml.Arguments(xml) != BuildArguments(settings);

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
            folder.RegisterTask(_name, BuildXml(settings), CreateOrUpdate, null, null, InteractiveToken,
                // Made by an elevated TweakHub, the task would otherwise be out of reach for the same user without elevation.
                $"D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FA;;;{_user})").Run(null);
            return Parse(ReadXml() ?? string.Empty) == settings ? null : L.Get("Tweaks:TweakVerificationFailed");
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException)
        {
            return ex.Message;
        }
    }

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
        // The folder may belong to an administrator, or hold the reminder of another user this one cannot see.
        try { if (folder.GetTasks(1).Count == 0 && folder.GetFolders(0).Count == 0) scheduler.GetFolder(@"\").DeleteFolder(FolderPath, 0); }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException) { Debug.WriteLine(ex); }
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

    internal static BatteryReminderSettings Parse(string xml)
    {
        var match = Thresholds().Match(ScheduledTaskXml.Arguments(xml) ?? string.Empty);
        return match.Success ? new(true, int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value)) : new(false);
    }

    [GeneratedRegex(@"\$low=(\d{1,3});\$high=(\d{1,3});")]
    private static partial Regex Thresholds();

    internal string BuildXml(BatteryReminderSettings settings) =>
        ScheduledTaskXml.Build(L.Get("Battery:ReminderTitle"), _user, BuildArguments(settings));

    internal static string BuildArguments(BatteryReminderSettings settings) =>
        ScheduledTaskXml.PowerShellArguments(BuildScript(settings));

    /// <summary>The next state: 0 nothing, 1 unplug, 2 plug in. The 3% margin keeps a level that wavers at the threshold from repeating the notification.</summary>
    internal const string NextFunction =
        "function Next($p,$ac,$last){" +
        "if($p -gt 100){return $last};" +
        "if($ac){if($p -ge $high -or ($last -eq 1 -and $p -gt $high-3)){return 1}}" +
        "elseif($p -le $low -or ($last -eq 2 -and $p -lt $low+3)){return 2};" +
        "return 0};";

    // A window of its own instead of a Windows notification: those are often switched off, and Windows then drops them silently.
    private const string Card = """
        <Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
         WindowStyle='None' AllowsTransparency='True' Background='Transparent' ShowInTaskbar='False' ShowActivated='False' Topmost='True'
         Width='384' SizeToContent='Height' FontFamily='Segoe UI Variable Text, Segoe UI' TextOptions.TextFormattingMode='Display'>
        <Border x:Name='Panel' Margin='12' Padding='16,12,16,16' CornerRadius='8' BorderThickness='1'>
        <Border.Effect><DropShadowEffect BlurRadius='12' ShadowDepth='2' Opacity='0.3'/></Border.Effect>
        <StackPanel>
        <DockPanel Margin='0,0,0,10'>
        <Button x:Name='Close' DockPanel.Dock='Right' Width='28' Height='28' Margin='0,-4,-8,0' Cursor='Hand'>
        <Button.Template><ControlTemplate TargetType='Button'><Border Background='Transparent'>
        <TextBlock Text='&#xE711;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='11' Foreground='{TemplateBinding Foreground}' HorizontalAlignment='Center' VerticalAlignment='Center'/>
        </Border></ControlTemplate></Button.Template></Button>
        <TextBlock x:Name='Header' FontSize='12' VerticalAlignment='Center'/>
        </DockPanel>
        <DockPanel>
        <TextBlock x:Name='Level' DockPanel.Dock='Left' FontFamily='Segoe UI Variable Display, Segoe UI' FontSize='32' FontWeight='SemiBold' Margin='0,-6,16,0' VerticalAlignment='Top'/>
        <StackPanel>
        <TextBlock x:Name='Heading' FontSize='15' FontWeight='SemiBold' TextWrapping='Wrap'/>
        <TextBlock x:Name='Body' FontSize='13' Margin='0,3,0,0' TextWrapping='Wrap'/>
        </StackPanel></DockPanel>
        <Grid Height='4' Margin='0,14,0,0'><Border x:Name='Track' CornerRadius='2'/><Border x:Name='Fill' CornerRadius='2' HorizontalAlignment='Left'/></Grid>
        </StackPanel></Border></Window>
        """;

    /// <summary>Shows the card for state 1 (unplug) or 2 (plug in) until the charger is moved, the card is closed or a minute passes.</summary>
    internal static string BuildCard() =>
        "function Show-Card($now,$p){" +
        "Add-Type -AssemblyName PresentationFramework;" +
        $"$w=[Windows.Markup.XamlReader]::Parse('{Card.ReplaceLineEndings(" ").Replace("'", "''")}');" +
        "$light=(Get-ItemProperty HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize -ErrorAction SilentlyContinue).AppsUseLightTheme -eq 1;" +
        // Panel, border, text, secondary text, track, then the accent for unplug and plug in.
        "$c=if($light){'#FFFBFBFB','#FFD6D6D6','#FF1B1B1B','#FF5D5D5D','#FFE3E3E3','#FF0F7B0F','#FF9D5D00'}else{'#FF2C2C2C','#FF454545','#FFFFFFFF','#FFC8C8C8','#FF474747','#FF6CCB5F','#FFFCB040'};" +
        "$b=@($c|ForEach-Object{[Windows.Media.BrushConverter]::new().ConvertFromString($_)});$accent=$b[4+$now];" +
        "$panel=$w.FindName('Panel');$panel.Background=$b[0];$panel.BorderBrush=$b[1];$w.FindName('Track').Background=$b[4];" +
        "$fill=$w.FindName('Fill');$fill.Background=$accent;$fill.Width=[Math]::Min(326,3.26*$p);" +
        $"$t=$w.FindName('Header');$t.Text={Text("ReminderTitle")};$t.Foreground=$b[3];" +
        "$t=$w.FindName('Level');$t.Text=[string]$p+[char]37;$t.Foreground=$accent;" +
        $"$t=$w.FindName('Heading');$t.Text=@({Text("CardUnplug")},{Text("CardPlugIn")})[$now-1];$t.Foreground=$b[2];$w.Title=$t.Text;" +
        $"$t=$w.FindName('Body');$t.Text=@({Text("CardUnplugText")},{Text("CardPlugInText")})[$now-1];$t.Foreground=$b[3];" +
        $"$w.FlowDirection='{(L.IsRightToLeft ? "RightToLeft" : "LeftToRight")}';" +
        "$x=$w.FindName('Close');$x.Foreground=$b[3];$x.Add_Click({$w.Close()});" +
        "$w.Add_Loaded({$a=[Windows.SystemParameters]::WorkArea;$w.Left=$a.Right-$w.ActualWidth;$w.Top=$a.Bottom-$w.ActualHeight});" +
        "$end=(Get-Date).AddMinutes(1);$plugged=[System.Windows.Forms.SystemInformation]::PowerStatus.PowerLineStatus;" +
        "$timer=New-Object Windows.Threading.DispatcherTimer;$timer.Interval=[TimeSpan]::FromSeconds(1);" +
        "$timer.Add_Tick({if((Get-Date) -gt $end -or $console.HasExited -or [System.Windows.Forms.SystemInformation]::PowerStatus.PowerLineStatus -ne $plugged){$w.Close()}});" +
        "$timer.Start();$null=$w.ShowDialog();$timer.Stop()};";

    // One line without double quotes, because it is a command line argument.
    internal static string BuildScript(BatteryReminderSettings settings) =>
        $"$low={settings.Low};$high={settings.High};" + NextFunction + BuildCard() +
        "Add-Type -AssemblyName System.Windows.Forms;" +
        ScheduledTaskXml.FindConsole +
        "$last=0;do{" +
        "$s=[System.Windows.Forms.SystemInformation]::PowerStatus;$p=[int](100*$s.BatteryLifePercent);" +
        "$now=Next $p ($s.PowerLineStatus -eq 'Online') $last;" +
        // The card runs in a process of its own: WPF would otherwise keep 100 MB in this one until the next sign-in.
        "if($now -and $now -ne $last){try{& ($PSHOME+'\\powershell.exe') -NoProfile -NonInteractive -Command " +
        "('function Show-Card{'+${function:Show-Card}+'};Add-Type -AssemblyName System.Windows.Forms;$console=Get-Process -Id '+$console.Id+';Show-Card '+$now+' '+$p)}catch{}};" +
        "$last=$now}until($console.WaitForExit(60000))";

    private static string Text(string key) => PowerShellService.Literal(L.Get("Battery:" + key).Replace('"', '\''));
}
