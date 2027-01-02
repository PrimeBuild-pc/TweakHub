using System.Diagnostics;
using System.IO;

namespace TweakHub.Services;

/// <summary>The categories the user ticked or unticked, applied again by the next scan.</summary>
internal static class CleanupSelection
{
    internal static string DefaultPath => Path.Combine(AppDataPath.BasePath, "cleanup-selection.json");

    /// <summary>
    /// Only whole-category rows of rebuildable data are remembered. The Review group holds the user's own
    /// files and the Recycle Bin: those are chosen again every time.
    /// </summary>
    internal static bool Remembers(CleanupItem item) =>
        !item.PickEntries && item.Group != CleanupGroup.Review && item.Clean is not null;

    internal static bool Initial(CleanupItem item, IReadOnlyDictionary<string, bool> saved) =>
        Remembers(item) && saved.TryGetValue(item.Id, out var chosen)
            // A row with a warning (restart pending, files in use) is never ticked by an old choice.
            ? chosen && (item.Preselected || item.Note is null)
            : !item.PickEntries && item.Preselected && item.Clean is not null;

    internal static Dictionary<string, bool> Load(string path) =>
        new(JsonStore.Load<Dictionary<string, bool>>(path), StringComparer.Ordinal);

    /// <summary>A choice that cannot be written only means the defaults come back next time.</summary>
    internal static void Save(string path, IReadOnlyDictionary<string, bool> saved)
    {
        try { JsonStore.Save(path, saved); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
    }
}
