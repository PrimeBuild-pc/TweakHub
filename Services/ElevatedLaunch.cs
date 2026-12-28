using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Xml.Linq;

namespace TweakHub.Services;

internal enum LaunchWithoutUacState { Available, NeedsAdministrator, UnprotectedFolder }

/// <summary>
/// How an administrator's TweakHub becomes elevated: the opt-in scheduled task when it is registered, otherwise one UAC
/// prompt. The exe is asInvoker, so this runs first in every unelevated start.
///
/// The task does not start TweakHub as the user with highest privileges. Such a task inherits HKCU\Environment, where any
/// unelevated program can name a DLL the .NET runtime loads before our code (startup hooks, profilers): running the
/// task would then give silent administrator rights to anyone. It starts <see cref="RunBroker"/> as SYSTEM instead,
/// whose environment only administrators control, and that starts TweakHub with the user's own elevated token.
/// See docs/less-friction.md.
/// </summary>
internal static class ElevatedLaunch
{
    /// <summary>First argument of a copy that was started to be elevated: it never tries again, whatever token it got.</summary>
    internal const string ElevatedArgument = "--elevated";
    internal const string BrokerArgument = "--launch-elevated";
    internal const string TaskPrefix = "TweakHub_Launch_"; // also in installer/TweakHub.iss
    private const string SystemSid = "S-1-5-18";
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(20);
    private static readonly XNamespace TaskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    private static string TaskName => TaskPrefix + PowerShellService.CurrentUserSid;

    /// <summary>True when another process has taken over and this one must exit.</summary>
    public static bool HandOver(string[] arguments) =>
        ShouldElevate(arguments) && Elevation.CanRestartElevated && !Debugger.IsAttached
        && HandOver(arguments, () => RunningInstance.Activate(AppDataPath.BasePath), TryRunTask, TryRunAs);

    // A restart keeps the choice already made: elevated stays elevated, and a declined prompt is not asked again.
    internal static bool ShouldElevate(string[] arguments) =>
        arguments is not ([ElevatedArgument, ..] or [App.RestartArgument, ..]);

    internal static bool HandOver(string[] arguments, Func<bool> activateRunning, Func<bool> runTask, Func<string[], bool> runAs) =>
        activateRunning()
        || (arguments.Length == 0 && runTask()) // the task's command is fixed: anything with arguments goes through UAC
        || runAs(arguments); // declined: this copy opens without administrator rights and asks per operation

    private static bool TryRunAs(string[] arguments)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        start.ArgumentList.Add(ElevatedArgument);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start);
            return true;
        }
        catch (Win32Exception) { return false; }
    }

    public static LaunchWithoutUacState State =>
        AppDataPath.IsPortable || !IsProtectedPath(Environment.ProcessPath) ? LaunchWithoutUacState.UnprotectedFolder
        : Elevation.IsAdministrator ? LaunchWithoutUacState.Available : LaunchWithoutUacState.NeedsAdministrator;

    /// <summary>
    /// True inside Program Files, where only administrators can replace the exe. A junction on the way could lead
    /// somewhere else, so none is accepted.
    /// </summary>
    internal static bool IsProtectedPath(string? executable)
    {
        if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable)) return false;
        var path = Path.GetFullPath(executable);
        var root = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(Environment.GetFolderPath).Where(folder => folder.Length > 0)
            .FirstOrDefault(folder => path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase));
        if (root is null) return false;
        try
        {
            for (var current = path; current is not null && current.Length > root.Length; current = Path.GetDirectoryName(current))
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)) return false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // The task. COM takes the definition from memory, so there is no XML file anyone could change on the way.

    internal static string BuildTaskXml(string executable, string userSid) => new XElement(TaskNamespace + "Task",
        new XAttribute("version", "1.2"),
        Element("RegistrationInfo", Element("Description",
            "Starts TweakHub as administrator without the UAC prompt. Turn it off in TweakHub, Settings.")),
        Element("Principals", new XElement(TaskNamespace + "Principal", new XAttribute("id", "System"),
            Element("UserId", SystemSid), Element("RunLevel", "HighestAvailable"))),
        Element("Settings",
            // The data folder lock keeps one TweakHub open; the task itself must never swallow a request.
            Element("MultipleInstancesPolicy", "Parallel"),
            Element("DisallowStartIfOnBatteries", "false"),
            Element("StopIfGoingOnBatteries", "false"),
            Element("AllowStartOnDemand", "true"),
            Element("Enabled", "true"),
            Element("ExecutionTimeLimit", "PT0S"),
            Element("Priority", "5")), // the default, 7, would start TweakHub below normal priority
        new XElement(TaskNamespace + "Actions", new XAttribute("Context", "System"),
            Element("Exec", Element("Command", executable), Element("Arguments", $"{BrokerArgument} {userSid}"))))
        .ToString();

    private static XElement Element(string name, params object[] content) => new(TaskNamespace + name, content);

    /// <summary>The user may read and start the task; only administrators and SYSTEM may change it.</summary>
    internal static string BuildTaskSecurity(string userSid) => $"O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;GRGX;;;{userSid})";

    /// <summary>True for a task that runs exactly our command as SYSTEM, which no unelevated program can register.</summary>
    internal static bool IsOurTask(string xml, string executable, string userSid)
    {
        try
        {
            var task = XDocument.Parse(xml).Root!;
            string[] Values(string name) => task.Descendants(TaskNamespace + name).Select(element => element.Value.Trim()).ToArray();
            return Values("Exec").Length == 1
                && task.Element(TaskNamespace + "Actions")?.Elements().Count() == 1
                && Values("Command") is [var command] && command.Trim('"').Equals(executable, StringComparison.OrdinalIgnoreCase)
                && Values("Arguments") is [var arguments] && arguments == $"{BrokerArgument} {userSid}"
                && Values("UserId") is [SystemSid];
        }
        catch (System.Xml.XmlException) { return false; }
    }

    /// <summary>Nobody but administrators and SYSTEM owns the task or holds more than read and run on it.</summary>
    internal static bool IsLockedDown(string sddl)
    {
        const int readAndRun = 0x1200A9 | unchecked((int)0xA0000000); // FILE_GENERIC_READ | EXECUTE, mapped or not
        static bool Trusted(SecurityIdentifier? sid) => sid is not null
            && (sid.IsWellKnown(WellKnownSidType.LocalSystemSid) || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
        try
        {
            var security = new RawSecurityDescriptor(sddl);
            return Trusted(security.Owner) && security.DiscretionaryAcl is { } acl && acl.Cast<GenericAce>().All(ace =>
                ace is CommonAce { AceQualifier: AceQualifier.AccessDenied }
                || ace is CommonAce common && (Trusted(common.SecurityIdentifier) || (common.AccessMask & ~readAndRun) == 0));
        }
        catch (ArgumentException) { return false; }
    }

    private static dynamic OpenTaskFolder()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("0f87369f-a4e5-4cfc-bd3e-73e6154572dd"))!)!;
        service.Connect();
        return service.GetFolder("\\");
    }

    // Task Scheduler reports a missing task, a denied one or a stopped service as different exception types.
    private static bool IsTaskFailure(Exception ex) =>
        ex is COMException or IOException or UnauthorizedAccessException or InvalidCastException or ArgumentException;

    private static dynamic? FindTask()
    {
        try { return OpenTaskFolder().GetTask(TaskName); }
        catch (Exception ex) when (IsTaskFailure(ex)) { return null; }
    }

    /// <summary>The setting: there is no saved flag to forge or to go out of step, only the task itself.</summary>
    public static bool IsEnabled
    {
        get
        {
            try { return FindTask() is { } task && IsOurTask((string)task.Xml, Environment.ProcessPath!, PowerShellService.CurrentUserSid); }
            catch (Exception ex) when (IsTaskFailure(ex)) { return false; }
        }
    }

    /// <summary>Registers or removes the task. Throws when Windows refuses.</summary>
    public static void SetEnabled(bool enabled)
    {
        if (State != LaunchWithoutUacState.Available) throw new InvalidOperationException();
        var folder = OpenTaskFolder();
        // Deleted first: updating a task somebody else prepared would keep its owner and permissions.
        if (FindTask() is not null) folder.DeleteTask(TaskName, 0);
        if (!enabled) return;

        const int create = 2, serviceAccount = 5, ownerGroupAndDacl = 7;
        var sid = PowerShellService.CurrentUserSid;
        dynamic task = folder.RegisterTask(TaskName, BuildTaskXml(Environment.ProcessPath!, sid), create,
            null, null, serviceAccount, BuildTaskSecurity(sid));
        if (IsOurTask((string)task.Xml, Environment.ProcessPath!, sid) && IsLockedDown((string)task.GetSecurityDescriptor(ownerGroupAndDacl))) return;
        folder.DeleteTask(TaskName, 0);
        throw new UnauthorizedAccessException();
    }

    private static bool TryRunTask()
    {
        if (AppDataPath.IsPortable || !IsProtectedPath(Environment.ProcessPath) || !IsEnabled) return false;
        try
        {
            var task = FindTask()!;
            task.Run(null);
            return WaitForStart(() => RunningInstance.Activate(AppDataPath.BasePath),
                // Finished without an elevated copy: the broker refused. State 3 is "ready", as opposed to running or queued.
                () => (int)task.State == 3 && (int)task.LastTaskResult != 0, StartTimeout);
        }
        catch (Exception ex) when (IsTaskFailure(ex)) { return false; }
    }

    /// <summary>
    /// Task Scheduler accepting the request does not mean that TweakHub opened. Waits for the new copy to answer; a
    /// copy that is only slow finds the one started after UAC, or the other way round, through the data folder lock.
    /// </summary>
    internal static bool WaitForStart(Func<bool> answered, Func<bool> failed, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < timeout)
        {
            if (answered()) return true;
            // The first second may still show the result of the previous run.
            if (clock.Elapsed > TimeSpan.FromSeconds(1) && failed()) return answered();
            Thread.Sleep(100);
        }
        return false;
    }

    // The broker: the only part that runs as SYSTEM. It takes nothing from the caller and opens no window.

    /// <summary>Starts TweakHub with the elevated token of the given user's own session. Returns the task result.</summary>
    public static int RunBroker(string userSid)
    {
        using (var self = WindowsIdentity.GetCurrent())
            if (!self.IsSystem) return 5; // ERROR_ACCESS_DENIED
        var executable = Environment.ProcessPath;
        if (!IsProtectedPath(executable)) return 5;
        try
        {
            foreach (var session in ActiveSessions())
            {
                if (!WTSQueryUserToken(session, out var token)) continue;
                try
                {
                    if (!IsUser(token, userSid) || !GetTokenInformation(token, TokenLinkedToken, out var linked, IntPtr.Size, out _)) continue;
                    try
                    {
                        // With Administrator Protection the elevated token belongs to another account: leave that to UAC.
                        if (!IsUser(linked, userSid) || !IsAdministrator(linked)) continue;
                        Start(executable!, linked);
                        return 0;
                    }
                    finally { CloseHandle(linked); }
                }
                finally { CloseHandle(token); }
            }
            return 1168; // ERROR_NOT_FOUND
        }
        catch (Win32Exception ex) { return ex.NativeErrorCode == 0 ? 1 : ex.NativeErrorCode; }
    }

    private static bool IsUser(IntPtr token, string sid)
    {
        using var identity = new WindowsIdentity(token);
        return identity.User?.Value == sid;
    }

    private static bool IsAdministrator(IntPtr token)
    {
        using var identity = new WindowsIdentity(token);
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static List<int> ActiveSessions()
    {
        if (!WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out var sessions, out var count)) throw new Win32Exception();
        try
        {
            return Enumerable.Range(0, count)
                .Select(index => Marshal.PtrToStructure<SessionInfo>(sessions + index * Marshal.SizeOf<SessionInfo>()))
                .Where(session => session.State == 0 /* WTSActive */).Select(session => session.Id).ToList();
        }
        finally { WTSFreeMemory(sessions); }
    }

    private static void Start(string executable, IntPtr linked)
    {
        const uint maximumAllowed = 0x2000000, unicodeEnvironment = 0x400, normalPriority = 0x20;
        if (!DuplicateTokenEx(linked, maximumAllowed, IntPtr.Zero, 2 /* SecurityImpersonation */, 1 /* TokenPrimary */, out var primary))
            throw new Win32Exception();
        var environment = IntPtr.Zero;
        try
        {
            using var identity = new WindowsIdentity(primary);
            environment = Marshal.StringToHGlobalUni(EnvironmentBlock(BuildEnvironment(
                Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
                    .Select(entry => KeyValuePair.Create((string)entry.Key, (string?)entry.Value ?? string.Empty)),
                identity.Name, KnownFolder(primary, "5E6C858F-0E22-4760-9AFE-EA3317B67173"),
                KnownFolder(primary, "3EB685DB-65F9-4CF6-A03A-E3EF65729F3D"), KnownFolder(primary, "F1B32785-6FBA-4FCF-9D55-7B8E7F157091"))));
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = @"winsta0\default" };
            if (!CreateProcessAsUserW(primary, executable, $"\"{executable}\" {ElevatedArgument}\0".ToCharArray(), IntPtr.Zero, IntPtr.Zero,
                    false, unicodeEnvironment | normalPriority, environment, Path.GetDirectoryName(executable), ref startup, out var process))
                throw new Win32Exception();
            CloseHandle(process.Thread);
            CloseHandle(process.Process);
        }
        finally
        {
            Marshal.FreeHGlobal(environment);
            CloseHandle(primary);
        }
    }

    /// <summary>The machine's variables plus the user's folders. Nothing is read from the variables the user can edit.</summary>
    internal static SortedDictionary<string, string> BuildEnvironment(IEnumerable<KeyValuePair<string, string>> machine,
        string account, string profile, string roaming, string local)
    {
        var name = account.Split('\\', 2);
        var temp = Path.Combine(local, "Temp");
        var root = Path.GetPathRoot(profile)!;
        var environment = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in machine) environment[key] = value;
        foreach (var (key, value) in new[]
                 {
                     ("USERNAME", name[^1]), ("USERDOMAIN", name[0]), ("USERPROFILE", profile), ("APPDATA", roaming), ("LOCALAPPDATA", local),
                     ("TEMP", temp), ("TMP", temp), ("HOMEDRIVE", root.TrimEnd('\\')), ("HOMEPATH", profile[(root.Length - 1)..])
                 })
            environment[key] = value;
        return environment;
    }

    internal static string EnvironmentBlock(IEnumerable<KeyValuePair<string, string>> environment) =>
        string.Concat(environment.Select(entry => $"{entry.Key}={entry.Value}\0")) + "\0";

    private static string KnownFolder(IntPtr token, string id)
    {
        var result = SHGetKnownFolderPath(new Guid(id), 0, token, out var path);
        try { return result == 0 ? Marshal.PtrToStringUni(path)! : throw new Win32Exception(result); }
        finally { Marshal.FreeCoTaskMem(path); }
    }

    private const int TokenLinkedToken = 19;

    [StructLayout(LayoutKind.Sequential)]
    private struct SessionInfo
    {
        public int Id;
        public IntPtr StationName;
        public int State;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string? Reserved;
        public string? Desktop;
        public string? Title;
        public int X, Y, Width, Height, WidthChars, HeightChars, Fill, Flags;
        public short ShowWindow, Reserved2Size;
        public IntPtr Reserved2, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSEnumerateSessionsW(IntPtr server, int reserved, int version, out IntPtr sessions, out int count);
    [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(IntPtr memory);
    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSQueryUserToken(int session, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out IntPtr info, int length, out int returnLength);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int level, int type, out IntPtr duplicate);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessAsUserW(IntPtr token, string application, char[] commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string? directory, ref StartupInfo startup,
        out ProcessInformation process);
    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
