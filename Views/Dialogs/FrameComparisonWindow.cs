using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TweakHub.Localization;
using TweakHub.Models;
using TweakHub.Services;

namespace TweakHub.Views.Dialogs;

internal sealed class FrameComparisonWindow : WorkshopWindow
{
    private readonly string _path;
    private readonly string _fingerprint;
    private readonly TextBox _scene;
    private readonly TextBox _settings;
    private readonly TextBox _resolution;
    private readonly Button _beforeButton;
    private readonly Button _afterButton;
    private readonly Button _save;
    private FrameCapture[] _before = [];
    private FrameCapture[] _after = [];
    private string? _status;

    public FrameComparisonWindow(Window? owner, Playbook playbook) : base(owner, "Frames")
    {
        Title += $" · {playbook.Name}";
        _fingerprint = PlaybookService.Fingerprint(playbook);
        _path = Path.Combine(AppDataPath.UndoPath, "FrameComparisons", $"{_fingerprint}.json");
        Note("FrameHelp");
        _scene = Field("Scene");
        _settings = Field("FrameSettings");
        _resolution = Field("Resolution");
        var row = Row();
        _beforeButton = Button(row, "ImportBefore", async (_, _) => await ImportAsync(before: true));
        _afterButton = Button(row, "ImportAfter", async (_, _) => await ImportAsync(before: false));
        _save = Button(row, "Save", async (_, _) => await SaveAsync());
        Loaded += async (_, _) =>
        {
            Enable(false);
            FrameComparison? saved = null;
            try
            {
                saved = await Task.Run(() => File.Exists(_path)
                    ? JsonSerializer.Deserialize<FrameComparison>(File.ReadAllText(_path)) : null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _status = T("ReadFailed");
            }
            if (saved?.Fingerprint == _fingerprint)
            {
                _scene.Text = saved.Scene;
                _settings.Text = saved.Settings;
                _resolution.Text = saved.Resolution;
                _before = saved.Before ?? [];
                _after = saved.After ?? [];
            }
            Enable(true);
            Render();
        };
    }

    private TextBox Field(string key)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        Actions.Children.Add(row);
        var box = new TextBox { MaxLength = 200 };
        System.Windows.Automation.AutomationProperties.SetName(box, T(key));
        var label = new Label { Content = T(key), Width = 140, Target = box };
        DockPanel.SetDock(label, Dock.Left);
        row.Children.Add(label);
        row.Children.Add(box);
        return box;
    }

    private async Task ImportAsync(bool before)
    {
        var picker = new OpenFileDialog { Filter = "CapFrameX JSON (*.json)|*.json", Multiselect = true };
        if (picker.ShowDialog(this) != true) return;
        Enable(false);
        try
        {
            if (picker.FileNames.Length > 20) throw new InvalidDataException();
            var results = await Task.Run(() => picker.FileNames.Select(FrameCaptureService.Read).ToArray());
            if (before) _before = results;
            else _after = results;
            _status = null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            _status = T("CaptureInvalid");
        }
        finally { Enable(true); Render(); }
    }

    private async Task SaveAsync()
    {
        if (_scene.Text.Trim().Length == 0 || _settings.Text.Trim().Length == 0 || _resolution.Text.Trim().Length == 0
            || _before.Length == 0 && _after.Length == 0)
        {
            _status = T("FrameRequired");
            Render();
            return;
        }
        Enable(false);
        var comparison = new FrameComparison(_fingerprint, _scene.Text.Trim(), _settings.Text.Trim(), _resolution.Text.Trim(), _before, _after);
        try
        {
            await Task.Run(() => JsonStore.Save(_path, comparison));
            _status = T("Saved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status = T("SaveFailed");
        }
        finally { Enable(true); Render(); }
    }

    private void Enable(bool enabled) => _beforeButton.IsEnabled = _afterButton.IsEnabled = _save.IsEnabled = enabled;

    private void Render()
    {
        var lines = new List<string>();
        if (_status is not null) lines.Add(_status);
        Append("Before", _before);
        Append("After", _after);
        if (_before.Length > 0 && _after.Length > 0)
        {
            var captures = _before.Concat(_after).ToArray();
            var processes = captures.Select(c => c.Process).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var drivers = captures.Select(c => c.Driver).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var before = _before.SelectMany(c => c.Runs).ToArray();
            var after = _after.SelectMany(c => c.Runs).ToArray();
            if (processes.Length != 1 || string.IsNullOrWhiteSpace(processes[0])) lines.Add(T("DifferentProcess"));
            else
            {
                lines.Add(F("FrameDelta", after.Average(r => r.Fps) - before.Average(r => r.Fps),
                    after.Average(r => r.P95) - before.Average(r => r.P95), after.Average(r => r.P99) - before.Average(r => r.P99),
                    Low(FrameCaptureService.LowDelta(before, after, r => r.Low1), "+0.00;-0.00;0.00"),
                    Low(FrameCaptureService.LowDelta(before, after, r => r.Low01), "+0.00;-0.00;0.00")));
            }
            if (drivers.Length != 1 || string.IsNullOrWhiteSpace(drivers[0])) lines.Add(T("DifferentDriver"));
            if (before.Length < 3 || after.Length < 3) lines.Add(T("MoreRuns"));
            var shortest = before.Concat(after).Min(r => r.Seconds);
            var longest = before.Concat(after).Max(r => r.Seconds);
            if (longest > shortest * 1.15) lines.Add(T("DifferentDuration"));
        }
        Report.Text = string.Join("\n", lines);

        static string Low(double? fps, string format) =>
            fps is { } value ? $"{value.ToString(format, L.Culture)} FPS" : T("Unavailable");

        void Append(string key, FrameCapture[] captures)
        {
            lines.Add($"\n{T(key)}");
            if (captures.Length == 0) lines.Add(T("NoData"));
            foreach (var capture in captures)
            {
                lines.Add($"{capture.Name} · {capture.Process} · {capture.Driver}");
                lines.AddRange(capture.Runs.Select((run, i) => F("FrameRun", i + 1, run.Seconds, run.Frames,
                    run.Fps, run.Median, run.P95, run.P99, Low(run.Low1, "N2"), Low(run.Low01, "N2"))));
            }
        }
    }
}
