using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using TweakHub.Localization;

namespace TweakHub.Services;

/// <summary>A global driver setting (NvApiDriverSettings.h or NVIDIA Profile Inspector) and the value TweakHub suggests for it.</summary>
/// <param name="Key">Prefix of its strings: name, explanation and cost.</param>
/// <param name="Alternative">A second documented value offered on its own button, for users the suggestion does not suit.</param>
/// <param name="Switch">A second setting written together with this one, without which it does not count as set.</param>
/// <param name="Unlisted">Not in NVIDIA's public header: the driver stores it but has no name for it, so it cannot be asked whether it knows it.</param>
/// <param name="Mirrored">The second setting takes the same value as the first, instead of 1.</param>
/// <param name="Also">Further settings that can turn this one off whatever it holds. Each value is the driver's own, written back with it.</param>
internal sealed record NvidiaSetting(uint Id, string Key, uint Target, uint? Alternative = null, uint? Switch = null, bool Unlisted = false, bool Mirrored = false, IReadOnlyList<(uint Id, uint Value)>? Also = null)
{
    /// <summary>What <see cref="Switch"/> holds when this setting holds the value.</summary>
    public uint SwitchValue(uint value) => Mirrored ? value : 1;
}

/// <summary>What is needed to put a setting back: the user's own value, or null when the driver decided.</summary>
internal sealed record NvidiaSettingBackup(uint? UserValue, uint Applied, bool WroteSwitch = false, uint? SwitchUserValue = null, Dictionary<uint, uint?>? Also = null);

/// <summary>One row of the page.</summary>
internal sealed record NvidiaSettingState(NvidiaSetting Setting, bool Supported, DrsValue Current, NvidiaSettingBackup? Backup) : IDriverSettingState
{
    public uint Id => Setting.Id;
    public DrsValue Switch { get; init; }
    public IReadOnlyDictionary<uint, DrsValue> Also { get; init; } = new Dictionary<uint, DrsValue>();
    /// <summary>Another setting holds a value that turns this one off, whatever this one says.</summary>
    private bool IsBlocked => Setting.Also?.Any(other => Also.GetValueOrDefault(other.Id).Value is { } value && value != other.Value) == true;
    private bool SwitchMatches(uint value) => Setting.Switch is null || Switch.Value == Setting.SwitchValue(value);
    public string Name => L.Get($"Devices:{Setting.Key}Name");
    public string Explanation => L.Get($"Devices:{Setting.Key}Explain");
    public string CurrentText => !Supported ? L.Get("Devices:NvidiaUnsupported")
        : L.Format("Devices:NvidiaNow", IsBlocked ? ValueText(0u)
            : Current.IsUser || Current.Value is null ? ValueText(Current.Value) : L.Format("Devices:NvidiaDriverDefault", ValueText(Current.Value)));
    public string TargetText => IsAtTarget ? L.Get("Devices:NvidiaAlreadySet") : L.Format("Devices:NvidiaSuggested", ValueText(Setting.Target));
    public bool IsAtTarget => Supported && !IsBlocked && Current.Value == Setting.Target && SwitchMatches(Setting.Target);
    public bool CanApply => Supported && !IsAtTarget;
    public bool CanRestore => Supported && Backup is not null;
    public bool CanUseAlternative => Supported && Setting.Alternative is { } value && (IsBlocked || Current.Value != value || !SwitchMatches(value));
    public string AlternativeText => Setting.Alternative is { } value ? L.Format("Devices:NvidiaUseValue", ValueText(value)) : string.Empty;
    public bool IsSelected { get; set; }

    /// <summary>What Restore will bring back.</summary>
    public string PreviousText => Backup is { Also: { } saved } && Setting.Also?.Any(other => saved.GetValueOrDefault(other.Id) is { } held && held != other.Value) == true ? ValueText(0u)
        : Backup?.UserValue is { } value ? ValueText(value) : L.Get("Devices:NvidiaDriverDecides");

    public string ApplyChange => $"{ValueText(HeldValue)} → {ValueText(Setting.Target)}";
    public string AlternativeChange => $"{ValueText(HeldValue)} → {ValueText(Setting.Alternative)}";
    public string RestoreChange => $"{ValueText(HeldValue)} → {PreviousText}";
    private uint? HeldValue => IsBlocked ? 0u : Current.Value;

    internal string ValueText(uint? value) => value is not { } number ? L.Get("Devices:NvidiaDriverDecides")
        : Setting.Id switch
        {
            NvidiaSettingsService.PowerMode when number <= 5 => L.Get($"Devices:NvidiaPower{number}"),
            NvidiaSettingsService.TextureQuality when number is 0xfffffff6 or 0 or 0xa or 0x14 => L.Get($"Devices:NvidiaTexture{number switch { 0 => "Quality", 0xa => "Performance", 0x14 => "HighPerformance", _ => "HighQuality" }}"),
            NvidiaSettingsService.PreRenderedFrames when number == 0 => L.Get("Devices:NvidiaApplicationDecides"),
            NvidiaSettingsService.ShaderCacheSize when number == uint.MaxValue => L.Get("Devices:NvidiaUnlimited"),
            NvidiaSettingsService.AnisoSampleOptimization or NvidiaSettingsService.GameFilters when number <= 1 => L.Get(number == 0 ? "Devices:NvidiaOff" : "Devices:NvidiaOn"),
            NvidiaSettingsService.DlssPreset or NvidiaSettingsService.RayPreset or NvidiaSettingsService.FramePreset when number == 0 => L.Get("Devices:NvidiaApplicationDecides"),
            NvidiaSettingsService.DlssPreset or NvidiaSettingsService.RayPreset or NvidiaSettingsService.FramePreset when number == NvidiaSettingsService.DlssPresetLatest => L.Get("Devices:NvidiaPresetLatest"),
            NvidiaSettingsService.DlssPreset or NvidiaSettingsService.RayPreset or NvidiaSettingsService.FramePreset when number == NvidiaSettingsService.DlssPresetDefault => L.Get("Devices:NvidiaPresetDefault"),
            NvidiaSettingsService.DlssPreset or NvidiaSettingsService.RayPreset or NvidiaSettingsService.FramePreset when number <= 26 => L.Format("Devices:NvidiaPreset", (char)('A' + number - 1)),
            NvidiaSettingsService.FrameRateLimit when number == 0 => L.Get("Devices:NvidiaOff"),
            NvidiaSettingsService.FrameRateLimit when number <= 1023 => L.Format("Devices:NvidiaFps", number), // FRL_FPS_MAX
            NvidiaSettingsService.VSync when number == NvidiaSettingsService.VSyncApplication => L.Get("Devices:NvidiaApplicationDecides"),
            NvidiaSettingsService.VSync when number == NvidiaSettingsService.VSyncOff => L.Get("Devices:NvidiaOff"),
            NvidiaSettingsService.VSync when number == NvidiaSettingsService.VSyncOn => L.Get("Devices:NvidiaOn"),
            NvidiaSettingsService.VSync when number == 0x18888888 => L.Get("Devices:NvidiaVsyncFast"), // VSYNCMODE_VIRTUAL
            NvidiaSettingsService.VSync when number == 0x32610244 => "1/2",
            NvidiaSettingsService.VSync when number == 0x71271021 => "1/3",
            NvidiaSettingsService.VSync when number == 0x13245256 => "1/4",
            NvidiaSettingsService.ThreadedOptimization when number <= 2 => L.Get(number switch { 0 => "Devices:NvidiaAutomatic", 1 => "Devices:NvidiaOn", _ => "Devices:NvidiaOff" }),
            NvidiaSettingsService.GsyncMode when number <= 2 => L.Get(number switch { 0 => "Devices:NvidiaOff", 1 => "Devices:NvidiaGsyncFullscreen", _ => "Devices:NvidiaGsyncWindowed" }),
            NvidiaSettingsService.DlssMode when number == 3 => L.Get("Devices:NvidiaApplicationDecides"),
            NvidiaSettingsService.DlssMode when number == 4 => "DLAA",
            NvidiaSettingsService.DlssMode when number <= 6 => L.Get($"Devices:NvidiaDlssMode{number}"),
            NvidiaSettingsService.ResizableBar when number <= 1 => L.Get(number == 0 ? "Devices:NvidiaOff" : "Devices:NvidiaOn"),
            _ => number.ToString(L.Culture)
        };
}

/// <summary>A small set of global NVIDIA driver settings: read, apply with a backup, verify, restore exactly.</summary>
internal sealed class NvidiaSettingsService(INvidiaDrs driver, string backupPath, Func<int>? refreshRate = null) : IDriverSettings
{
    public static NvidiaSettingsService Instance { get; } = new(new NvidiaDrs(), Path.Combine(AppDataPath.UndoPath, "nvidia-driver-settings.json"));

    // Setting ids from NvApiDriverSettings.h: PREFERRED_PSTATE, PRERENDERLIMIT, QUALITY_ENHANCEMENTS, PS_SHADERDISKCACHE_MAX_SIZE,
    // PS_TEXFILTER_ANISO_OPTS2, ANSEL_ENABLE, NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION, NGX_DLSS_SR_OVERRIDE.
    internal const uint PowerMode = 0x1057EB71, PreRenderedFrames = 0x007BA09E, TextureQuality = 0x00CE2691, ShaderCacheSize = 0x00AC8497;
    internal const uint AnisoSampleOptimization = 0x00E73211, GameFilters = 0x1075D972, DlssPreset = 0x10E41DF3, DlssPresetLatest = 0x00FFFFFF, DlssPresetDefault = 0x00FFFFFE, DlssOverride = 0x10E41E01;

    // Also in the header: FRL_FPS, VSYNCMODE, OGL_THREAD_CONTROL, NGX_DLSS_SR_MODE, NGX_DLSS_RR_OVERRIDE_RENDER_PRESET_SELECTION, NGX_DLSS_RR_OVERRIDE.
    internal const uint FrameRateLimit = 0x10835002, VSync = 0x00A879CF, ThreadedOptimization = 0x20C1221E;
    internal const uint DlssMode = 0x10AFB768, RayPreset = 0x10E41DF7, RayOverride = 0x10E41E02;
    internal const uint VSyncApplication = 0x60925292, VSyncOff = 0x08416747, VSyncOn = 0x47814940;
    // Also in the header: VRR_MODE, VRRREQUESTSTATE, NGX_DLSS_FG_OVERRIDE_RENDER_PRESET_SELECTION, NGX_DLSS_FG_OVERRIDE.
    internal const uint GsyncMode = 0x1194F158, GsyncRequest = 0x1094F1F7, FramePreset = 0x10E41DF1, FrameOverride = 0x10E41E03;
    // VRRFEATUREINDICATOR (the global G-SYNC switch) and VRR_APP_OVERRIDE (0 allow; "fixed refresh" and the like forbid it).
    internal const uint GsyncFeature = 0x1094F157, GsyncAppOverride = 0x10A879CF;
    // Not in the header: "rBAR - Enable" from NVIDIA Profile Inspector, the one NVIDIA's own game profiles use.
    // Its Ultra Low Latency settings are left out: driver 616.64 refuses them (-160), elevated too.
    internal const uint ResizableBar = 0x000F00BA;

    internal static readonly NvidiaSetting[] Settings =
    [
        new(ShaderCacheSize, "NvidiaShaderCache", uint.MaxValue), // PS_SHADERDISKCACHE_MAX_SIZE_MAX
        new(PowerMode, "NvidiaPowerMode", 5, 1), // PREFERRED_PSTATE_OPTIMAL_POWER (the driver's default), or PREFER_MAX for who wants it
        new(PreRenderedFrames, "NvidiaPreRendered", 1),
        new(TextureQuality, "NvidiaTextureQuality", 0, 0x14), // QUALITY_ENHANCEMENTS_QUALITY (the driver's default), or HIGHPERFORMANCE
        new(AnisoSampleOptimization, "NvidiaAnisoOptimization", 1),
        new(GameFilters, "NvidiaGameFilters", 0),
        // Latest with the override on is what the NVIDIA App writes for "Recommended": the model follows the DLSS mode.
        new(DlssPreset, "NvidiaDlssPreset", DlssPresetLatest, 11, DlssOverride),
        new(DlssMode, "NvidiaDlssMode", 2, 0), // quality, or performance
        new(RayPreset, "NvidiaRayPreset", DlssPresetLatest, Switch: RayOverride),
        new(FramePreset, "NvidiaFramePreset", DlssPresetLatest, Switch: FrameOverride),
        new(FrameRateLimit, "NvidiaFrameLimit", 60), // SettingsFor raises it to suit the screen
        new(VSync, "NvidiaVsync", VSyncOff, VSyncOn),
        // Full screen only (the driver's default), or windowed too. NVIDIA's tools keep the two ids in step, and turning
        // G-SYNC off there also clears the global switch and sets the override, which the mode alone does not undo.
        new(GsyncMode, "NvidiaGsync", 1, 2, GsyncRequest, Mirrored: true, Also: [(GsyncFeature, 1), (GsyncAppOverride, 0)]),
        new(ThreadedOptimization, "NvidiaThreaded", 1, 2), // OGL_THREAD_CONTROL_ENABLE, or DISABLE
        new(ResizableBar, "NvidiaRebar", 0, 1, Unlisted: true) // forcing it on can hurt some games, so off is suggested
    ];

    /// <summary>The same list with the values suggested for this card and screen.</summary>
    internal static IEnumerable<NvidiaSetting> SettingsFor(string gpu, int refreshRate) => Settings.Select(setting => setting.Id switch
    {
        // NVIDIA notes that RTX 20 and 30 cards pay more for the newest models and may prefer preset K (11).
        DlssPreset when IsRtx20Or30(gpu) => setting with { Target = 11, Alternative = DlssPresetLatest },
        // Just under the refresh rate keeps a G-SYNC screen inside its range; 60 stays on offer for less heat and noise.
        FrameRateLimit when refreshRate > 63 => setting with { Target = (uint)Math.Min(refreshRate - 3, 1023), Alternative = 60 },
        _ => setting
    });

    private const int VerticalRefresh = 116; // VREFRESH

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr context);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr context, int index);

    /// <summary>The main screen's refresh rate in Hz; 0 or 1 when Windows does not say.</summary>
    internal static int ScreenRefreshRate()
    {
        var context = GetDC(IntPtr.Zero);
        if (context == IntPtr.Zero) return 0;
        try { return GetDeviceCaps(context, VerticalRefresh); }
        finally { _ = ReleaseDC(IntPtr.Zero, context); }
    }

    // Turing and Ampere, desktop, laptop and workstation names. "RTX 2000 Ada" is newer and must not match.
    internal static bool IsRtx20Or30(string gpu) =>
        Regex.IsMatch(gpu, @"\bRTX (20|30)[5-9]0|\bRTX A\d|\bQuadro RTX\b|\bTITAN RTX\b", RegexOptions.IgnoreCase);

    private readonly Lock _lock = new();

    internal static bool HasNvidiaGpu() => DeviceTree.PresentIds().Any(id => id.StartsWith(@"PCI\VEN_10DE&", StringComparison.OrdinalIgnoreCase));

    private Dictionary<uint, NvidiaSettingBackup> LoadBackups() => JsonStore.Load<Dictionary<uint, NvidiaSettingBackup>>(backupPath);

    public string Title => L.Get("Devices:NvidiaTitle");
    public string Description => L.Get("Devices:NvidiaDescription");
    public string? Detail => null;

    public (IReadOnlyList<IDriverSettingState> States, string? Problem) Scan()
    {
        try { return Read() is { } states ? (states, null) : ([], L.Get("Devices:NvidiaUnavailable")); }
        catch (NvidiaDrsException ex) { return ([], L.Format("Devices:NvidiaError", ex.Message)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ([], ex.Message); } // the saved values cannot be read
    }

    /// <summary>The current values, or null when there is no NVIDIA driver to ask.</summary>
    public IReadOnlyList<NvidiaSettingState>? Read()
    {
        lock (_lock)
        {
            using var session = driver.Open();
            return session is null ? null : Read(session, LoadBackups());
        }
    }

    private List<NvidiaSettingState> Read(INvidiaDrsSession session, Dictionary<uint, NvidiaSettingBackup> backups) => SettingsFor(session.GpuName, (refreshRate ?? ScreenRefreshRate)()).Select(setting =>
    {
        try
        {
            if (setting.Unlisted || session.Supports(setting.Id) && (setting.Switch is not { } id || session.Supports(id)))
                return new NvidiaSettingState(setting, true, session.Read(setting.Id), backups.GetValueOrDefault(setting.Id))
                {
                    Switch = setting.Switch is { } other ? session.Read(other) : default,
                    Also = (setting.Also ?? []).ToDictionary(held => held.Id, held => session.Read(held.Id))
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
            if (state.Setting.Switch is { } id) session.Write(id, state.Setting.SwitchValue(target(state.Setting)));
            foreach (var other in state.Setting.Also ?? []) session.Write(other.Id, other.Value);
        },
        (session, state) => session.Read(state.Setting.Id).Value == target(state.Setting)
            && (state.Setting.Switch is not { } id || session.Read(id).Value == state.Setting.SwitchValue(target(state.Setting)))
            && (state.Setting.Also ?? []).All(other => session.Read(other.Id).Value == other.Value),
        (backups, state) =>
        {
            var old = backups.GetValueOrDefault(state.Setting.Id);
            static uint? User(DrsValue value) => value.IsUser ? value.Value : null;
            // Applied follows every write, so switching between our own two values never replaces the original one.
            var value = old is not null && state.Current.IsUser && state.Current.Value == old.Applied ? old.UserValue : User(state.Current);
            var switchValue = old is { WroteSwitch: true } && state.Switch.Value == state.Setting.SwitchValue(old.Applied) ? old.SwitchUserValue : User(state.Switch);
            var also = state.Setting.Also?.ToDictionary(other => other.Id, other =>
                old?.Also is { } saved && saved.TryGetValue(other.Id, out var first) && state.Also[other.Id].Value == other.Value ? first : User(state.Also[other.Id]));
            backups[state.Setting.Id] = new(value, target(state.Setting), state.Setting.Switch is not null, switchValue, also);
        }, keepBackup: true);

    /// <summary>Puts back the user's previous value, or lets the driver decide again when there was none.</summary>
    public string? Restore(IReadOnlyCollection<uint> ids) => Change(ids, state => state.CanRestore,
        (session, state) =>
        {
            PutBack(session, state.Setting.Id, state.Backup!.UserValue);
            if (state.Backup.WroteSwitch && state.Setting.Switch is { } id) PutBack(session, id, state.Backup.SwitchUserValue);
            foreach (var (other, held) in state.Backup.Also ?? []) PutBack(session, other, held);
        },
        (session, state) => IsBack(session, state.Setting.Id, state.Backup!.UserValue)
            && (!state.Backup.WroteSwitch || state.Setting.Switch is not { } id || IsBack(session, id, state.Backup.SwitchUserValue))
            && (state.Backup.Also ?? []).All(other => IsBack(session, other.Key, other.Value)),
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
            string? writing = null; // the setting at hand, so a refusal can name it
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
                        foreach (var state in states)
                        {
                            writing = state.Name;
                            change(session, state);
                        }
                        writing = null;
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
                return ex.Status == NvidiaDrsException.InvalidUserPrivilege ? L.Get("Devices:NvidiaNeedsAdministrator") : L.Format("Devices:NvidiaError", writing is null ? ex.Message : $"{writing}: {ex.Message}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
        }
    }
}
