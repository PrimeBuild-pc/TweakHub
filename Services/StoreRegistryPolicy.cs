using TweakHub.Localization;

namespace TweakHub.Services;

/// <summary>
/// Microsoft Store build: which registry locations the packaged process and custom content may write.
/// The packaged process runs under MSIX Flexible Virtualization, so an HKCU write outside <see cref="UserKeys"/>
/// would land in the package's private hive; custom tweaks and playbooks are limited to the lists below.
/// </summary>
internal static class StoreRegistryPolicy
{
    /// <summary>The HKCU subtrees built-in features write. Kept equal to ExcludedKeys in packaging/msix/AppxManifest.xml (tested).</summary>
    internal static readonly string[] UserKeys =
    [
        @"HKEY_CURRENT_USER\Control Panel\Desktop",
        @"HKEY_CURRENT_USER\Control Panel\Mouse",
        @"HKEY_CURRENT_USER\Software\Microsoft\DirectX\UserGpuPreferences",
        @"HKEY_CURRENT_USER\Software\Microsoft\Siuf\Rules",
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo",
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Applets\Regedit",
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced",
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize",
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects",
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\GameDVR",
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Privacy",
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\PushNotifications",
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Search",
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\SearchSettings",
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement",
        @"HKEY_CURRENT_USER\System\GameConfigStore",
    ];

    /// <summary>Machine keys custom tweaks may change (always through the elevated child): performance keys the built-in catalogue uses.</summary>
    internal static readonly string[] MachineKeys =
    [
        @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile",
        @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching",
        @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\CrashControl",
        @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\GraphicsDrivers",
        @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Power\PowerThrottling",
        @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\PriorityControl",
        @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters",
        @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Power",
    ];

    /// <summary>Never writable by custom content, even under an allowed key: security, credentials, browsers, autorun, policies, other apps.</summary>
    internal static readonly string[] DeniedSegments =
    [
        @"\Policies\", @"\Run\", @"\RunOnce\", @"\RunServices", @"\Winlogon\", @"\Image File Execution Options\",
        @"\Active Setup\", @"\ShellEx", @"\ShellIconOverlayIdentifiers\", @"\Shell Folders\", @"\Environment\",
        @"\Classes\", @"\Services\", @"\Lsa\", @"\SecurityProviders\", @"\Windows Defender", @"\Credentials\",
        @"\Cryptography\", @"\Protect\", @"\Internet Settings\", @"\AppCertDlls\", @"\KnownDLLs\",
        @"\Google\", @"\Mozilla\", @"\BraveSoftware\", @"\Edge\", @"\Opera Software\",
    ];

    /// <summary>Values that start programs or replace the shell, wherever they are.</summary>
    internal static readonly string[] DeniedValues =
        ["SCRNSAVE.EXE", "BootExecute", "SetupExecute", "Shell", "Userinit", "Load", "Run", "AppInit_DLLs", "Debugger"];

    // "HKCU\x" and "HKEY_CURRENT_USER\x\" compare as "HKEY_CURRENT_USER\x\".
    private static string Normalize(string keyPath) => RegistryService.BackupKey(keyPath.Trim().TrimEnd('\\'), string.Empty);

    private static bool Under(string normalized, IEnumerable<string> keys) =>
        keys.Any(key => normalized.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase));

    /// <summary>True when the packaged process's write to this HKCU key reaches the real hive (key excluded from virtualization).</summary>
    internal static bool IsExcludedUserKey(string keyPath) => Under(Normalize(keyPath), UserKeys);

    /// <summary>Why custom content may not write this value in the Store build; null when it may.</summary>
    internal static string? CustomViolation(string keyPath, string valueName)
    {
        var path = Normalize(keyPath);
        var allowed = Under(path, UserKeys) || Under(path, MachineKeys);
        var denied = DeniedSegments.Any(segment => path.Contains(segment, StringComparison.OrdinalIgnoreCase))
            || DeniedValues.Contains(valueName.Trim(), StringComparer.OrdinalIgnoreCase);
        return allowed && !denied ? null : L.Format("UI:StoreRegistryBlocked", keyPath.Trim() + "\\" + valueName.Trim());
    }

    /// <summary>Store build only: refuses a custom tweak or playbook value outside the allowlist.</summary>
    internal static void EnsureCustomAllowed(string keyPath, string valueName)
    {
        if (StoreDistribution.IsStoreBuild && CustomViolation(keyPath, valueName) is { } reason)
            throw new ArgumentException(reason, nameof(keyPath));
    }

    /// <summary>
    /// Store build only: an HKCU write the packaged process makes itself must be on the excluded list, or it would be
    /// virtualized and silently lost. Keys only the elevated child writes (HKCU\Software\Policies) run outside the package.
    /// </summary>
    internal static void EnsureReachesWindows(string keyPath)
    {
        if (StoreDistribution.IsStoreBuild && Normalize(keyPath).StartsWith(@"HKEY_CURRENT_USER\", StringComparison.OrdinalIgnoreCase)
            && !RegistryService.RequiresElevation(keyPath) && !IsExcludedUserKey(keyPath))
            throw new ArgumentException(L.Format("UI:StoreRegistryBlocked", keyPath), nameof(keyPath));
    }
}
