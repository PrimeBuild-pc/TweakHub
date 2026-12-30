using System.IO;
using System.Text.RegularExpressions;
using TweakHub.Localization;

namespace TweakHub.Services;

/// <summary>A documented global driver setting (NvApiDriverSettings.h) and the value TweakHub suggests for it.</summary>
/// <param name="Key">Prefix of its strings: name, explanation and cost.</param>
/// <param name="Alternative">A second documented value offered on its own button, for users the suggestion does not suit.</param>
/// <param name="Switch">A second setting the driver needs at 1 before it uses this one.</param>
internal sealed record NvidiaSetting(uint Id, string Key, uint Target, uint? Alternative = null, uint? Switch = null);

/// <summary>What is needed to put a setting back: the user's own value, or null when the driver decided.</summary>
internal sealed record NvidiaSettingBackup(uint? UserValue, uint Applied, bool WroteSwitch = false, uint? SwitchUserValue = null);

/// <summary>One row of the page.</summary>
internal sealed record NvidiaSettingState(NvidiaSetting Setting, bool Supported, DrsValue Current, NvidiaSettingBackup? Backup)
{
    public DrsValue Switch { get; init; }
    private bool SwitchedOn => Setting.Switch is null || Switch.Value == 1;
    public string Name => L.Get($"Devices:{Setting.Key}Name");
    public string Explanation => L.Get($"Devices:{Setting.Key}Explain");
    public string CurrentText => !Supported ? L.Get("Devices:NvidiaUnsupported")
        : L.Format("Devices:NvidiaNow", Current.IsUser ? ValueText(Current.Value) : L.Format("Devices:NvidiaDriverDefault", ValueText(Current.Value)));
    public string TargetText => IsAtTarget ? L.Get("Devices:NvidiaAlreadySet") : L.Format("Devices:NvidiaSuggested", ValueText(Setting.Target));
    public bool IsAtTarget => Supported && Current.Value == Setting.Target && SwitchedOn;
    public bool CanApply => Supported && !IsAtTarget;
    public bool CanRestore => Supported && Backup is not null;
    public bool CanUseAlternative => Supported && Setting.Alternative is { } value && (Current.Value != value || !SwitchedOn);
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
    // PS_TEXFILTER_ANISO_OPTS2, ANSEL_ENABLE, NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION, NGX_DLSS_SR_OVERRIDE.
    internal const uint PowerMode = 0x1057EB71, PreRenderedFrames = 0x007BA09E, TextureQuality = 0x00CE2691, ShaderCacheSize = 0x00AC8497;
    internal const uint AnisoSampleOptimization = 0x00E73211, GameFilters = 0x1075D972, DlssPreset = 0x10E41DF3, DlssPresetLatest = 0x00FFFFFF, DlssOverride = 0x10E41E01;

    internal static readonly NvidiaSetting[] Settings =
    [
        new(ShaderCacheSize, "NvidiaShaderCache", uint.MaxValue), // PS_SHADERDISKCACHE_MAX_SIZE_MAX
        new(PowerMode, "NvidiaPowerMode", 5, 1), // PREFERRED_PSTATE_OPTIMAL_POWER (the driver's default), or PREFER_MAX for who wants it
        new(PreRenderedFrames, "NvidiaPreRendered", 1),
        new(TextureQuality, "NvidiaTextureQuality", 0x14), // QUALITY_ENHANCEMENTS_HIGHPERFORMANCE
        new(AnisoSampleOptimization, "NvidiaAnisoOptimization", 1),
        new(GameFilters, "NvidiaGameFilters", 0),
        // Latest with the override on is what the NVIDIA App writes for "Recommended": the model follows the DLSS mode.
        new(DlssPreset, "NvidiaDlssPreset", DlssPresetLatest, 11, DlssOverride)
    ];

    /// <summary>The same list with the values suggested for this card.</summary>
    internal static IEnumerable<NvidiaSetting> SettingsFor(string gpu) => !IsRtx20Or30(gpu) ? Settings
        // NVIDIA notes that RTX 20 and 30 cards pay more for the newest models and may prefer preset K (11).
        : Settings.Select(setting => setting.Id == DlssPreset ? setting with { Target = 11, Alternative = DlssPresetLatest } : setting);

    // Turing and Ampere, desktop, laptop and workstation names. "RTX 2000 Ada" is newer and must not match.
    internal static bool IsRtx20Or30(string gpu) =>
        Regex.IsMatch(gpu, @"\bRTX (20|30)[5-9]0|\bRTX A\d|\bQuadro RTX\b|\bTITAN RTX\b", RegexOptions.IgnoreCase);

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

    private static List<NvidiaSettingState> Read(INvidiaDrsSession session, Dictionary<uint, NvidiaSettingBackup> backups) => SettingsFor(session.GpuName).Select(setting =>
    {
        try
        {
            if (session.Supports(setting.Id) && (setting.Switch is not { } id || session.Supports(id)))
                return new NvidiaSettingState(setting, true, session.Read(setting.Id), backups.GetValueOrDefault(setting.Id))
                {
                    Switch = setting.Switch is { } other ? session.Read(other) : default
                };
        }
        catch (NvidiaDrsException) { } // one setting this driver answers oddly about must not hide the others
        return new NvidiaSettingState(setting, false, default, null);
    }).ToList();

    /// <summary>Applies the suggested values. Returns null when all of them were saved and read back, or the reason.</summary>
    public string? Apply(IReadOnlyCollection<uint> ids) => Apply(ids, state => state.CanApply, setting => setting.Target);

    /// <summary>The same as Apply, with the setting's second value.</summary>
    public string? ApplyAlternative(uint id) => Apply([id], state => state.CanUseAlternative, setting => setting.Alternative!.Value);

    private string? Apply(IReadOnlyCollection<uint> ids, Func<NvidiaSettingState, bool> applies, Func<NvidiaSetting, uint> target) => Change(ids, applies,
        (session, state) =>
        {
            session.Write(state.Setting.Id, target(state.Setting));
            if (state.Setting.Switch is { } id) session.Write(id, 1);
        },
        (session, state) => session.Read(state.Setting.Id).Value == target(state.Setting)
            && (state.Setting.Switch is not { } id || session.Read(id).Value == 1),
        (backups, state) =>
        {
            var old = backups.GetValueOrDefault(state.Setting.Id);
            static uint? User(DrsValue value) => value.IsUser ? value.Value : null;
            // Applied follows every write, so switching between our own two values never replaces the original one.
            var value = old is not null && state.Current.IsUser && state.Current.Value == old.Applied ? old.UserValue : User(state.Current);
            var switchValue = old is { WroteSwitch: true } && state.Switch.Value == 1 ? old.SwitchUserValue : User(state.Switch);
            backups[state.Setting.Id] = new(value, target(state.Setting), state.Setting.Switch is not null, switchValue);
        }, keepBackup: true);

    /// <summary>Puts back the user's previous value, or lets the driver decide again when there was none.</summary>
    public string? Restore(IReadOnlyCollection<uint> ids) => Change(ids, state => state.CanRestore,
        (session, state) =>
        {
            PutBack(session, state.Setting.Id, state.Backup!.UserValue);
            if (state.Backup.WroteSwitch && state.Setting.Switch is { } id) PutBack(session, id, state.Backup.SwitchUserValue);
        },
        (session, state) => IsBack(session, state.Setting.Id, state.Backup!.UserValue)
            && (!state.Backup.WroteSwitch || state.Setting.Switch is not { } id || IsBack(session, id, state.Backup.SwitchUserValue)),
        null, keepBackup: false);

    private static void PutBack(INvidiaDrsSession session, uint id, uint? userValue)
    {
        if (userValue is { } value) session.Write(id, value);
        else session.Delete(id);
    }

    private static bool IsBack(INvidiaDrsSession session, uint id, uint? userValue)
    {
        var now = session.Read(id);
        return userValue is { } value ? now.IsUser && now.Value == value : !now.IsUser;
    }

    private string? Change(IReadOnlyCollection<uint> ids, Func<NvidiaSettingState, bool> applies, Action<INvidiaDrsSession, NvidiaSettingState> change,
        Func<INvidiaDrsSession, NvidiaSettingState, bool> verified, Action<Dictionary<uint, NvidiaSettingBackup>, NvidiaSettingState>? backUp, bool keepBackup)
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
                if (check is null || !states.All(state => verified(check, state))) return L.Get("Devices:NvidiaVerifyFailed");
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
