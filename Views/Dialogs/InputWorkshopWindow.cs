using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace TweakHub.Views.Dialogs;

internal sealed partial class InputWorkshopWindow : WorkshopWindow
{
    private readonly Dictionary<nint, KeyboardState> _keyboards = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly ComboBox _controllers;
    private readonly ComboBox _displays;
    private readonly Stopwatch _neutral = new();
    private readonly double[] _peak = new double[4];
    private readonly double[] _min = new double[4];
    private readonly double[] _max = new double[4];
    private int _samples;
    private int _disconnects;
    private bool _connected;
    private bool _controllerTesting;
    private HwndSource? _source;
    private bool _keyboardRegistered;

    private sealed record KeyboardState(string Name, HashSet<int> Held)
    {
        public int Peak { get; set; }
    }

    private sealed record Display(string Name, int Left, int Top, int Right, int Bottom, string Mode, uint MaxRefresh)
    {
        public override string ToString() => $"{Name} · {Mode}";
    }

    public InputWorkshopWindow(Window? owner) : base(owner, "InputTitle")
    {
        Note("InputHelp");
        var keys = Row();
        Button(keys, "Keyboard", (_, _) => StartKeyboard());
        Button(keys, "Stop", (_, _) => Stop());
        var pads = Row();
        _controllers = Choice(pads, "Controller", Enumerable.Range(1, 4).ToArray());
        _controllers.SelectionChanged += (_, _) => Stop();
        Button(pads, "Controller", (_, _) => StartController(false));
        Button(pads, "Neutral", (_, _) => StartController(true));
        var screens = Row();
        _displays = Choice(screens, "Monitor", ReadDisplays());
        _displays.FlowDirection = FlowDirection.LeftToRight;
        Button(screens, "Monitor", (_, _) => ShowPatterns());
        Button(screens, "ShowMotion", (_, _) => ShowPatterns(motion: true));
        Button(screens, "Refresh", (_, _) =>
        {
            _displays.ItemsSource = ReadDisplays();
            _displays.SelectedIndex = 0;
        });
        _timer.Tick += (_, _) => PollController();
        // The focused button would otherwise react to Space or Enter and restart the test. System keys such as Alt+F4 still work.
        PreviewKeyDown += (_, e) =>
        {
            if (!_keyboardRegistered || e.Key == Key.System) return;
            if (e.Key == Key.Escape) Stop();
            e.Handled = true;
        };
        Deactivated += (_, _) => Stop();
        Closed += (_, _) => Stop();
    }

    private void StartKeyboard()
    {
        Stop();
        _keyboards.Clear();
        _source = PresentationSource.FromVisual(this) as HwndSource;
        if (_source is null || !RegisterRawInputDevices([new(1, 6, 0x2000, _source.Handle)], 1, (uint)Marshal.SizeOf<RawDevice>()))
        {
            Report.Text = T("Unavailable");
            return;
        }
        _source.AddHook(ReceiveInput);
        _keyboardRegistered = true;
        Report.Text = T("KeyboardHelp");
    }

    private unsafe nint ReceiveInput(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x00FE && wParam == 2 && _keyboards.Remove(lParam))
        {
            RenderKeyboard();
            return 0;
        }
        if (message != 0x00FF || wParam != 0 || !IsActive) return 0;
        var size = (uint)sizeof(RawKeyboard);
        const uint ridInput = 0x10000003;
        if (GetRawInputData(lParam, ridInput, out var raw, ref size, (uint)sizeof(RawHeader)) != size
            || raw.Header.Type != 1 || raw.Header.Device == 0 || raw.VirtualKey == 255 || raw.MakeCode == 255)
            return 0;

        if (!_keyboards.TryGetValue(raw.Header.Device, out var state))
        {
            uint length = 0;
            GetRawInputDeviceInfo(raw.Header.Device, 0x20000007, null, ref length);
            var name = new char[Math.Clamp(length, 1, 1024)];
            var capacity = (uint)name.Length;
            var identity = GetRawInputDeviceInfo(raw.Header.Device, 0x20000007, name, ref capacity) == uint.MaxValue
                ? $"0x{raw.Header.Device:X}" : new string(name).TrimEnd('\0');
            _keyboards[raw.Header.Device] = state = new(identity, []);
        }
        var code = ((raw.MakeCode == 0 ? 0x8000 | raw.VirtualKey : raw.MakeCode) << 3) | (raw.Flags & 6);
        bool changed = (raw.Flags & 1) != 0 ? state.Held.Remove(code) : state.Held.Add(code);
        state.Peak = Math.Max(state.Peak, state.Held.Count);
        if (changed) RenderKeyboard();
        return 0;
    }

    private void RenderKeyboard() => Report.Text = T("KeyboardHelp") + "\n\n" + string.Join("\n\n",
        _keyboards.Values.Select(state => F("KeyboardResult", state.Name, state.Held.Count, state.Peak,
            string.Join(" ", state.Held.Order().Select(code => $"{code >> 3:X2}/{code & 6:X}")))));

    private void StartController(bool neutral)
    {
        Stop();
        Array.Clear(_peak);
        Array.Fill(_min, double.PositiveInfinity);
        Array.Fill(_max, double.NegativeInfinity);
        _samples = _disconnects = 0;
        _connected = false;
        if (neutral) _neutral.Restart();
        _controllerTesting = true;
        _timer.Start();
        PollController();
    }

    private void PollController()
    {
        if (!IsActive) { Stop(); return; }
        if (XInputGetState((uint)_controllers.SelectedIndex, out var state) != 0)
        {
            if (_connected) _disconnects++;
            _connected = false;
            if (_neutral.IsRunning)
            {
                _neutral.Reset();
                _samples = 0;
            }
            Report.Text = F("NoController", _disconnects);
            return;
        }
        _connected = true;
        double[] axes = [Axis(state.LX), Axis(state.LY), Axis(state.RX), Axis(state.RY)];
        if (_neutral.IsRunning)
        {
            _samples++;
            for (int i = 0; i < axes.Length; i++)
            {
                _peak[i] = Math.Max(_peak[i], Math.Abs(axes[i]));
                _min[i] = Math.Min(_min[i], axes[i]);
                _max[i] = Math.Max(_max[i], axes[i]);
            }
            if (_neutral.Elapsed >= TimeSpan.FromSeconds(3)) _neutral.Stop();
        }
        Report.Text = F("ControllerState", axes[0], axes[1], axes[2], axes[3], state.LT, state.RT, state.Buttons, _disconnects);
        if (_samples > 0) Report.Text += "\n\n" + F(_neutral.IsRunning ? "NeutralMeasuring" : "NeutralResult",
            _samples, _peak[0], _peak[1], _peak[2], _peak[3]) + "\n" +
            F("NeutralRange", _max[0] - _min[0], _max[1] - _min[1], _max[2] - _min[2], _max[3] - _min[3]);
    }

    private static double Axis(short n) => n / (n < 0 ? 32768d : 32767d);

    private void Stop()
    {
        _timer.Stop();
        _neutral.Reset();
        if (_controllerTesting)
        {
            _controllerTesting = false;
            Report.Text += "\n" + T("Stopped");
        }
        if (!_keyboardRegistered) return;
        _keyboardRegistered = false;
        RegisterRawInputDevices([new(1, 6, 1, 0)], 1, (uint)Marshal.SizeOf<RawDevice>());
        _source?.RemoveHook(ReceiveInput);
        _source = null;
        foreach (var state in _keyboards.Values) state.Held.Clear();
        RenderKeyboard();
        Report.Text += "\n" + T("Stopped");
    }

    private void ShowPatterns(bool motion = false)
    {
        if (_displays.SelectedItem is not Display monitor) return;
        Stop();
        Brush[] colors = [Brushes.Black, Brushes.White, Brushes.Red, Brushes.Lime, Brushes.Blue, Brushes.Gray];
        var pattern = new Window
        {
            Owner = this, Title = T("Monitor"), ShowInTaskbar = false, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, Background = colors[0], WindowStartupLocation = WindowStartupLocation.Manual
        };
        int index = 0;
        var clock = Stopwatch.StartNew();
        var lastUpdate = 0d;
        int frames = 0;
        var bar = new Rectangle { Width = 75, Height = 75, Fill = Brushes.White };
        var label = new TextBlock { Foreground = Brushes.White, Margin = new Thickness(18), TextWrapping = TextWrapping.Wrap };
        var canvas = new Canvas();
        if (motion)
        {
            canvas.Children.Add(bar);
            canvas.Children.Add(label);
            pattern.Content = canvas;
            label.Text = T("MotionHelp");
            CompositionTarget.Rendering += RenderMotion;
            pattern.Closed += (_, _) => CompositionTarget.Rendering -= RenderMotion;
        }
        pattern.SourceInitialized += (_, _) => SetWindowPos(new WindowInteropHelper(pattern).Handle, 0,
            monitor.Left, monitor.Top, monitor.Right - monitor.Left, monitor.Bottom - monitor.Top, 0x14);
        pattern.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) pattern.Close();
            if (!motion && e.Key is (Key.Space or Key.Right or Key.Left))
            {
                index = (index + (e.Key == Key.Left ? colors.Length - 1 : 1)) % colors.Length;
                pattern.Background = colors[index];
            }
        };
        pattern.MouseLeftButtonUp += (_, _) =>
        {
            if (!motion) pattern.Background = colors[index = (index + 1) % colors.Length];
        };
        pattern.MouseRightButtonUp += (_, _) => pattern.Close();
        Report.Text = F("DisplayMode", monitor.Mode) + "\n" +
            F("DisplayMax", monitor.MaxRefresh > 1 ? $"{monitor.MaxRefresh} Hz" : T("Unavailable")) + "\n" +
            T(motion ? "MotionHelp" : "MonitorHelp");
        pattern.ShowDialog();

        void RenderMotion(object? sender, EventArgs args)
        {
            var elapsed = clock.Elapsed.TotalSeconds;
            var width = Math.Max(1, canvas.ActualWidth);
            Canvas.SetLeft(bar, elapsed * 600 % (width + bar.Width) - bar.Width);
            Canvas.SetTop(bar, canvas.ActualHeight / 2);
            frames++;
            if (elapsed - lastUpdate < 1) return;
            label.Text = T("MotionHelp") + "\n" + F("RenderRate", frames / (elapsed - lastUpdate));
            lastUpdate = elapsed;
            frames = 0;
        }
    }

    private static List<Display> ReadDisplays()
    {
        var result = new List<Display>();
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info)) return true;
            var mode = new DevMode { Size = (ushort)Marshal.SizeOf<DevMode>() };
            bool known = EnumDisplaySettings(info.Device, -1, ref mode);
            string detail = known
                ? $"{mode.Width} × {mode.Height} · {(mode.Frequency > 1 ? $"{mode.Frequency} Hz" : T("Unavailable"))}"
                : T("Unavailable");
            uint max = mode.Frequency;
            if (known)
                for (int i = 0; i < 8192; i++)
                {
                    var supported = new DevMode { Size = mode.Size };
                    if (!EnumDisplaySettings(info.Device, i, ref supported)) break;
                    if (mode.Width == supported.Width && mode.Height == supported.Height)
                        max = Math.Max(max, supported.Frequency);
                }
            var rect = info.Bounds;
            result.Add(new Display(info.Device, rect.Left, rect.Top, rect.Right, rect.Bottom, detail, max));
            return true;
        }, 0);
        return result;
    }

    [StructLayout(LayoutKind.Sequential)] private readonly record struct RawDevice(ushort Page, ushort Usage, uint Flags, nint Target);
    [StructLayout(LayoutKind.Sequential)] private struct RawHeader { public uint Type, Size; public nint Device, Message; }
    [StructLayout(LayoutKind.Sequential)] private struct RawKeyboard
    {
        public RawHeader Header;
        public ushort MakeCode, Flags, Reserved, VirtualKey;
        public uint Message, Extra;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Gamepad
    {
        public uint Packet;
        public ushort Buttons;
        public byte LT, RT;
        public short LX, LY, RX, RY;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Bounds, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct DevMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(172)] public uint Width;
        [FieldOffset(176)] public uint Height;
        [FieldOffset(184)] public uint Frequency;
    }
    private delegate bool MonitorCallback(nint monitor, nint dc, nint rect, nint data);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RawDevice[] devices, uint count, uint size);
    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(nint raw, uint command, out RawKeyboard data, ref uint size, uint headerSize);
    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", CharSet = CharSet.Unicode)]
    private static extern uint GetRawInputDeviceInfo(nint device, uint command, [Out] char[]? value, ref uint size);
    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetState(uint index, out Gamepad state);
    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(nint dc, nint rect, MonitorCallback callback, nint data);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string device, int mode, ref DevMode settings);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
