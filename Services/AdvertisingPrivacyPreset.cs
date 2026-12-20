using TweakHub.Models;

namespace TweakHub.Services;

internal static class AdvertisingPrivacyPreset
{
    private static readonly string[] TweakIds =
        ["disable_advertising_id", "disable_tailored_experiences", "disable_consumer_content"];

    internal sealed record Row(PerformanceTweak Tweak, bool MachineWide, bool Available,
        int Total, IReadOnlyList<RegistryValueChange> Pending);

    internal static IReadOnlyList<Row> Preview(IEnumerable<PerformanceTweak> catalogue,
        Func<PerformanceTweak, bool> canEnable, Func<RegistryValueChange, bool> matches)
    {
        var tweaks = catalogue.ToDictionary(tweak => tweak.Id);
        var rows = new List<Row>();
        foreach (var id in TweakIds)
        {
            var tweak = tweaks[id];
            var available = canEnable(tweak);
            var changes = TweakService.GetCompositeRegistryChanges(id);
            if (changes.Count == 0)
                changes = [new(tweak.RegistryPath, tweak.RegistryKey, tweak.EnabledValue)];

            foreach (var scope in changes.GroupBy(change =>
                         change.KeyPath.StartsWith("HKEY_LOCAL_MACHINE\\", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(group => group.Key))
            {
                rows.Add(new(tweak, scope.Key, available, scope.Count(),
                    available ? scope.Where(change => !matches(change)).ToArray() : []));
            }
        }
        return rows;
    }

    internal static async Task<bool> ApplyAsync(IReadOnlyList<Row> preview, RegistryService registry)
    {
        var rows = preview.Where(row => row.Pending.Count > 0).ToArray();
        var changes = rows.SelectMany(row => row.Pending).ToArray();
        if (changes.Length == 0) return true;
        if (!await registry.ApplyValuesWithBackupAsync(changes)) return false;

        foreach (var id in rows.Select(row => row.Tweak.Id).Distinct())
            TweakService.MarkApplied(id, applied: true);
        return true;
    }
}
