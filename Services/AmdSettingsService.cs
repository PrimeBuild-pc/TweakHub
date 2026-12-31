using System.Diagnostics;
using System.IO;
using System.Security;
using TweakHub.Localization;

namespace TweakHub.Services;

/// <summary>A global AMD driver setting, the value TweakHub suggests for it and a second one on its own button.</summary>
internal sealed record AmdSetting(AmdOption Option, int Target, int? Alternative = null);

/// <summary>Another setting the driver changed by itself: Anti-Lag and Chill, for example, exclude each other.</summary>
internal sealed record AmdSideEffect(int[] Before, int[] After);

internal sealed record AmdBackup(int[] Before, int[] Applied, Dictionary<AmdOption, AmdSideEffect> Others);

internal sealed record AmdSettingState(AmdSetting Setting, int[]? Raw, AmdBackup? Backup, bool NeedsSoftware = false) : IDriverSettingState
{
    private int Current => Raw is null ? 0 : AmdSettingsService.Value(Setting.Option, Raw);
    public uint Id => (uint)Setting.Option;
    public bool Supported => Raw is not null;
    public string Name => L.Get($"Devices:Amd{Setting.Option}Name");
    public string Explanation => L.Get($"Devices:Amd{Setting.Option}Explain");
    public string CurrentText => Supported ? L.Format("Devices:NvidiaNow", Text(Current)) : Unavailable;
    public string Unavailable => L.Get(NeedsSoftware ? "Devices:AmdNeedsSoftware" : "Devices:AmdUnsupported");
    public string TargetText => CanApply ? L.Format("Devices:NvidiaSuggested", Text(Setting.Target)) : L.Get("Devices:NvidiaAlreadySet");
    public string AlternativeText => Setting.Alternative is { } value ? L.Format("Devices:NvidiaUseValue", Text(value)) : string.Empty;
    public bool CanApply => Supported && Current != Setting.Target;
    public bool CanUseAlternative => Supported && Setting.Alternative is { } value && Current != value;
    public bool CanRestore => Supported && Backup is not null;
    public bool IsSelected { get; set; }
    public string ApplyChange => $"{Text(Current)} → {Text(Setting.Target)}";
    public string AlternativeChange => $"{Text(Current)} → {Text(Setting.Alternative ?? Setting.Target)}";
    public string RestoreChange => $"{Text(Current)} → {(Backup is null ? string.Empty : Text(AmdSettingsService.Value(Setting.Option, Backup.Before)))}";

    private string Text(int value) => (Setting.Option, value) switch
    {
        (AmdOption.Vsync, 1) => L.Get("Devices:AmdVsyncAppOff"),
        (AmdOption.Vsync, 2) => L.Get("Devices:AmdVsyncAppOn"),
        (AmdOption.Vsync, 3) => L.Get("Devices:AmdAlwaysOn"),
        (AmdOption.FrameLimit, > 0) => L.Format("Devices:NvidiaFps", value),
        (AmdOption.Tessellation, 0) or (AmdOption.ShaderCache, 1 or -1) => L.Get("Devices:AmdOptimized"),
        (AmdOption.Tessellation, -1) => L.Get("Devices:AmdAppSettings"),
        (AmdOption.Tessellation, > 1) => L.Format("Devices:AmdLimit", value),
        (AmdOption.Tessellation, 1) or (_, 0) => L.Get("Devices:NvidiaOff"), // T_LEVEL_OFF is 1
        (AmdOption.ShaderCache, 2) => L.Get("Devices:AmdAlwaysOn"),
        (_, 1) => L.Get("Devices:NvidiaOn"),
        _ => value.ToString(L.Culture)
    };
}

/// <summary>A small set of global AMD driver settings: read, apply with a backup, read back, restore.</summary>
/// <param name="settle">How long the driver gets to report a new value.</param>
internal sealed class AmdSettingsService(IAmdDriver driver, string backupPath, Func<int>? refreshRate = null, TimeSpan? settle = null, Func<bool>? softwareRunning = null) : IDriverSettings
{
    public static AmdSettingsService Instance { get; } = new(new AmdDriver(), Path.Combine(AppDataPath.UndoPath, "amd-driver-settings.json"));

    internal const int TessellationOverride = 2; // T_MODE_OVERRIDE_APP_SETTINGS

    // Smart Access Memory is left out: AMD marks its switch in ADLX as deprecated and points to the BIOS.
    internal static readonly AmdSetting[] Settings =
    [
        new(AmdOption.AntiLag, 1, 0),
        new(AmdOption.Chill, 0, 1),
        new(AmdOption.Boost, 0, 1),
        new(AmdOption.EnhancedSync, 0, 1),
        new(AmdOption.Vsync, 1, 0), // WFVR_OFF_UNLESS_APP_SPECIFIES, or WFVR_ALWAYS_OFF
        new(AmdOption.FrameLimit, 60), // SettingsFor raises it to suit the screen
        new(AmdOption.ShaderCache, 2, 1),
        new(AmdOption.Tessellation, 0, 16),
        new(AmdOption.Sharpening, 0, 1),
        new(AmdOption.SuperResolution, 0, 1),
        new(AmdOption.FluidMotion, 0, 1),
        new(AmdOption.Ulps, 1, 0)
    ];

    /// <summary>The driver offers Super Resolution and Fluid Motion Frames only while AMD Software runs (seen on an RX 6950 XT).</summary>
    private bool SoftwareMissing(AmdOption option) =>
        option is AmdOption.SuperResolution or AmdOption.FluidMotion && !(softwareRunning ?? IsAmdSoftwareRunning)();

    private static bool IsAmdSoftwareRunning() => Process.GetProcessesByName("RadeonSoftware").Length > 0;

    private readonly Lock _lock = new();
    private string? _gpuName;

    public string Title => L.Get("Devices:AmdTitle");
    public string Description => L.Get("Devices:AmdDescription");
    public string? Detail => _gpuName is { Length: > 0 } name ? L.Format("Devices:AmdCard", name) : null;

    internal static IEnumerable<AmdSetting> SettingsFor(int refreshRate, (int Min, int Max)? range) => Settings.Select(setting =>
    {
        if (setting.Option != AmdOption.FrameLimit) return setting;
        int Fit(int fps) => range is var (min, max) ? Math.Clamp(fps, min, Math.Max(min, max)) : fps;
        // Just under the refresh rate keeps a FreeSync screen inside its range; 60 stays on offer for less heat and noise.
        return refreshRate > 63 ? setting with { Target = Fit(refreshRate - 3), Alternative = Fit(60) } : setting with { Target = Fit(60) };
    });

    /// <summary>The one number that stands for a state on the page and in <see cref="AmdSetting"/>.</summary>
    internal static int Value(AmdOption option, int[] state) => option switch
    {
        AmdOption.FrameLimit => state[0] == 0 ? 0 : state[1],
        AmdOption.Tessellation => state[0] == TessellationOverride ? state[1] : -state[0], // 0 AMD optimized, -1 the game's own
        _ => state[0]
    };

    internal static int[] State(AmdOption option, int value, int[] current) => option switch
    {
        AmdOption.FrameLimit => value == 0 ? [0, current[1]] : [1, value],
        AmdOption.Tessellation => value > 0 ? [TessellationOverride, value] : [-value, current[1]],
        AmdOption.Ulps => [value, current[1] < 0 ? -1 : value],
        _ => [value]
    };

    private Dictionary<string, AmdBackup> LoadBackups() => JsonStore.Load<Dictionary<string, AmdBackup>>(backupPath);
    private static string Key(IAmdSession session, AmdOption option) => $"{session.GpuId}|{(uint)option}";

    /// <summary>Null when it cannot be read: one odd answer must not hide the other settings.</summary>
    private static int[]? TryRead(IAmdSession session, AmdOption option)
    {
        try { return session.Read(option); }
        catch (Exception ex) when (ex is AdlxException or IOException or UnauthorizedAccessException or SecurityException) { return null; }
    }

    private static Dictionary<AmdOption, int[]> Snapshot(IAmdSession session) => Settings
        .Select(setting => (setting.Option, State: TryRead(session, setting.Option)))
        .Where(item => item.State is not null).ToDictionary(item => item.Option, item => item.State!);

    private List<AmdSettingState> Read(IAmdSession session, Dictionary<string, AmdBackup> backups)
    {
        (int, int)? range = null;
        try { range = session.FrameLimitRange; }
        catch (AdlxException) { }
        return SettingsFor((refreshRate ?? NvidiaSettingsService.ScreenRefreshRate)(), range)
            .Select(setting => new AmdSettingState(setting, TryRead(session, setting.Option), backups.GetValueOrDefault(Key(session, setting.Option)),
                SoftwareMissing(setting.Option))).ToList();
    }

    public (IReadOnlyList<IDriverSettingState> States, string? Problem) Scan()
    {
        IReadOnlyList<IDriverSettingState> states = [];
        var problem = Guard(session =>
        {
            _gpuName = session.GpuName;
            states = Read(session, LoadBackups());
            return null;
        });
        return (states, problem);
    }

    public string? Apply(IReadOnlyCollection<uint> ids) => Apply(ids, state => state.CanApply, setting => setting.Target);
    public string? ApplyAlternative(uint id) => Apply([id], state => state.CanUseAlternative, setting => setting.Alternative!.Value);

    private string? Apply(IReadOnlyCollection<uint> ids, Func<AmdSettingState, bool> applies, Func<AmdSetting, int> target) => Guard(session =>
    {
        var chosen = Read(session, LoadBackups()).Where(state => ids.Contains(state.Id)).ToList();
        if (chosen.FirstOrDefault(state => !state.Supported) is { } missing) return missing.Unavailable;
        foreach (var state in chosen.Where(applies))
        {
            var option = state.Setting.Option;
            var value = target(state.Setting);
            // Read again: the change before this one may have switched this setting too.
            var before = Snapshot(session);
            if (!before.TryGetValue(option, out var current)) return L.Get("Devices:AmdUnsupported");
            if (Value(option, current) == value) continue;

            var backups = LoadBackups();
            var key = Key(session, option);
            var old = backups.GetValueOrDefault(key);
            var wanted = State(option, value, current);
            // Switching between our own two values never replaces the original one.
            var ours = old is not null && Value(option, current) == Value(option, old.Applied);
            var backup = new AmdBackup(ours ? old!.Before : current, wanted, ours ? old!.Others : []);
            // On disk before the driver changes: a crash in between must not lose the old value.
            backups[key] = backup;
            JsonStore.Save(backupPath, backups);
            try { session.Write(option, wanted); }
            catch (Exception ex) when (TryRead(session, option) is { } now && Value(option, now) == Value(option, current))
            {
                // Nothing changed, so there is nothing new to restore.
                if (old is null) backups.Remove(key);
                else backups[key] = old;
                JsonStore.Save(backupPath, backups);
                if (ex is AdlxException && SoftwareMissing(option)) return $"{state.Name}: {L.Get("Devices:AmdNeedsSoftware")}";
                throw;
            }
            var kept = Settles(() => TryRead(session, option) is { } now && Value(option, now) == value);
            foreach (var (other, after) in Snapshot(session))
            {
                if (other == option || !before.TryGetValue(other, out var was) || Value(other, was) == Value(other, after)) continue;
                backup.Others[other] = new(backup.Others.TryGetValue(other, out var known) ? known.Before : was, after);
            }
            JsonStore.Save(backupPath, backups);
            if (!kept) return $"{state.Name}: {L.Get("Devices:NvidiaVerifyFailed")}";
        }
        return null;
    });

    public string? Restore(IReadOnlyCollection<uint> ids) => Guard(session =>
    {
        var chosen = Read(session, LoadBackups()).Where(state => ids.Contains(state.Id)).ToList();
        if (chosen.Any(state => state.Backup is null)) return L.Get("Tweaks:NoBackupAvailable");
        if (chosen.FirstOrDefault(state => !state.Supported) is { } missing) return missing.Unavailable;
        foreach (var state in chosen)
        {
            var option = state.Setting.Option;
            var expected = new Dictionary<AmdOption, int> { [option] = Value(option, state.Backup!.Before) };
            try { session.Write(option, state.Backup.Before); }
            catch (AdlxException) when (SoftwareMissing(option)) { return $"{state.Name}: {L.Get("Devices:AmdNeedsSoftware")}"; }
            foreach (var (other, effect) in state.Backup.Others)
            {
                // What the user has changed since then stays.
                if (TryRead(session, other) is not { } now) continue;
                if (Value(other, now) == Value(other, effect.After)) session.Write(other, effect.Before);
                else if (Value(other, now) != Value(other, effect.Before)) continue;
                expected[other] = Value(other, effect.Before);
            }
            if (!Settles(() => expected.All(pair => TryRead(session, pair.Key) is { } now && Value(pair.Key, now) == pair.Value)))
                return $"{state.Name}: {L.Get("Devices:NvidiaVerifyFailed")}";
            var backups = LoadBackups();
            backups.Remove(Key(session, option));
            JsonStore.Save(backupPath, backups);
        }
        return null;
    });

    private bool Settles(Func<bool> done)
    {
        var end = Environment.TickCount64 + (long)(settle ?? TimeSpan.FromSeconds(2)).TotalMilliseconds;
        while (!done())
        {
            if (Environment.TickCount64 >= end) return false;
            Thread.Sleep(100);
        }
        return true;
    }

    private string? Guard(Func<IAmdSession, string?> action)
    {
        lock (_lock)
        {
            try
            {
                using var session = driver.Open();
                return session is null ? L.Get("Devices:AmdUnavailable") : action(session);
            }
            catch (AdlxException ex) { return L.Format("Devices:AmdError", ex.Message); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException) { return L.Get("Devices:AmdNeedsAdministrator"); }
            catch (IOException ex) { return ex.Message; }
        }
    }
}
