using System.IO;
using System.Text.Json;
using System.Windows;
using TweakHub.Services;

namespace TweakHub.Views.Dialogs;

internal sealed class StartupComparisonWindow : WorkshopWindow
{
    private readonly bool _elevated;
    private readonly CancellationTokenSource _stop = new();

    public StartupComparisonWindow(Window? owner, bool elevated) : base(owner, "StartupComparison")
    {
        _elevated = elevated;
        Note("StartupHelp");
        var row = Row();
        Button(row, "StartupScanCompare", async (_, _) => await ScanAsync(save: false));
        Button(row, "StartupBaseline", async (_, _) => await ScanAsync(save: true));
        Report.Text = T("StartupStart");
        Closed += (_, _) => _stop.Cancel();
    }

    private async Task ScanAsync(bool save)
    {
        Actions.IsEnabled = false;
        try
        {
            if (save && !await AppDialog.ConfirmAsync(this, T("StartupBaseline"), T("StartupConfirm"))) return;
            Report.Text = T("Reading");
            var snapshot = StartupSnapshotService.Capture(await SystemTriageService.Instance.CollectAsync(
                _elevated, startupOnly: true, cancellationToken: _stop.Token));
            _stop.Token.ThrowIfCancellationRequested();
            if (save)
            {
                await Task.Run(() => StartupSnapshotService.Save(snapshot), _stop.Token);
                Report.Text = F("StartupSaved", snapshot.Time.LocalDateTime, snapshot.Entries.Length);
                return;
            }
            var baseline = await Task.Run(() => StartupSnapshotService.Load(snapshot.Elevated), _stop.Token);
            if (baseline is null) { Report.Text = T("NoBaseline"); return; }
            var changes = StartupSnapshotService.Compare(baseline, snapshot);
            Report.Text = F("StartupSummary", baseline.Time.LocalDateTime, snapshot.Time.LocalDateTime, changes.Length);
            foreach (var change in changes)
            {
                var source = (change.After ?? change.Before)!;
                Report.AppendText($"\n\n{T(change.Kind)} · {source.Kind} · {source.Name}\n{source.Location}");
                if (change.Before is { } before) Append("Before", before);
                if (change.After is { } after) Append("After", after);
            }

            void Append(string key, StartupSnapshotEntry entry) => Report.AppendText(
                $"\n{T(key)} · {T(entry.Enabled ? "Enabled" : "Disabled")} · {entry.User} · {entry.Trigger}\n{entry.Command}\n{entry.Path}");
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            Report.Text = T(save ? "SaveFailed" : "ReadFailed");
        }
        finally { Actions.IsEnabled = true; }
    }
}
