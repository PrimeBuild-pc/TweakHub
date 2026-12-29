using System.IO;
using TweakHub.Localization;

namespace TweakHub.Services;

public enum SaverMatch { Exact, AtLeast, BetweenOneAnd }

/// <summary>One on-battery (DC) value of the active power plan. Plugged-in behaviour is never touched.</summary>
public sealed record BatterySaver(string Id, Guid Subgroup, Guid Setting, uint Value, SaverMatch Match = SaverMatch.Exact, bool NeedsHibernation = false)
{
    public string Name => L.Get($"Battery:Saver_{Id}");
    public string Description => L.Get($"Battery:Saver_{Id}_Text");

    // A stricter value chosen by the user or the manufacturer already does the job: do not weaken it.
    public bool IsMet(uint dc) => Match switch
    {
        SaverMatch.AtLeast => dc >= Value,
        SaverMatch.BetweenOneAnd => dc >= 1 && dc <= Value,
        _ => dc == Value
    };
}

public sealed record BatterySaverState(BatterySaver Saver, bool Active, bool HasBackup, bool Available, bool Blocked);

/// <summary>Power settings that Windows hides or scatters, applied to battery use only, with the original value kept for undo.</summary>
public sealed class BatterySaverService
{
    private static readonly Guid Sleep = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");

    public static IReadOnlyList<BatterySaver> Savers { get; } =
    [
        new("cpu_boost", new("54533251-82be-4824-96c1-47b60b740d00"), new("be337238-0d82-4146-a960-4f3749d470c7"), 0),
        new("cooling", new("54533251-82be-4824-96c1-47b60b740d00"), new("94d3a615-a899-4ac5-ae2b-e4d8f634367f"), 0),
        new("energy_saver", new("de830923-a562-41af-a086-e3a2c6bad2da"), new("e69653ca-cf7f-4f05-aa73-cb833fa90ad4"), 50, SaverMatch.AtLeast),
        new("pcie", new("501a4d13-42af-4429-9fd1-a8218c268e20"), new("ee12f906-d277-404b-b6da-e5fa1a576df5"), 2),
        new("wifi", new("19cbb8fa-5279-450e-9fac-8a3d5fedd0c1"), new("12bbebe6-58d6-4636-95bb-3217ef867c1a"), 2, SaverMatch.AtLeast),
        new("usb", new("2a737441-1930-4402-8d77-b2bebba308a3"), new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226"), 1),
        new("standby_network", new("fea3413e-7e05-4911-9a71-700331f1c294"), new("f15576e8-98b7-4186-b944-eafa664402d9"), 0),
        new("wake_timers", Sleep, new("bd3b718a-0680-4d9d-8ab2-e1d2b4ac806d"), 0),
        new("hibernate_after", Sleep, new("9d7815a6-7ee4-497e-8888-515a05f02364"), 7200, SaverMatch.BetweenOneAnd, NeedsHibernation: true),
        new("lid", new("4f971e89-eebd-4455-a8de-9e59040e7347"), new("5ca83367-6e45-459f-a27b-476b1d01c936"), 2, NeedsHibernation: true)
    ];

    public static BatterySaverService Instance { get; } = new(AppDataPath.UndoPath);

    private readonly string _path;
    private readonly Func<Guid?> _active;
    private readonly Func<Guid, Guid, Guid, (uint Ac, uint Dc)?> _read;
    private readonly Func<Guid, PowerSettingValue, Task<bool>> _write;
    private readonly Func<bool> _hibernationOff;
    private readonly SemaphoreSlim _operation = new(1, 1);

    internal BatterySaverService(string dataPath, Func<Guid?>? active = null, Func<Guid, Guid, Guid, (uint Ac, uint Dc)?>? read = null,
        Func<Guid, PowerSettingValue, Task<bool>>? write = null, Func<bool>? hibernationOff = null)
    {
        _path = Path.Combine(dataPath, "battery-saver-backup.json");
        _active = active ?? PowerPlanService.ActiveScheme;
        _read = read ?? PowerPlanService.ReadValue;
        _write = write ?? WriteAsync;
        _hibernationOff = hibernationOff ?? (() => HibernationService.Instance.IsDisabled);
    }

    public sealed class Backup
    {
        public Guid Scheme { get; set; }
        public uint Dc { get; set; }
    }

    private Dictionary<string, Backup> Load() => JsonStore.Load<Dictionary<string, Backup>>(_path);

    public bool HasAnyBackup => Load().Count > 0;

    public IReadOnlyList<BatterySaverState> GetStates()
    {
        var backups = Load();
        var scheme = _active();
        var hibernationOff = _hibernationOff();
        return Savers.Select(saver =>
        {
            var value = scheme is { } id ? _read(id, saver.Subgroup, saver.Setting) : null;
            return new BatterySaverState(saver, value is { } current && saver.IsMet(current.Dc), backups.ContainsKey(saver.Id),
                value is not null, saver.NeedsHibernation && hibernationOff);
        }).ToList();
    }

    public async Task<bool> ApplyAsync(string id)
    {
        await _operation.WaitAsync();
        try
        {
            var saver = Savers.First(item => item.Id == id);
            if (_active() is not { } scheme || saver.NeedsHibernation && _hibernationOff()) return false;
            var backups = Load();
            // The backup belongs to one plan: when the user switched plans since, put that plan back first.
            if (backups.TryGetValue(id, out var previous) && previous.Scheme != scheme)
            {
                if (!await RestoreCoreAsync(saver)) return false;
                backups = Load();
            }
            if (_read(scheme, saver.Subgroup, saver.Setting) is not { } original) return false;
            if (saver.IsMet(original.Dc)) return true;
            if (backups.TryAdd(id, new Backup { Scheme = scheme, Dc = original.Dc })) JsonStore.Save(_path, backups);
            await _write(scheme, new(saver.Subgroup, saver.Setting, original.Ac, saver.Value));
            return _read(scheme, saver.Subgroup, saver.Setting)?.Dc == saver.Value;
        }
        finally { _operation.Release(); }
    }

    public async Task<bool> RestoreAsync(string id)
    {
        await _operation.WaitAsync();
        try { return await RestoreCoreAsync(Savers.First(item => item.Id == id)); }
        finally { _operation.Release(); }
    }

    public async Task<(int Restored, int Failed)> RestoreAllAsync()
    {
        var (restored, failed) = (0, 0);
        foreach (var saver in Savers.Where(saver => Load().ContainsKey(saver.Id)))
            if (await RestoreAsync(saver.Id)) restored++; else failed++;
        return (restored, failed);
    }

    private async Task<bool> RestoreCoreAsync(BatterySaver saver)
    {
        var backups = Load();
        if (!backups.TryGetValue(saver.Id, out var backup)) return false;
        // A plan deleted since took the changed value with it: there is nothing left to undo.
        if (_read(backup.Scheme, saver.Subgroup, saver.Setting) is { } current)
        {
            await _write(backup.Scheme, new(saver.Subgroup, saver.Setting, current.Ac, backup.Dc));
            if (_read(backup.Scheme, saver.Subgroup, saver.Setting)?.Dc != backup.Dc) return false;
        }
        backups.Remove(saver.Id);
        JsonStore.Save(_path, backups);
        return true;
    }

    private static async Task<bool> WriteAsync(Guid scheme, PowerSettingValue value)
    {
        var failed = await Task.Run(() => PowerPlanService.WriteValues(scheme, [value]));
        return failed.Count == 0 || (await PowerShellService.Instance.ExecuteScriptAsync(
            PowerPlanService.BuildElevatedWriteScript(scheme, failed), requireAdministrator: true)).Success;
    }
}
