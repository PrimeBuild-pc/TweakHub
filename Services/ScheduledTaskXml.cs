using System.Xml.Linq;

namespace TweakHub.Services;

/// <summary>Builds tasks that contain their whole script: they keep working when a portable TweakHub is closed, moved or deleted.</summary>
internal static class ScheduledTaskXml
{
    private static readonly XNamespace Schema = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    internal static string? Arguments(string xml) => xml.Length == 0 ? null : XDocument.Parse(xml).Descendants(Schema + "Arguments").FirstOrDefault()?.Value;

    /// <summary>Starts at sign-in as <paramref name="user"/>, or with Windows as SYSTEM when it is null.</summary>
    internal static string Build(string description, string? user, string arguments) => new XDocument(new XElement(Schema + "Task", new XAttribute("version", "1.2"),
        Node("RegistrationInfo", Node("Author", "TweakHub"), Node("Description", description)),
        Node("Triggers", user is null
            ? Node("BootTrigger", Node("Enabled", "true"))
            : Node("LogonTrigger", Node("Enabled", "true"), Node("UserId", user))),
        Node("Principals", new XElement(Schema + "Principal", new XAttribute("id", "Author"), user is null
            ? new object[] { Node("UserId", "S-1-5-18"), Node("RunLevel", "HighestAvailable") }
            : [Node("UserId", user), Node("LogonType", "InteractiveToken"), Node("RunLevel", "LeastPrivilege")])),
        // The defaults would keep the task from starting on battery and end it after three days.
        Node("Settings", Node("MultipleInstancesPolicy", "IgnoreNew"), Node("DisallowStartIfOnBatteries", "false"),
            Node("StopIfGoingOnBatteries", "false"), Node("StartWhenAvailable", "true"),
            Node("RestartOnFailure", Node("Interval", "PT1M"), Node("Count", "3")), Node("ExecutionTimeLimit", "PT0S")),
        // conhost --headless: "-WindowStyle Hidden" alone still flashes a console window at sign-in.
        Node("Actions", Node("Exec", Node("Command", @"%SystemRoot%\System32\conhost.exe"), Node("Arguments", arguments))))).ToString();

    /// <summary>The script must be one line without double quotes, because it is a command line argument.</summary>
    internal static string PowerShellArguments(string script) =>
        @"--headless %SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe -NoProfile -NonInteractive -Command """ + script + "\"";

    /// <summary>Stopping a task only ends conhost, so the script waits on it and leaves with it.</summary>
    internal const string FindConsole =
        "$console=Get-Process -Id (Get-CimInstance Win32_Process -Filter ('ProcessId='+$PID)).ParentProcessId;";

    private static XElement Node(string name, params object[] content) => new(Schema + name, content);
}
