using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

public partial class UsbInputView : UserControl
{
    private sealed record Hop(string Label, string Detail, bool IsHub, Visibility ArrowVisibility);

    private sealed record InputItem(UsbInputChain Chain, InterruptDevice? Controller)
    {
        public string Icon => Chain.Kind switch { InputKind.Mouse => "", InputKind.Keyboard => "", _ => "" };
        public bool SuspendAllowed => Chain.UsbDevice is { } usb && UsbService.IsDeviceSuspendAllowed(usb.Id);
        public bool HasBackup => Chain.UsbDevice is { } usb && UsbService.HasDeviceSuspendBackup(usb.Id);
        public string ControllerModeText => Controller is null ? L.Get("Devices:ControllerUnknown")
            : L.Format("Devices:ControllerMode", Controller.ModeText);
        public string SuspendText => !Chain.IsUsb ? string.Empty
            : L.Get(SuspendAllowed ? "Devices:DeviceSuspendOn" : "Devices:DeviceSuspendOff");
        public string SuspendActionText => L.Get(HasBackup && !SuspendAllowed ? "Devices:RestoreOriginal" : "Devices:DeviceSuspendDisable");
        public Visibility SuspendActionVisibility => Chain.IsUsb && (SuspendAllowed || HasBackup) ? Visibility.Visible : Visibility.Collapsed;

        // Device on the left, CPU on the right: the path an input report travels.
        public IReadOnlyList<Hop> Hops
        {
            get
            {
                var nodes = Chain.Path.Where(device => device == Chain.UsbDevice || UsbService.IsHub(device) || device == Chain.Controller)
                    .Select(device => new Hop(
                        device == Chain.Controller ? L.Get("Devices:HopController") : device == Chain.UsbDevice ? Chain.Name : L.Get("Devices:HopHub"),
                        device.DisplayName, device != Chain.UsbDevice && device != Chain.Controller, Visibility.Visible))
                    .ToList();
                if (nodes.Count == 0) nodes.Add(new Hop(Chain.Name, Chain.Input.DisplayName, false, Visibility.Visible));
                nodes.Add(new Hop("CPU", L.Get("Devices:HopCpu"), false, Visibility.Collapsed));
                return nodes;
            }
        }
    }

    private sealed record ControllerResult(string Name, string Rate, string Detail, UIElement? Chart);

    public UsbInputView()
    {
        InitializeComponent();
        Unloaded += (_, _) => _controllerTest?.Cancel();
    }

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    public async Task ScanAsync()
    {
        ScanButton.IsEnabled = false;
        Loading.Show(L.Get("Devices:LoadingUsb"));
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
            var devicesTask = DeviceService.Instance.GetDevicesAsync();
            var interruptsTask = InterruptService.Instance.GetDevicesAsync();
            await Task.WhenAll(devicesTask, interruptsTask);
            var chains = UsbService.BuildChains(await devicesTask);
            var controllers = (await interruptsTask).ToDictionary(device => device.Id, StringComparer.OrdinalIgnoreCase);
            var items = chains.Select(chain => new InputItem(chain, chain.Controller is { } controller ? controllers.GetValueOrDefault(controller.Id) : null)).ToList();
            InputList.ItemsSource = items;
            NoInputText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            RefreshPlanSuspend();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException)
        {
            ErrorText.Text = L.Format("Devices:ScanFailed", ex.Message);
            ErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            Loading.Hide();
            ScanButton.IsEnabled = true;
        }
    }

    private void RefreshPlanSuspend()
    {
        var value = UsbService.GetPlanSuspend();
        PlanSuspendText.Text = L.Get(value switch { 1 => "Devices:PlanSuspendOn", 0 => "Devices:PlanSuspendOff", _ => "Devices:PlanSuspendUnknown" });
        PlanSuspendIcon.SetResourceReference(TextBlock.ForegroundProperty, value == 1 ? "WarningBrush" : value == 0 ? "SuccessBrush" : "IconBrush");
        PlanSuspendButton.IsEnabled = value == 1;
        PlanSuspendRestoreButton.IsEnabled = UsbService.HasPlanSuspendBackup;
    }

    private async void PlanSuspend_Click(object sender, RoutedEventArgs e)
    {
        PlanSuspendButton.IsEnabled = false;
        if (!await UsbService.DisablePlanSuspendAsync())
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:ApplyFailedTitle"), L.Get("Devices:ApplyFailedMessage"));
        RefreshPlanSuspend();
    }

    private async void PlanSuspendRestore_Click(object sender, RoutedEventArgs e)
    {
        PlanSuspendRestoreButton.IsEnabled = false;
        if (!await UsbService.RestorePlanSuspendAsync())
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:ApplyFailedTitle"), L.Get("Devices:ApplyFailedMessage"));
        RefreshPlanSuspend();
    }

    private async void DeviceSuspend_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: InputItem { Chain.UsbDevice: { } usb } item } button) return;
        button.IsEnabled = false;
        var success = item.HasBackup && !item.SuspendAllowed
            ? await UsbService.Instance.RestoreDeviceSuspendAsync(usb.Id)
            : await UsbService.Instance.DisableDeviceSuspendAsync(usb.Id);
        if (!success)
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:ApplyFailedTitle"), L.Get("Devices:ApplyFailedMessage"));
        else
            await AppDialog.ShowAsync(Window.GetWindow(this), item.Chain.Name, L.Get("Devices:ReconnectNote"));
        await ScanAsync();
    }

    // Raw input polling test

    private const int WmInput = 0x00FF;
    // RID_HEADER: only the header is read; RID_INPUT would need the whole RAWINPUT and fails on this buffer.
    private const int RidHeader = 0x10000005;
    private const int RimTypeMouse = 0;
    private static readonly TimeSpan TestLength = TimeSpan.FromSeconds(4);
    private readonly Dictionary<IntPtr, List<long>> _samples = [];
    private HwndSource? _source;
    private DispatcherTimer? _timer;

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public IntPtr Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint Type;
        public uint Size;
        public IntPtr Device;
        public IntPtr WParam;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, uint size);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr rawInput, uint command, out RawInputHeader data, ref uint size, uint headerSize);

    private void Polling_Click(object sender, RoutedEventArgs e)
    {
        if (_timer != null) return;
        if (PresentationSource.FromVisual(this) is not HwndSource source) return;
        _samples.Clear();
        _source = source;
        _source.AddHook(OnMessage);
        // Generic desktop page (1), mouse usage (2); messages arrive only while TweakHub has focus.
        RegisterRawInputDevices([new RawInputDevice { UsagePage = 1, Usage = 2, Target = source.Handle }], 1, (uint)Marshal.SizeOf<RawInputDevice>());
        PollingButton.IsEnabled = false;
        PollingStatus.Text = L.Get("Devices:PollingMove");
        PollingChart.Children.Clear();
        _timer = new DispatcherTimer { Interval = TestLength };
        _timer.Tick += (_, _) => StopPolling();
        _timer.Start();
    }

    private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmInput) return IntPtr.Zero;
        var timestamp = Stopwatch.GetTimestamp();
        var size = (uint)Marshal.SizeOf<RawInputHeader>();
        if (GetRawInputData(lParam, RidHeader, out var header, ref size, (uint)Marshal.SizeOf<RawInputHeader>()) != uint.MaxValue
            && header.Type == RimTypeMouse)
        {
            if (!_samples.TryGetValue(header.Device, out var list)) _samples[header.Device] = list = [];
            list.Add(timestamp);
        }
        return IntPtr.Zero;
    }

    private void StopPolling()
    {
        _timer?.Stop();
        _timer = null;
        // RIDEV_REMOVE (1) with no target stops raw mouse input for this process.
        RegisterRawInputDevices([new RawInputDevice { UsagePage = 1, Usage = 2, Flags = 1, Target = IntPtr.Zero }], 1, (uint)Marshal.SizeOf<RawInputDevice>());
        _source?.RemoveHook(OnMessage);
        _source = null;
        PollingButton.IsEnabled = true;

        // The device that sent the most reports is the one the user moved.
        var stamps = _samples.Values.OrderByDescending(list => list.Count).FirstOrDefault() ?? [];
        var intervals = stamps.Zip(stamps.Skip(1), (first, second) => (second - first) * 1000.0 / Stopwatch.Frequency).ToList();
        var (hz, histogram) = UsbService.AnalyzeIntervals(intervals);
        if (hz <= 0)
        {
            PollingValue.Text = "–";
            PollingStatus.Text = L.Get("Devices:PollingTooFew");
            return;
        }
        PollingValue.Text = Math.Round(hz).ToString("N0", L.Culture);
        PollingStatus.Text = L.Format("Devices:PollingResult", intervals.Count);
        foreach (var row in ChartRows(histogram)) PollingChart.Children.Add(row);
    }

    private static IEnumerable<UIElement> ChartRows(IReadOnlyList<int> histogram)
    {
        var max = Math.Max(1, histogram.Max());
        for (var index = 0; index < histogram.Count; index++)
        {
            if (histogram[index] == 0) continue;
            var label = index + 1 < UsbService.PollingBuckets.Length
                ? $"{UsbService.PollingBuckets[index]}–{UsbService.PollingBuckets[index + 1]} Hz"
                : $"{UsbService.PollingBuckets[index]}+ Hz";
            var share = histogram[index] * 100.0 / histogram.Sum();
            yield return SecurityCharts.Row(label, [new(histogram[index], "AccentBrush", $"{share:0.#}%")], max,
                $"{share:0}%", selected: false, onClick: null, labelWidth: 110, valueWidth: 44);
        }
    }

    // Controller report timing

    private static readonly TimeSpan ControllerTestLength = TimeSpan.FromSeconds(8);
    private CancellationTokenSource? _controllerTest;

    private async void ControllerTest_Click(object sender, RoutedEventArgs e)
    {
        if (_controllerTest != null) return;
        using var test = _controllerTest = new CancellationTokenSource();
        ControllerTestButton.IsEnabled = false;
        ControllerResults.ItemsSource = null;
        ControllerTestStatus.Text = L.Format("Devices:ControllerTestMove", ControllerTestLength.TotalSeconds);
        try
        {
            var controllers = await ControllerTimingService.MeasureAsync(ControllerTestLength, test.Token);
            ControllerResults.ItemsSource = controllers.Select(BuildResult).ToList();
            ControllerTestStatus.Text = controllers.Count == 0 ? L.Get("Devices:ControllerTestNone") : string.Empty;
        }
        catch (OperationCanceledException) { ControllerTestStatus.Text = string.Empty; }
        catch (Win32Exception ex) { ControllerTestStatus.Text = L.Format("Devices:ControllerTestFailed", ex.Message); }
        finally
        {
            _controllerTest = null;
            ControllerTestButton.IsEnabled = true;
        }
    }

    private ControllerResult BuildResult(ControllerReports controller)
    {
        var name = controller.XInputSlot is { } slot ? L.Format("Devices:ControllerXInput", slot + 1)
            : (InputList.ItemsSource as IEnumerable<InputItem>)?.FirstOrDefault(item => item.Chain.Path.Any(device =>
                device.Id.Equals(controller.HidId, StringComparison.OrdinalIgnoreCase)))?.Chain.Name ?? controller.HidId;
        var lines = new List<string>();
        if (controller.Disconnected) lines.Add(L.Get("Devices:ControllerTestDisconnected"));
        if (UsbService.AnalyzeReports(controller.Reports, Stopwatch.Frequency) is not { } timing)
        {
            lines.Add(L.Format("Devices:ControllerTestTooFew", controller.Reports.Count));
            return new(name, "–", string.Join("\n", lines), null);
        }
        lines.Add(L.Format("Devices:ControllerTimingIntervals", Ms(timing.MedianMs), Ms(timing.JitterMs), Ms(timing.P99Ms)));
        lines.Add(L.Format("Devices:ControllerTimingSamples", timing.Count, timing.Merged));
        if (controller.ReadStepMs is { } step) lines.Add(L.Format("Devices:ControllerReadStep", step.ToString("0.000", L.Culture)));
        lines.Add(L.Format("Devices:ControllerAverageWait", Ms(timing.MedianMs / 2)));
        var chart = new StackPanel();
        foreach (var row in ChartRows(timing.Histogram)) chart.Children.Add(row);
        return new(name, Math.Round(timing.Hz).ToString("N0", L.Culture), string.Join("\n", lines), chart);

        static string Ms(double value) => value.ToString("0.00", L.Culture);
    }

    private async void DualShockTools_Click(object sender, RoutedEventArgs e)
    {
        // The catalog is loaded by its own page, which may not have been opened yet.
        if (ShortcutService.Instance.ExternalTools.Count == 0) ShortcutService.Instance.LoadExternalTools();
        var tool = ShortcutService.Instance.ExternalTools.First(tool => tool is { Name: "DualShock Tools", IsCustom: false });
        if (!await ToolDownloadService.Instance.DownloadOrOpenTool(tool))
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), tool.Name, tool.DownloadUrl);
    }
}
