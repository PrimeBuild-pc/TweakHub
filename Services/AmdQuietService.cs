using System.Diagnostics;
using System.IO;
using System.Security;
using Microsoft.Win32;
using TweakHub.Localization;

namespace TweakHub.Services;

/// <summary>
/// One click for Adrenalin's own extras: overlay, built-in browser, tray menu, ads, notifications, tips, animations,
/// hotkeys, issue detection and automatic updates. The registry backup of <see cref="RegistryService"/> undoes it.
/// </summary>
internal static class AmdQuietService
{
    private const string Cn = @"HKEY_CURRENT_USER\Software\AMD\CN";
    private const string Dvr = @"HKEY_CURRENT_USER\Software\AMD\DVR";
    private const string InstallManager = @"SOFTWARE\AMD\AMDInstallManager";
    private const string UpdateTask = "AMD Install Manager - Check For Updates";
    private static readonly string[] HotkeyValues = ["KMD_ChillHotkey", "KMD_DeLagHotKey", "KMD_DeLagIndicatorHotKey", "KMD_RadeonBoostHotkey"];

    /// <summary>Names and data as Adrenalin 26.12.1 writes them when the switches are turned off (it pads some strings with NULs, which it does not need back).</summary>
    internal static IReadOnlyList<RegistryValueChange> Values =>
    [
        new(Dvr, "ShowRSOverlay", "false", RegistryValueKind.String),
        new(Dvr, "HotkeysDisabled", 1),
        new(Cn, "RSXBrowserUnavailable", "true", RegistryValueKind.String),
        new(Cn, "SystemTray", "false", RegistryValueKind.String),
        new(Cn, "AllowWebContent", "false", RegistryValueKind.String),
        new(Cn, "CN_Hide_Toast_Notification", "true", RegistryValueKind.String),
        new(Cn, "CN_Hide_FeatureData", "true", RegistryValueKind.String),
        new(Cn, "AnimationEffect", "false", RegistryValueKind.String),
        new(@"HKEY_CURRENT_USER\Software\AMD\AIM", "LaunchBugTool", 0),
        new($@"HKEY_LOCAL_MACHINE\{InstallManager}\AutoUpdate", "KeepUpToDate", 0)
    ];

    private static string TaskMarker => Path.Combine(AppDataPath.UndoPath, "amd-update-task.txt");

    /// <summary>The graphics driver keeps the in-game hotkeys in its own key; a card without them is left alone.</summary>
    private static List<RegistryValueChange> DriverHotkeys()
    {
        const string display = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        var changes = new List<RegistryValueChange>();
        using var root = Registry.LocalMachine.OpenSubKey(display);
        foreach (var name in root?.GetSubKeyNames().Where(name => name.All(char.IsAsciiDigit)) ?? [])
        {
            using var adapter = root!.OpenSubKey(name);
            var present = adapter?.GetValueNames() ?? [];
            changes.AddRange(HotkeyValues.Where(value => present.Contains(value, StringComparer.OrdinalIgnoreCase))
                .Select(value => new RegistryValueChange($@"HKEY_LOCAL_MACHINE\{display}\{name}", value, 0)));
        }
        return changes;
    }

    private static List<RegistryValueChange> All() => [.. Values, .. DriverHotkeys()];

    public static bool CanRestore =>
        File.Exists(TaskMarker) || All().Any(change => RegistryService.Instance.HasBackup(change.KeyPath, change.ValueName));

    /// <summary>Null when done, else why not.</summary>
    public static async Task<string?> ApplyAsync()
    {
        try
        {
            CloseAmdSoftware();
            if (await RegistryService.Instance.ApplyValuesWithDetailsAsync(All()) is { } error) return error;
            // The Privacy View offer in Install Manager; AMD writes it again at the next update check.
            Registry.LocalMachine.DeleteSubKeyTree($@"{InstallManager}\CheckForUpdates\SmartBlur", false);
            var result = await TaskAsync("if ($task -and $task.State -ne 'Disabled') { $task | Disable-ScheduledTask | Out-Null; 'changed' }");
            if (!result.Success) return result.Error;
            if (result.Output.Contains("changed")) File.WriteAllText(TaskMarker, UpdateTask);
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException) { return L.Get("Devices:AmdNeedsAdministrator"); }
        catch (IOException ex) { return ex.Message; }
    }

    public static async Task<string?> RestoreAsync()
    {
        try
        {
            CloseAmdSoftware();
            var changes = All().Where(change => RegistryService.Instance.HasBackup(change.KeyPath, change.ValueName)).ToList();
            if (changes.Count > 0 && await RegistryService.Instance.RestoreValuesWithDetailsAsync(changes) is { } error) return error;
            if (!File.Exists(TaskMarker)) return null;
            var result = await TaskAsync("if ($task) { $task | Enable-ScheduledTask | Out-Null }");
            if (!result.Success) return result.Error;
            File.Delete(TaskMarker);
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException) { return L.Get("Devices:AmdNeedsAdministrator"); }
        catch (IOException ex) { return ex.Message; }
    }

    private static Task<PowerShellResult> TaskAsync(string action) => PowerShellService.Instance.ExecuteScriptAsync(
        $"$ErrorActionPreference = 'Stop'\n$task = Get-ScheduledTask -TaskName '{UpdateTask}' -ErrorAction SilentlyContinue\n{action}",
        requireAdministrator: true, timeout: TimeSpan.FromMinutes(1));

    // Adrenalin keeps these values in memory and would write its own back over ours.
    private static void CloseAmdSoftware()
    {
        foreach (var process in Process.GetProcessesByName("RadeonSoftware"))
        {
            using (process)
            {
                try
                {
                    process.Kill();
                    process.WaitForExit(5000);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
    }
}
