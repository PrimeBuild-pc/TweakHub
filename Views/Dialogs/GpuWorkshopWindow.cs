using System.Windows;
using System.Windows.Controls;
using TweakHub.Services;

namespace TweakHub.Views.Dialogs;

internal sealed class GpuWorkshopWindow : WorkshopWindow
{
    private readonly CancellationTokenSource _window = new();
    private CancellationTokenSource? _session;
    private readonly ComboBox _gpus;
    private readonly Button _start;
    private readonly Button _stop;
    private readonly Button _refresh;

    public GpuWorkshopWindow(Window? owner) : base(owner, "GpuSession")
    {
        Note("GpuHelp");
        var row = Row();
        _gpus = Choice(row, "GpuSession", Array.Empty<SessionGpu>());
        _start = Button(row, "Start", async (_, _) => await SampleAsync());
        _stop = Button(row, "Stop", (_, _) => _session?.Cancel());
        _refresh = Button(row, "Refresh", async (_, _) => await LoadAsync());
        _start.IsEnabled = _stop.IsEnabled = false;
        Loaded += async (_, _) => await LoadAsync();
        Closed += (_, _) => _window.Cancel();
    }

    private async Task LoadAsync()
    {
        _refresh.IsEnabled = _start.IsEnabled = false;
        Report.Text = T("Reading");
        try
        {
            var gpus = await GpuSessionService.ListAsync(_window.Token);
            _gpus.ItemsSource = gpus;
            _gpus.SelectedIndex = 0;
            Report.Text = T(gpus.Length == 0 ? "NoGpuSensors" : "GpuReady");
            _start.IsEnabled = gpus.Length > 0;
        }
        catch (OperationCanceledException) when (_window.IsCancellationRequested) { }
        catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException)
        {
            Report.Text = T("ReadFailed");
        }
        finally { _refresh.IsEnabled = true; }
    }

    private async Task SampleAsync()
    {
        if (_gpus.SelectedItem is not SessionGpu gpu) return;
        _gpus.IsEnabled = _start.IsEnabled = _refresh.IsEnabled = false;
        _stop.IsEnabled = true;
        using var session = CancellationTokenSource.CreateLinkedTokenSource(_window.Token);
        _session = session;
        Report.Text = gpu + "\n" + T("Sampling");
        var samples = new List<GpuSample?>();
        // Progress callbacks run on the dispatcher. Keep the final render behind the posted samples.
        var progress = new Progress<GpuSample?>(samples.Add);
        try
        {
            await GpuSessionService.SampleAsync(gpu, progress, session.Token);
            await Dispatcher.InvokeAsync(() => Render(T("GpuDone")), System.Windows.Threading.DispatcherPriority.Background);
        }
        catch (OperationCanceledException)
        {
            if (!_window.IsCancellationRequested)
                await Dispatcher.InvokeAsync(() => Render(T("Stopped")), System.Windows.Threading.DispatcherPriority.Background);
        }
        finally
        {
            _session = null;
            _gpus.IsEnabled = _start.IsEnabled = _refresh.IsEnabled = true;
            _stop.IsEnabled = false;
        }
        void Render(string status)
        {
            var rows = samples.OfType<GpuSample>().ToArray();
            var lines = new List<string> { gpu.ToString(), status, F("GpuSamples", rows.Length, samples.Count),
                T(gpu.Provider == "NVIDIA" ? "GpuNvidia" : "GpuAmd") };
            if (rows.Length == 0) lines.Add(T("NoData"));
            else
            {
                var peak = rows.Max(s => s.Temp);
                lines.Add(F("GpuPeak", Show(peak, " °C")));
                lines.AddRange(rows.Select(s => F("GpuSample", s.Time.LocalDateTime, Show(s.Load, "%"), Show(s.Temp, " °C"),
                    Show(s.Clock, " MHz"), Show(s.Gen), Show(s.Width), Show(s.MaxGen), Show(s.MaxWidth), Reasons(s.Reasons))));
            }
            Report.Text = string.Join("\n", lines);
        }
    }

    private static string Show(int? number, string unit = "") => number is { } value ? $"{value}{unit}" : T("Unavailable");
    private static string Reasons(uint? flags)
    {
        if (flags is null) return T("Unavailable");
        if (flags == 0) return T("GpuNoLimit");
        (uint Bit, string Key)[] reasons =
        [
            (1, "GpuIdle"), (2, "GpuAppClock"), (4, "GpuPower"), (8, "GpuSlowdown"), (16, "GpuSync"),
            (32, "GpuThermal"), (64, "GpuThermal"), (128, "GpuPowerBrake"), (256, "GpuDisplayClock")
        ];
        var active = reasons.Where(r => (flags & r.Bit) != 0).Select(r => T(r.Key)).Distinct().ToList();
        if ((flags & ~511u) != 0) active.Add($"0x{flags & ~511u:X}");
        return string.Join(", ", active);
    }
}
