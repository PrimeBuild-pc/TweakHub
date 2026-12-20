using System.IO;
using System.Text.Json;

namespace TweakHub.Services;

internal sealed record StartupSnapshot(DateTimeOffset Time, bool Elevated, StartupSnapshotEntry[] Entries);
internal sealed record StartupSnapshotEntry(string Kind, string Location, string Name, string Command, string Path,
    string User, string Trigger, bool Enabled, bool Delayed, string TaskDefinition)
{
    internal string Identity => $"{Kind}\0{Location}\0{Name}";
}

internal sealed record StartupDifference(string Kind, StartupSnapshotEntry? Before, StartupSnapshotEntry? After);

internal static class StartupSnapshotService
{
    private static string PathName(bool elevated) => Path.Combine(AppDataPath.UndoPath,
        elevated ? "startup-baseline-elevated.json" : "startup-baseline.json");

    internal static StartupSnapshot Capture(SystemTriage inventory) => new(DateTimeOffset.Now, inventory.Elevated,
        inventory.Startup.Select(e => new StartupSnapshotEntry(e.Kind, e.Location, e.Name, e.Command, e.Path, e.User,
            e.Trigger, e.Enabled, e.Delayed, e.TaskDefinition)).ToArray());

    internal static StartupSnapshot? Load(bool elevated)
    {
        try
        {
            using var stream = File.OpenRead(PathName(elevated));
            var snapshot = JsonSerializer.Deserialize<StartupSnapshot>(stream);
            return snapshot?.Elevated == elevated && snapshot.Entries is not null ? snapshot : throw new JsonException();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    internal static void Save(StartupSnapshot baseline) => JsonStore.Save(PathName(baseline.Elevated), baseline);

    internal static StartupDifference[] Compare(StartupSnapshot baseline, StartupSnapshot current)
    {
        if (baseline.Elevated != current.Elevated) throw new ArgumentException("Snapshot coverage differs.");
        var previous = Index(baseline);
        var now = Index(current);
        var difference = new List<StartupDifference>();
        foreach (var key in previous.Keys.Union(now.Keys, StringComparer.OrdinalIgnoreCase))
        {
            previous.TryGetValue(key, out var a);
            now.TryGetValue(key, out var b);
            a ??= [];
            b ??= [];
            var removed = a.Except(b).ToArray();
            var added = b.Except(a).ToArray();
            if (removed.Length == 1 && added.Length == 1)
                difference.Add(new("StartupChanged", removed[0], added[0]));
            else
            {
                difference.AddRange(removed.Select(entry => new StartupDifference("StartupRemoved", entry, null)));
                difference.AddRange(added.Select(entry => new StartupDifference("StartupAdded", null, entry)));
            }
        }
        return difference.OrderBy(change => change.Kind).ThenBy(change => (change.After ?? change.Before)!.Name,
            StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static Dictionary<string, StartupSnapshotEntry[]> Index(StartupSnapshot snapshot) =>
        snapshot.Entries.GroupBy(entry => entry.Identity, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
}
