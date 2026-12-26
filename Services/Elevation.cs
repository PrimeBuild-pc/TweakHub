using System.Runtime.InteropServices;
using System.Security.Claims;
using System.Security.Principal;
using Microsoft.Win32;

namespace TweakHub.Services;

internal static class Elevation
{
    public static bool IsAdministrator
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>
    /// True for an administrator account running with its limited token, so an elevated restart stays the same user.
    /// A standard user elevates as another account, whose HKCU and AppData are not this user's; so does everyone when
    /// Administrator Protection is on, and a member of another privileged group that gets a limited token.
    /// </summary>
    public static bool CanRestartElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return GetTokenInformation(identity.Token, TokenElevationType, out var type, sizeof(int), out _)
                && type == TokenElevationTypeLimited
                && HasDisabledAdministratorsGroup(identity)
                && !UsesSeparateAdministratorAccount();
        }
    }

    // UAC keeps the group in the limited token for deny rules only.
    private static bool HasDisabledAdministratorsGroup(WindowsIdentity identity) =>
        identity.Claims.Any(claim => claim.Type == ClaimTypes.DenyOnlySid && claim.Value == "S-1-5-32-544");

    /// <summary>Administrator Protection elevates with a hidden account made for this user, with its own profile.</summary>
    private static bool UsesSeparateAdministratorAccount()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var policy = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System");
        return policy?.GetValue("TypeOfAdminApprovalMode") is 2;
    }

    private const int TokenElevationType = 18;
    private const int TokenElevationTypeLimited = 3;

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returnLength);
}
