using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace TweakHub.Services;

/// <summary>One moment new data was seen. Packet counts reports, so a step above 1 means several arrived between two reads.</summary>
public readonly record struct ReportArrival(long Timestamp, uint Packet);

/// <param name="XInputSlot">0-3 for Xbox pads; null for HID pads.</param>
/// <param name="HidId">PnP instance ID of a HID pad; empty for XInput, which does not expose it.</param>
/// <param name="ReadStepMs">Average time between two XInput reads; null for HID, where Windows delivers each report.</param>
public sealed record ControllerReports(int? XInputSlot, string HidId, IReadOnlyList<ReportArrival> Reports, bool Disconnected, double? ReadStepMs);

public sealed record ReportTiming(double Hz, double MedianMs, double JitterMs, double P99Ms, int Count, long Merged, IReadOnlyList<int> Histogram);

/// <summary>Records when controller reports reach Windows: XInput packet numbers for Xbox pads, raw input for HID pads.</summary>
public static class ControllerTimingService
{
    /// <summary>Measures every connected controller at once; an empty list means none is connected.</summary>
    public static async Task<IReadOnlyList<ControllerReports>> MeasureAsync(TimeSpan length, CancellationToken cancellation)
    {
        var results = await Task.WhenAll(RunOnThread(() => ReadXInput(length, cancellation)), RunOnThread(() => ReadRawInput(length, cancellation)));
        cancellation.ThrowIfCancellationRequested();
        return results.SelectMany(result => result).ToList();
    }

    // Dedicated threads: UI rendering would delay the timestamps, and the UI must stay responsive.
    private static Task<List<ControllerReports>> RunOnThread(Func<List<ControllerReports>> read)
    {
        var completion = new TaskCompletionSource<List<ControllerReports>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { completion.SetResult(read()); }
            catch (Exception ex) { completion.SetException(ex); }
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "Controller timing" };
        thread.SetApartmentState(ApartmentState.STA); // HwndSource requires it.
        thread.Start();
        return completion.Task;
    }

    private sealed class Pad
    {
        public List<ReportArrival> Reports { get; } = [];
        public uint Packet;
        public bool Disconnected;
    }

    private static List<ControllerReports> ReadXInput(TimeSpan length, CancellationToken cancellation)
    {
        var pads = new Dictionary<uint, Pad>();
        for (uint slot = 0; slot < 4; slot++)
            if (XInputGetState(slot, out var state) == 0) pads[slot] = new Pad { Packet = state.Packet };
        if (pads.Count == 0) return [];

        // A spinning read for the few seconds of the test: Windows timers are no finer than about 0.5 ms, too coarse for 1000 Hz pads.
        long reads = 0;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < length && !cancellation.IsCancellationRequested && pads.Values.Any(pad => !pad.Disconnected))
        {
            foreach (var (slot, pad) in pads)
            {
                if (pad.Disconnected) continue;
                var result = XInputGetState(slot, out var state);
                var timestamp = Stopwatch.GetTimestamp();
                if (result != 0) pad.Disconnected = true;
                else if (state.Packet != pad.Packet) pad.Reports.Add(new(timestamp, pad.Packet = state.Packet));
            }
            reads++;
            Thread.SpinWait(50);
        }
        var step = clock.Elapsed.TotalMilliseconds / Math.Max(1, reads);
        return pads.Select(pair => new ControllerReports((int)pair.Key, string.Empty, pair.Value.Reports, pair.Value.Disconnected, step)).ToList();
    }

    private static List<ControllerReports> ReadRawInput(TimeSpan length, CancellationToken cancellation)
    {
        var pads = new Dictionary<nint, (string Id, Pad Pad)>();
        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        using var source = new HwndSource(new HwndSourceParameters("TweakHub controller timing") { ParentWindow = MessageOnly, WindowStyle = 0 });
        source.AddHook(OnMessage);
        try
        {
            // Generic desktop page (1): joystick (4) and gamepad (5). InputSink: this hidden window never has the focus.
            Register(InputSink | DeviceNotify, source.Handle);
            var timer = new DispatcherTimer(length, DispatcherPriority.Normal, (_, _) => frame.Continue = false, dispatcher);
            using (cancellation.Register(() => dispatcher.BeginInvoke(() => frame.Continue = false)))
                Dispatcher.PushFrame(frame);
            timer.Stop();
        }
        finally
        {
            RegisterRawInputDevices([new(1, 4, Remove, 0), new(1, 5, Remove, 0)], 2, (uint)Marshal.SizeOf<RawInputDevice>());
            source.Dispose();
            dispatcher.InvokeShutdown();
        }
        return pads.Values.Where(entry => entry.Id.Length > 0)
            .Select(entry => new ControllerReports(null, entry.Id, entry.Pad.Reports, entry.Pad.Disconnected, null)).ToList();

        unsafe nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
        {
            var timestamp = Stopwatch.GetTimestamp();
            // Windows also announces the pads already connected when the window registers.
            if (message == WmInputDeviceChange)
            {
                var pad = PadFor(lParam);
                if (wParam == DeviceRemoval) pad.Disconnected = true;
            }
            else if (message == WmInput)
            {
                var headerSize = (uint)sizeof(RawInputHeader);
                var buffer = stackalloc byte[4096];
                var size = 4096u;
                var read = GetRawInputData(lParam, RidInput, buffer, ref size, headerSize);
                if (read == uint.MaxValue || read < headerSize + 8 || ((RawInputHeader*)buffer)->Type != RimTypeHid) return 0;
                // RAWHID: dwSizeHid, then dwCount, the reports Windows put in this single message.
                var count = *(uint*)(buffer + headerSize + 4);
                var pad = PadFor(((RawInputHeader*)buffer)->Device);
                pad.Reports.Add(new(timestamp, pad.Packet += count));
            }
            return 0;
        }

        Pad PadFor(nint device)
        {
            if (!pads.TryGetValue(device, out var entry))
            {
                var path = DevicePath(device);
                // "IG_" marks the HID shadow of an XInput pad, which the other thread already measures.
                pads[device] = entry = (path.Contains("IG_", StringComparison.OrdinalIgnoreCase) ? string.Empty : InstanceId(path), new Pad());
            }
            return entry.Pad;
        }
    }

    /// <summary>\\?\HID#VID_054C&amp;PID_09CC#7&amp;1#{guid} becomes the PnP instance ID HID\VID_054C&amp;PID_09CC\7&amp;1.</summary>
    internal static string InstanceId(string path)
    {
        var id = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
        var guid = id.LastIndexOf("#{", StringComparison.Ordinal);
        return (guid < 0 ? id : id[..guid]).Replace('#', '\\');
    }

    private static string DevicePath(nint device)
    {
        var name = new char[1024];
        var length = (uint)name.Length;
        return GetRawInputDeviceInfo(device, RidiDeviceName, name, ref length) is 0 or uint.MaxValue
            ? string.Empty : new string(name, 0, (int)Math.Min(length, 1024)).TrimEnd('\0');
    }

    private static void Register(uint flags, nint target)
    {
        if (!RegisterRawInputDevices([new(1, 4, flags, target), new(1, 5, flags, target)], 2, (uint)Marshal.SizeOf<RawInputDevice>()))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private const nint MessageOnly = -3;
    private const int WmInput = 0x00FF, WmInputDeviceChange = 0x00FE, DeviceRemoval = 2;
    private const uint Remove = 0x1, InputSink = 0x100, DeviceNotify = 0x2000;
    private const uint RidInput = 0x10000003, RidiDeviceName = 0x20000007, RimTypeHid = 2;

    [StructLayout(LayoutKind.Sequential)] private readonly record struct RawInputDevice(ushort UsagePage, ushort Usage, uint Flags, nint Target);
    [StructLayout(LayoutKind.Sequential)] private struct RawInputHeader { public uint Type, Size; public nint Device, WParam; }
    [StructLayout(LayoutKind.Sequential, Size = 16)] private struct XInputState { public uint Packet; }

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetState(uint index, out XInputState state);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, uint size);
    [DllImport("user32.dll")]
    private static extern unsafe uint GetRawInputData(nint rawInput, uint command, byte* data, ref uint size, uint headerSize);
    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", CharSet = CharSet.Unicode)]
    private static extern uint GetRawInputDeviceInfo(nint device, uint command, [Out] char[] data, ref uint size);
}
