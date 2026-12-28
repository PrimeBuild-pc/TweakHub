using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace TweakHub.Services;

/// <summary>
/// The TweakHub that holds a data folder, reachable from an unelevated copy of the same user: Windows does not let that
/// copy restore an elevated window, so it asks the open one to come forward. The event also proves that a launch worked.
/// </summary>
internal sealed class RunningInstance : IDisposable
{
    private readonly EventWaitHandle _signal;
    private readonly RegisteredWaitHandle _wait;

    private RunningInstance(EventWaitHandle signal, Action activate)
    {
        _signal = signal;
        _wait = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => activate(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    internal static string SignalName(string dataDirectory) => @"Local\TweakHub-" + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory)).ToUpperInvariant())));

    /// <param name="activate">Called on a pool thread each time another copy asks for the window.</param>
    public static RunningInstance? Listen(string dataDirectory, Action activate)
    {
        // An elevated process would otherwise create the event for administrators only.
        var security = new EventWaitHandleSecurity();
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            EventWaitHandleRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new(new SecurityIdentifier(PowerShellService.CurrentUserSid),
            EventWaitHandleRights.FullControl, AccessControlType.Allow));
        try
        {
            return new(EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, SignalName(dataDirectory), out _, security), activate);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            return null; // the name is taken: a second click cannot raise the window, everything else works
        }
    }

    public static bool IsRunning(string dataDirectory)
    {
        if (!TryOpen(dataDirectory, out var signal)) return false;
        signal.Dispose();
        return true;
    }

    /// <summary>Brings the open TweakHub to the front; false when none is running.</summary>
    public static bool Activate(string dataDirectory)
    {
        if (!TryOpen(dataDirectory, out var signal)) return false;
        using (signal)
        {
            // The user started this copy, so only it may hand over the right to take the foreground.
            AllowSetForegroundWindow(-1);
            return signal.Set();
        }
    }

    private static bool TryOpen(string dataDirectory, out EventWaitHandle signal)
    {
        try
        {
            return EventWaitHandleAcl.TryOpenExisting(SignalName(dataDirectory),
                EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize, out signal!);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            signal = null!;
            return false;
        }
    }

    public void Dispose()
    {
        _wait.Unregister(null);
        _signal.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
}
