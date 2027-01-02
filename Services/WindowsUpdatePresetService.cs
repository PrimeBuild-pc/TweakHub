using System.IO;
using Microsoft.Win32;
using TweakHub.Localization;

namespace TweakHub.Services;

internal enum WindowsUpdatePreset
{
    Default,
    Disabled,
    Security,
    Custom
}

internal sealed class WindowsUpdatePresetService
{
    private const string MachineBackupKey = @"SOFTWARE\TweakHub\WindowsUpdate";
    private const string MachineBackupName = "ServiceTaskBackup";
    private readonly string _scriptPath;
    private readonly string _legacyBackupPath;
    private readonly Func<bool> _hasMachineBackup;
    private readonly SemaphoreSlim _operation = new(1, 1);

    public static WindowsUpdatePresetService Instance { get; } = new(
        Path.Combine(AppContext.BaseDirectory, "Scripts", "WindowsUpdatePreset.ps1"),
        Path.Combine(AppDataPath.BasePath, "windows-update-backup.json"));

    internal static readonly RegistryValueChange[] PresetRegistryValues =
    [
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoUpdate", null),
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "AUOptions", null),
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoRebootWithLoggedOnUsers", null),
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "AUPowerManagement", null),
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "ExcludeWUDriversInQualityUpdate", null),
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "SetUpdateNotificationLevel", null),
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "UpdateNotificationLevel", null),
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "DeferFeatureUpdates", null),
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "DeferFeatureUpdatesPeriodInDays", null),
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "DeferQualityUpdates", null),
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "DeferQualityUpdatesPeriodInDays", null),
        new(@"HKLM\SOFTWARE\Microsoft\WindowsUpdate\UX\Settings", "BranchReadinessLevel", null),
        new(@"HKLM\SOFTWARE\Microsoft\WindowsUpdate\UX\Settings", "DeferFeatureUpdatesPeriodInDays", null),
        new(@"HKLM\SOFTWARE\Microsoft\WindowsUpdate\UX\Settings", "DeferQualityUpdatesPeriodInDays", null),
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\DriverSearching", "DontPromptForWindowsUpdate", null),
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\DriverSearching", "DontSearchWindowsUpdate", null),
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\DriverSearching", "DriverUpdateWizardWuSearchEnabled", null),
        new(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\DeliveryOptimization\Config", "DODownloadMode", null),
        // Security sets this and every preset clears it. SettingsPageVisibility is left out on purpose: the script only
        // removes 'hide:windowsupdate', and backing it up here would let a preset restore undo the Windows AI tweak.
        new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\Device Metadata", "PreventDeviceMetadataFromNetwork", null)
    ];

    // Home editions report EditionID Core, CoreN, CoreSingleLanguage or CoreCountrySpecific.
    internal static bool IsHomeEditionId(string? editionId) => editionId?.StartsWith("Core", StringComparison.OrdinalIgnoreCase) == true;

    public static bool IsHomeEdition => IsHomeEditionId(EditionId);

    // Microsoft documents some policies as honoured only by these editions; Pro, Pro Education and Home ignore them.
    internal static bool IsEnterpriseClassEditionId(string? editionId) =>
        new[] { "Enterprise", "Education", "IoTEnterprise", "Server" }.Any(prefix => editionId?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true);

    public static bool IsEnterpriseClassEdition => IsEnterpriseClassEditionId(EditionId);

    private static string? EditionId =>
        Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID", null) as string;

    internal WindowsUpdatePresetService(string scriptPath, string legacyBackupPath, Func<bool>? hasMachineBackup = null)
    {
        _scriptPath = scriptPath;
        _legacyBackupPath = legacyBackupPath;
        _hasMachineBackup = hasMachineBackup ?? HasMachineBackup;
    }

    internal bool HasLegacyBackup => File.Exists(_legacyBackupPath);

    public bool HasBackup => HasLegacyBackup || _hasMachineBackup() || PresetRegistryValues.Any(change =>
        RegistryService.Instance.HasBackup(change.KeyPath, change.ValueName));

    private static bool HasRegistryBackup => PresetRegistryValues.All(change =>
        RegistryService.Instance.HasBackup(change.KeyPath, change.ValueName));

    internal bool HasCompleteBackup => HasRegistryBackup && (_hasMachineBackup() || !HasLegacyBackup);

    internal bool HasAnySnapshot => _hasMachineBackup() || HasLegacyBackup || HasRegistryBackup;

    internal static bool IncludesRegistryValue(string? path, string? name) =>
        path is not null && name is not null && PresetRegistryValues.Any(change =>
            string.Equals(RegistryService.BackupKey(change.KeyPath, change.ValueName),
                RegistryService.BackupKey(path, name), StringComparison.OrdinalIgnoreCase));

    internal static bool IsSharedToggle(string valueName) =>
        valueName is "ExcludeWUDriversInQualityUpdate" or "PreventDeviceMetadataFromNetwork";

    /// <summary>For the other writers of these values: runs only while no mode is being applied or restored, and never waits.</summary>
    internal async Task<string?> RunExclusiveAsync(Func<bool, Task<string?>> operation)
    {
        if (!_operation.Wait(0)) return L.Get("Tweaks:TweakOperationBusy");
        try { return await operation(HasAnySnapshot); }
        finally { _operation.Release(); }
    }

    public async Task<PowerShellResult> ApplyAsync(WindowsUpdatePreset preset)
    {
        if (preset == WindowsUpdatePreset.Custom) throw new ArgumentOutOfRangeException(nameof(preset));
        if (!_operation.Wait(0)) return RegistryRestoreFailed();
        try
        {
            if (HasLegacyBackup && !_hasMachineBackup()) return LegacyBackupNeedsReview();
            var registry = RegistryService.Instance;
            if (!registry.TryReservePresetValues(PresetRegistryValues, () => HasAnySnapshot))
                return new PowerShellResult { Error = L.Get("Tweaks:PresetToggleConflict"), ExitCode = -1 };

            var result = await RunAsync(preset.ToString(), requireAdministrator: true, TimeSpan.FromMinutes(10));
            var expected = ExpectedRegistryValues(preset);
            if (result.Success && expected.All(registry.Matches))
            {
                registry.RememberWrites(expected);
                return result;
            }
            return result.Success ? RegistryRestoreFailed() : result;
        }
        finally { _operation.Release(); }
    }

    public async Task<PowerShellResult> RestoreAsync()
    {
        if (!_operation.Wait(0)) return RegistryRestoreFailed();
        try
        {
            var hasMachineBackup = _hasMachineBackup();
            if (!hasMachineBackup && HasLegacyBackup) return LegacyBackupNeedsReview();
            if (!HasRegistryBackup) return RegistryRestoreFailed();

            var registry = RegistryService.Instance;
            var legacyExpected = Array.Empty<RegistryValueChange>();
            if (hasMachineBackup && PresetRegistryValues.Any(change =>
                registry.LastVerifiedWrite(change.KeyPath, change.ValueName) is null))
            {
                var previous = await DetectAsync();
                if (previous != WindowsUpdatePreset.Custom) legacyExpected = ExpectedRegistryValues(previous);
            }
            for (var i = 0; i < PresetRegistryValues.Length; i++)
            {
                var change = PresetRegistryValues[i];
                if (registry.IsAtOriginal(change.KeyPath, change.ValueName) == true) continue;
                var expected = registry.LastVerifiedWrite(change.KeyPath, change.ValueName) ??
                    legacyExpected.ElementAtOrDefault(i);
                if (expected is null || !registry.Matches(expected)) return RegistryRestoreFailed();
            }

            var result = hasMachineBackup
                ? await RunAsync("Restore", requireAdministrator: true, TimeSpan.FromMinutes(10))
                : new PowerShellResult { Success = true };
            if (!result.Success) return result;

            return await registry.RestoreValuesAsync(PresetRegistryValues, legacyExpected, presetRestore: true)
                ? result : RegistryRestoreFailed();
        }
        finally { _operation.Release(); }
    }

    internal static RegistryValueChange[] ExpectedRegistryValues(WindowsUpdatePreset preset)
    {
        Dictionary<string, int> values = preset switch
        {
            WindowsUpdatePreset.Default => new(),
            WindowsUpdatePreset.Disabled => new()
            {
                ["NoAutoUpdate"] = 1, ["AUOptions"] = 1, ["DODownloadMode"] = 0
            },
            WindowsUpdatePreset.Security => new()
            {
                ["PreventDeviceMetadataFromNetwork"] = 1, ["DontPromptForWindowsUpdate"] = 1,
                ["DontSearchWindowsUpdate"] = 1, ["DriverUpdateWizardWuSearchEnabled"] = 0,
                ["ExcludeWUDriversInQualityUpdate"] = 1, ["DeferFeatureUpdates"] = 1,
                ["DeferFeatureUpdatesPeriodInDays"] = 365, ["AUOptions"] = 2,
                ["NoAutoRebootWithLoggedOnUsers"] = 1, ["AUPowerManagement"] = 0
            },
            _ => throw new ArgumentOutOfRangeException(nameof(preset))
        };
        return PresetRegistryValues.Select(change => change with
        {
            // The script only sets policy values, never the similarly named UX settings.
            Value = !change.KeyPath.Contains(@"\UX\", StringComparison.OrdinalIgnoreCase) &&
                values.TryGetValue(change.ValueName, out var value) ? value : null
        }).ToArray();
    }

    private static bool HasMachineBackup()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(MachineBackupKey);
        return key?.GetValue(MachineBackupName) is string;
    }

    private static PowerShellResult LegacyBackupNeedsReview() =>
        new() { Error = L.Get("Tweaks:WindowsUpdateLegacyBackup"), ExitCode = -1 };

    private static PowerShellResult RegistryRestoreFailed() =>
        new() { Error = L.Get("Tweaks:RestoreFailed"), ExitCode = -1 };

    public async Task<WindowsUpdatePreset> DetectAsync()
    {
        try
        {
            var result = await RunAsync("Status", requireAdministrator: false, TimeSpan.FromSeconds(30));
            if (result.Success)
            {
                var marker = result.Output.Split('\n', StringSplitOptions.TrimEntries)
                    .LastOrDefault(line => line.StartsWith("PRESET:", StringComparison.OrdinalIgnoreCase));
                if (marker != null && Enum.TryParse<WindowsUpdatePreset>(marker[7..], true, out var preset)) return preset;
            }
        }
        catch { }
        return WindowsUpdatePreset.Custom;
    }

    public string GetPreview(WindowsUpdatePreset preset) => preset == WindowsUpdatePreset.Custom
        ? string.Empty
        : $"& {PowerShellService.Literal(_scriptPath)} -Preset '{preset}'";

    private Task<PowerShellResult> RunAsync(string preset, bool requireAdministrator, TimeSpan timeout)
    {
        EnsureScriptExists();
        // Include the bundled code in the bytes checked by the elevated runner.
        var script = File.ReadAllText(_scriptPath);
        return PowerShellService.Instance.ExecuteScriptAsync(
            $"& {{\n{script}\n}} -Preset '{preset}'", requireAdministrator, timeout);
    }

    private void EnsureScriptExists()
    {
        if (!File.Exists(_scriptPath)) throw new FileNotFoundException(L.Get("Tweaks:WindowsUpdateScriptMissing"), _scriptPath);
    }
}
