using System.IO;
using TweakHub.Localization;

namespace TweakHub.Services;

/// <summary>A documented global driver setting (NvApiDriverSettings.h) and the value TweakHub suggests for it.</summary>
/// <param name="Key">Prefix of its strings: name, explanation and cost.</param>
/// <param name="Alternative">A second documented value offered on its own button, for users the suggestion does not suit.</param>
internal sealed record NvidiaSetting(uint Id, string Key, uint Target, uint? Alternative = null);

/// <summary>What is needed to put a setting back: the user's own value, or null when the driver decided.</summary>
internal sealed record NvidiaSettingBackup(uint? UserValue, uint Applied);

/// <summary>One row of the page.</summary>
internal sealed record NvidiaSettingState(NvidiaSetting Setting, bool Supported, DrsValue Current, NvidiaSettingBackup? Backup)
{
    public string Name => L.Get($"Devices:{Setting.Key}Name");
    public string Explanation => L.Get($"Devices:{Setting.Key}Explain");
    public string CurrentText => !Supported ? L.Get("Devices:NvidiaUnsupported")
        : L.Format("Devices:NvidiaNow", Current.IsUser ? ValueText(Current.Value) : L.Format("Devices:NvidiaDriverDefault", ValueText(Current.Value)));
    public string TargetText => IsAtTarget ? L.Get("Devices:NvidiaAlreadySet") : L.Format("Devices:NvidiaSuggested", ValueText(Setting.Target));
    public bool IsAtTarget => Supported && Current.Value == Setting.Target;
    public bool CanApply => Supported && !IsAtTarget;
    public bool CanRestore => Supported && Backup is not null;
    public bool CanUseAlternative => Supported && Setting.Alternative is { } value && Current.Value != value;
    public string AlternativeText => Setting.Alternative is { } value ? L.Format("Devices:NvidiaUseValue", ValueText(value)) : string.Empty;
    public bool IsSelected { get; set; }

    /// <summary>What Restore will bring back.</summary>
    public string PreviousText => Backup?.UserValue is { } value ? ValueText(value) : L.Get("Devices:NvidiaDriverDecides");

    internal string ValueText(uint? value) => value is not { } number ? L.Get("Devices:NvidiaDriverDecides")
        : Setting.Id switch
        {
            NvidiaSettingsService.PowerMode when number <= 5 => L.Get($"Devices:NvidiaPower{number}"),
            NvidiaSettingsService.TextureQuality when number is 0xfffffff6 or 0 or 0xa or 0x14 => L.Get($"Devices:NvidiaTexture{number switch { 0 => "Quality", 0xa => "Performance", 0x14 => "HighPerformance", _ => "HighQuality" }}"),
            NvidiaSettingsService.PreRenderedFrames when number == 0 => L.Get("Devices:NvidiaApplicationDecides"),
            NvidiaSettingsService.ShaderCacheSize when number == uint.MaxValue => L.Get("Devices:NvidiaUnlimited"),
            NvidiaSettingsService.AnisoSampleOptimization or NvidiaSettingsService.GameFilters when number <= 1 => L.Get(number == 0 ? "Devices:NvidiaOff" : "Devices:NvidiaOn"),
            NvidiaSettingsService.DlssPreset when number == 0 => L.Get("Devices:NvidiaApplicationDecides"),
            NvidiaSettingsService.DlssPreset when number == NvidiaSettingsService.DlssPresetLatest => L.Get("Devices:NvidiaPresetLatest"),
            NvidiaSettingsService.DlssPreset when number <= 15 => L.Format("Devices:NvidiaPreset", (char)('A' + number - 1)),
            _ => number.ToString(L.Culture)
        };
}

/// <summary>A small set of global NVIDIA driver settings: read, apply with a backup, verify, restore exactly.</summary>
internal sealed class NvidiaSettingsService(INvidiaDrs driver, string backupPath)
{
    public static NvidiaSettingsService Instance { get; } = new(new NvidiaDrs(), Path.Combine(AppDataPath.UndoPath, "nvidia-driver-settings.json"));

    // Setting ids from NvApiDriverSettings.h: PREFERRED_PSTATE, PRERENDERLIMIT, QUALITY_ENHANCEMENTS, PS_SHADERDISKCACHE_MAX_SIZE,
    // PS_TEXFILTER_ANISO_OPTS2, ANSEL_ENABLE, NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION.
    internal const uint PowerMode = 0x1057EB71, PreRenderedFrames = 0x007BA09E, TextureQuality = 0x00CE2691, ShaderCacheSize = 0x00AC8497;
    internal const uint AnisoSampleOptimization = 0x00E73211, GameFilters = 0x1075D972, DlssPreset = 0x10E41DF3, DlssPresetLatest = 0x00FFFFFF;

    internal static readonly NvidiaSetting[] Settings =
    [
        new(ShaderCacheSize, "NvidiaShaderCache", uint.MaxValue), // PS_SHADERDISKCACHE_MAX_SIZE_MAX
        new(PowerMode, "NvidiaPowerMode", 5, 1), // PREFERRED_PSTATE_OPTIMAL_POWER (the driver's default), or PREFER_MAX for who wants it
        new(PreRenderedFrames, "NvidiaPreRendered", 1),
        new(TextureQuality, "NvidiaTextureQuality", 0x14), // QUALITY_ENHANCEMENTS_HIGHPERFORMANCE
        new(AnisoSampleOptimization, "NvidiaAnisoOptimization", 1),
        new(GameFilters, "NvidiaGameFilters", 0),
        // NVIDIA notes that RTX 20 and 30 cards pay more for the newest models and may prefer preset K (11).
        new(DlssPreset, "NvidiaDlssPreset", DlssPresetLatest, 11)
    ];

    private readonly Lock _lock = new();

    internal static bool HasNvidiaGpu() => DeviceTree.PresentIds().Any(id => id.StartsWith(@"PCI\VEN_10DE&", StringComparison.OrdinalIgnoreCase));

    private Dictionary<uint, NvidiaSettingBackup> LoadBackups() => JsonStore.Load<Dictionary<uint, NvidiaSettingBackup>>(backupPath);

    /// <summary>The current values, or null when there is no NVIDIA driver to ask.</summary>
    public IReadOnlyList<NvidiaSettingState>? Read()
    {
        lock (_lock)
        {
            using var session = driver.Open();
            return session is null ? null : Read(session, LoadBackups());
        }
    }

    private static List<NvidiaSettingState> Read(INvidiaDrsSession session, Dictionary<uint, NvidiaSettingBackup> backups) => Settings.Select(setting =>
    {
        try
        {
            if (session.Supports(setting.Id)) return new NvidiaSettingState(setting, true, session.Read(setting.Id), backups.GetValueOrDefault(setting.Id));
        }
        catch (NvidiaDrsException) { } // one setting this driver answers oddly about must not hide the others
        return new NvidiaSettingState(setting, false, default, null);
    }).ToList();

    /// <summary>Applies the suggested values. Returns null when all of them were saved and read back, or the reason.</summary>
    public string? Apply(IReadOnlyCollection<uint> ids) => Apply(ids, state => state.CanApply, setting => setting.Target);

    /// <summary>The same as Apply, with the setting's second value.</summary>
    public string? ApplyAlternative(uint id) => Apply([id], state => state.CanUseAlternative, setting => setting.Alternative!.Value);

    private string? Apply(IReadOnlyCollection<uint> ids, Func<NvidiaSettingState, bool> applies, Func<NvidiaSetting, uint> target) => Change(ids, applies,
        (session, state) => session.Write(state.Setting.Id, target(state.Setting)),
        (before, now) => now.Value == target(before.Setting),
        (backups, state) =>
        {
            // Applied, then changed elsewhere: the newer value is the one to come back to.
            var ours = backups.TryGetValue(state.Setting.Id, out var old) && state.Current.Value == old.Applied && state.Current.IsUser;
            // Applied follows every write, so switching between our own two values never replaces the original one.
            backups[state.Setting.Id] = new(ours ? old!.UserValue : state.Current.IsUser ? state.Current.Value : null, target(state.Setting));
        }, keepBackup: true);

    /// <summary>Puts back the user's previous value, or lets the driver decide again when there was none.</summary>
    public string? Restore(IReadOnlyCollection<uint> ids) => Change(ids, state => state.CanRestore, Restore,
        (before, now) => before.Backup!.UserValue is { } value ? now.IsUser && now.Value == value : !now.IsUser, null, keepBackup: false);

    private static void Restore(INvidiaDrsSession session, NvidiaSettingState state)
    {
        if (state.Backup!.UserValue is { } value) session.Write(state.Setting.Id, value);
        else session.Delete(state.Setting.Id);
    }

    private string? Change(IReadOnlyCollection<uint> ids, Func<NvidiaSettingState, bool> applies, Action<INvidiaDrsSession, NvidiaSettingState> change,
        Func<NvidiaSettingState, DrsValue, bool> verified, Action<Dictionary<uint, NvidiaSettingBackup>, NvidiaSettingState>? backUp, bool keepBackup)
    {
        lock (_lock)
        {
            List<NvidiaSettingState> states;
            try
            {
                var backups = LoadBackups();
                using (var session = driver.Open())
                {
                    if (session is null) return L.Get("Devices:NvidiaUnavailable");
                    var chosen = Read(session, backups).Where(state => ids.Contains(state.Setting.Id)).ToList();
                    // Said before anything changes: leaving one out silently would look like it had worked.
                    if (chosen.Any(state => !state.Supported)) return L.Get("Devices:NvidiaUnsupported");
                    if (backUp is null && chosen.Any(state => state.Backup is null)) return L.Get("Tweaks:NoBackupAvailable");
                    states = chosen.Where(applies).ToList();
                    if (states.Count == 0) return null;
                    var previous = new Dictionary<uint, NvidiaSettingBackup>(backups);
                    if (backUp is not null)
                    {
                        // On disk before the driver changes: a crash in between must not lose the old value.
                        foreach (var state in states) backUp(backups, state);
                        JsonStore.Save(backupPath, backups);
                    }
                    try
                    {
                        foreach (var state in states) change(session, state);
                        session.Save();
                    }
                    catch (NvidiaDrsException) when (backUp is not null)
                    {
                        // The driver stored nothing, so there is nothing new to restore.
                        JsonStore.Save(backupPath, previous);
                        throw;
                    }
                }
                // A new session reads what the driver really stored.
                using var check = driver.Open();
                if (check is null || !states.All(state => verified(state, check.Read(state.Setting.Id)))) return L.Get("Devices:NvidiaVerifyFailed");
                if (!keepBackup)
                {
                    foreach (var state in states) backups.Remove(state.Setting.Id);
                    JsonStore.Save(backupPath, backups);
                }
                return null;
            }
            catch (NvidiaDrsException ex)
            {
                return ex.Status == NvidiaDrsException.InvalidUserPrivilege ? L.Get("Devices:NvidiaNeedsAdministrator") : L.Format("Devices:NvidiaError", ex.Message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
        }
    }
}
