using System.IO;
using System.Text;
using TweakHub.Localization;

namespace TweakHub.Services;

/// <summary>One line of a preview.</summary>
/// <param name="From">The value now; null when the profile stores none.</param>
/// <param name="FromUser">False when <paramref name="From"/> is the driver's own value.</param>
/// <param name="To">The value afterwards; null when the driver decides again.</param>
internal sealed record NipChange(uint Id, string Name, DrsData? From, bool FromUser, DrsData? To);

internal sealed record NipPlan(IReadOnlyList<NipChange> Changes, int Unchanged, IReadOnlyList<NipSkipped> Skipped);

/// <param name="Error">Why nothing, or not everything, is as asked; null on success.</param>
/// <param name="Refused">Settings the driver would not take; the others were changed.</param>
internal sealed record NipResult(string? Error, IReadOnlyList<string> Refused);

/// <param name="Previous">The user's own value before the import, or null when there was none.</param>
internal sealed record NipBackup(string Name, DrsData? Previous, DrsData Applied);

/// <summary>Exports and imports the global driver profile as a Profile Inspector .nip file, with one level of undo.</summary>
internal sealed class NipProfileService(INvidiaDrs driver, string backupPath)
{
    public static NipProfileService Instance { get; } = new(new NvidiaDrs(), Path.Combine(AppDataPath.UndoPath, "nvidia-nip-import.json"));

    private readonly Lock _lock = new();

    public bool CanUndo => File.Exists(backupPath);

    /// <summary>Writes what the user has set in the global profile. Returns the number of settings, and a reason when it failed.</summary>
    public (int Count, string? Error) Export(string path)
    {
        var count = 0;
        var error = Guard(() =>
        {
            using var session = driver.Open();
            if (session is null) return L.Get("Devices:NvidiaUnavailable");
            var settings = session.Entries()
                .Where(entry => entry.IsUser && entry.Value is { } value && NipFile.CanHold(value.Text))
                .Select(entry => new NipSetting(entry.Id, entry.Name, entry.Value!))
                .OrderBy(setting => setting.Id).ToList();
            File.WriteAllText(path, NipFile.Write(session.BaseProfileName, settings), Encoding.Unicode);
            count = settings.Count;
            return null;
        });
        return (count, error);
    }

    /// <summary>What importing the file would change. Writes nothing.</summary>
    public (NipPlan? Plan, string? Error) Preview(string path)
    {
        NipPlan? plan = null;
        var error = Guard(() =>
        {
            using var session = driver.Open();
            if (session is null) return L.Get("Devices:NvidiaUnavailable");
            var content = NipFile.Load(path, session.BaseProfileName);
            var changes = new List<NipChange>();
            var skipped = content.Skipped.ToList();
            var unchanged = 0;
            foreach (var setting in content.Settings)
            {
                var now = session.Get(setting.Id);
                // A setting the driver cannot name is still fine when it is already stored: hidden ones are like that.
                if (now is null && !session.Supports(setting.Id)) skipped.Add(new(setting.Name, NipSkipReason.UnknownToDriver));
                else if (now is { IsUser: true, Value: null }) skipped.Add(new(setting.Name, NipSkipReason.CannotBackUp));
                else if (now?.Value is { } value && value.Type != setting.Value.Type) skipped.Add(new(setting.Name, NipSkipReason.TypeMismatch));
                else if (now is { IsUser: true } && now.Value == setting.Value) unchanged++;
                else changes.Add(new(setting.Id, now?.Name is { Length: > 0 } name ? name : setting.Name, now?.Value, now?.IsUser == true, setting.Value));
            }
            plan = new(changes, unchanged, skipped);
            return null;
        });
        return (plan, error);
    }

    /// <summary>Applies a preview. The values to undo it with are on disk before the driver changes.</summary>
    public NipResult Import(NipPlan plan)
    {
        var refused = new List<string>();
        var error = Guard(() =>
        {
            if (plan.Changes.Count == 0) return null;
            var older = CanUndo ? File.ReadAllBytes(backupPath) : null;
            var backups = new Dictionary<uint, NipBackup>();
            var saved = false;
            try
            {
                using var session = driver.Open();
                if (session is null) return L.Get("Devices:NvidiaUnavailable");
                foreach (var change in plan.Changes)
                {
                    // Read again: the value may have changed since the preview.
                    var now = session.Get(change.Id);
                    if (now is { IsUser: true, Value: null }) refused.Add(change.Name);
                    else backups[change.Id] = new(change.Name, now is { IsUser: true } ? now.Value : null, change.To!);
                }
                JsonStore.Save(backupPath, backups);
                foreach (var (id, backup) in backups.ToList())
                {
                    if (TryChange(() => session.Write(id, backup.Applied))) continue;
                    refused.Add(backup.Name);
                    backups.Remove(id);
                }
                if (backups.Count > 0)
                {
                    session.Save();
                    saved = true;
                    JsonStore.Save(backupPath, backups);
                }
            }
            finally
            {
                // The driver stored nothing, so the undo of the import before this one stays.
                if (!saved)
                {
                    if (older is not null) File.WriteAllBytes(backupPath, older);
                    else if (File.Exists(backupPath)) File.Delete(backupPath);
                }
            }
            if (!saved) return null;
            // A new session reads what the driver really stored.
            using var check = driver.Open();
            return check is not null && backups.All(pair => check.Get(pair.Key) is { IsUser: true } now && now.Value == pair.Value.Applied)
                ? null : L.Get("Devices:NvidiaVerifyFailed");
        });
        return new(error, refused);
    }

    /// <summary>What <see cref="Undo"/> would change.</summary>
    public (NipPlan? Plan, string? Error) PreviewUndo()
    {
        NipPlan? plan = null;
        var error = Guard(() =>
        {
            var backups = LoadBackups();
            if (backups.Count == 0) return L.Get("Tweaks:NoBackupAvailable");
            using var session = driver.Open();
            if (session is null) return L.Get("Devices:NvidiaUnavailable");
            plan = new(backups.Select(pair =>
            {
                var now = session.Get(pair.Key);
                return new NipChange(pair.Key, pair.Value.Name, now?.Value, now?.IsUser == true, pair.Value.Previous);
            }).ToList(), 0, []);
            return null;
        });
        return (plan, error);
    }

    /// <summary>Puts every setting of the last import back, removing those the user had not set.</summary>
    public NipResult Undo()
    {
        var refused = new List<string>();
        var error = Guard(() =>
        {
            var backups = LoadBackups();
            if (backups.Count == 0) return L.Get("Tweaks:NoBackupAvailable");
            var done = new Dictionary<uint, NipBackup>();
            using (var session = driver.Open())
            {
                if (session is null) return L.Get("Devices:NvidiaUnavailable");
                foreach (var (id, backup) in backups)
                {
                    if (TryChange(() =>
                    {
                        if (backup.Previous is { } value) session.Write(id, value);
                        else session.Delete(id);
                    })) done.Add(id, backup);
                    else refused.Add(backup.Name);
                }
                if (done.Count == 0) return null;
                session.Save();
            }
            using var check = driver.Open();
            if (check is null || !done.All(pair => check.Get(pair.Key) is var now && (pair.Value.Previous is { } value
                    ? now is { IsUser: true } && now.Value == value
                    : now is not { IsUser: true }))) return L.Get("Devices:NvidiaVerifyFailed");
            foreach (var id in done.Keys) backups.Remove(id);
            if (backups.Count == 0) File.Delete(backupPath);
            else JsonStore.Save(backupPath, backups);
            return null;
        });
        return new(error, refused);
    }

    private Dictionary<uint, NipBackup> LoadBackups() => JsonStore.Load<Dictionary<uint, NipBackup>>(backupPath);

    /// <summary>One setting the driver refuses must not block the rest; a missing right blocks all of them.</summary>
    private static bool TryChange(Action change)
    {
        try
        {
            change();
            return true;
        }
        catch (NvidiaDrsException ex) when (ex.Status != NvidiaDrsException.InvalidUserPrivilege) { return false; }
    }

    private string? Guard(Func<string?> action)
    {
        lock (_lock)
        {
            try { return action(); }
            catch (NvidiaDrsException ex)
            {
                return ex.Status == NvidiaDrsException.InvalidUserPrivilege ? L.Get("Devices:NvidiaNeedsAdministrator") : L.Format("Devices:NvidiaError", ex.Message);
            }
            catch (InvalidDataException ex) { return L.Format("Devices:NipInvalidFile", ex.Message); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
        }
    }
}
