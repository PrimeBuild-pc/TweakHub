using System.IO;
using System.Windows;
using System.Windows.Controls;
using TweakHub.Models;
using TweakHub.Services;
using static TweakHub.Services.RegistryService;

namespace TweakHub.Views.Dialogs;

internal sealed class WorkshopHistoryWindow : WorkshopWindow
{
    private sealed record Setting(RegistryValueChange Original, RegistryValueChange? Applied, RegistryValueChange Current, bool Expected);
    private sealed record ManagedTweak(PerformanceTweak Tweak, Setting[] Settings, bool IsRestorable)
    {
        public override string ToString() => Tweak.Name;
    }

    private readonly ComboBox _tweaks;
    private readonly Button _restore;
    private string _audit = "";

    public WorkshopHistoryWindow(Window? owner) : base(owner, "History")
    {
        Note("HistoryHelp");
        var row = Row();
        _tweaks = Choice(row, "HistoryTweak", Array.Empty<ManagedTweak>());
        _restore = Button(row, "Undo", async (_, _) => await RestoreAsync());
        _restore.IsEnabled = false;
        Button(row, "Refresh", async (_, _) => await RefreshAsync());
        _tweaks.SelectionChanged += (_, _) => Render();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        var selected = (_tweaks.SelectedItem as ManagedTweak)?.Tweak.Id;
        Actions.IsEnabled = false;
        try
        {
            var tweaks = TweakService.Instance.TweakCategories.SelectMany(c => c.Tweaks)
                .Where(t => t.Type == TweakType.Registry && t.Id is not ("disable_sysmain" or "disable_windows_search")).ToArray();
            var snapshots = await Task.Run(() => tweaks.Select(ReadTweak).OfType<ManagedTweak>().ToArray());
            try
            {
                var operations = await Task.Run(() => WorkshopDiagnostics.ReadOperations(DateTimeOffset.MinValue));
                _audit = string.Join("\n", operations.Select(o =>
                    $"{o.Time.LocalDateTime:g} · {o.Action} · {o.Target} {o.ValueName} · {T(o.Success ? "Succeeded" : "Failed")}" +
                    (string.IsNullOrWhiteSpace(o.Error) ? string.Empty : $"\n  {o.Error.Trim()}")));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _audit = T("OperationUnavailable"); }

            _tweaks.ItemsSource = snapshots;
            _tweaks.SelectedItem = snapshots.FirstOrDefault(x => x.Tweak.Id == selected) ?? snapshots.FirstOrDefault();
            Render();
        }
        finally { Actions.IsEnabled = true; }
    }

    private static ManagedTweak? ReadTweak(PerformanceTweak tweak)
    {
        var registry = Instance;
        var changes = tweak.Id == NvidiaMemoryTweak.Id ? NvidiaMemoryTweak.BackedUpChanges() :
            TweakService.GetCompositeRegistryChanges(tweak.Id);
        if (changes.Count == 0 && !string.IsNullOrEmpty(tweak.RegistryPath) && !string.IsNullOrEmpty(tweak.RegistryKey))
            changes = [new(tweak.RegistryPath, tweak.RegistryKey, tweak.EnabledValue)];
        var settings = new List<Setting>();
        try
        {
            foreach (var target in changes)
            {
                var original = registry.ReadOriginalValue(target.KeyPath, target.ValueName);
                if (original is null) continue;
                var current = registry.ReadValue(target.KeyPath, target.ValueName);
                var applied = registry.LastVerifiedWrite(target.KeyPath, target.ValueName);
                var expected = applied is not null && MatchesValue(applied, target)
                    && (MatchesValue(current, applied) || MatchesValue(current, original));
                settings.Add(new(original, applied, current, expected));
            }
            return settings.Count == 0 ? null : new(tweak, settings.ToArray(), settings.All(s => s.Expected)
                && TweakService.ConflictReason(tweak).Length == 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            return null;
        }
    }

    private void Render()
    {
        var item = _tweaks.SelectedItem as ManagedTweak;
        _restore.IsEnabled = item?.IsRestorable == true;
        var lines = new List<string>();
        if (item is not null)
        {
            lines.Add(F("HistoryState", T(item.IsRestorable ? "HistoryOwned" : "HistoryConflict"),
                T(item.Tweak.IsRestartPending ? "RestartPending" : item.Tweak.RequiresRestart ? "RestartRequired" : "NoRestart")));
            foreach (var s in item.Settings)
                lines.Add(F("HistorySetting", s.Original.KeyPath, s.Original.ValueName, Value(s.Original), Value(s.Applied), Value(s.Current)));
        }
        else lines.Add(T("NoManagedHistory"));
        lines.Add("\n" + T("OperationLimit"));
        lines.Add(_audit.Length == 0 ? T("NoData") : _audit);
        Report.Text = string.Join("\n", lines);
    }

    private async Task RestoreAsync()
    {
        if (_tweaks.SelectedItem is not ManagedTweak { IsRestorable: true } item) return;
        Actions.IsEnabled = false;
        try
        {
            if (!await AppDialog.ConfirmAsync(this, T("Undo"), F("ConfirmUndo", item.Tweak.Name))) return;
            var latest = await Task.Run(() => ReadTweak(item.Tweak));
            var error = latest?.IsRestorable == true
                ? await TweakService.Instance.ApplyTweakWithDetailsAsync(item.Tweak, false) : T("HistoryConflict");
            await RefreshAsync();
            Report.Text = (error is null ? T("Restored") : T("RestoreFailed") + "\n" + error) + "\n\n" + Report.Text;
        }
        finally { Actions.IsEnabled = true; }
    }

    private static string Value(RegistryValueChange? change) => change is null ? T("Unavailable") :
        change.Value is null ? T("Absent") : $"{change.Kind} · {change.Value switch
        {
            byte[] binary => Convert.ToHexString(binary),
            string[] strings => string.Join(" | ", strings),
            var data => data.ToString()
        }}";
}
