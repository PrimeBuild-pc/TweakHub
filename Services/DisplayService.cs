using System.IO;
using System.Runtime.InteropServices;
using TweakHub.Localization;

namespace TweakHub.Services;

/// <summary>A screen that is part of the desktop. <paramref name="Id"/> follows the monitor, <paramref name="Device"/> the Windows output.</summary>
internal sealed record ScreenMode(string Id, string Device, bool IsPrimary, int Width, int Height, int Refresh, int MaxRefresh);

/// <summary>The fields of NV_COLOR_DATA; see <see cref="NvidiaColorData"/>.</summary>
internal readonly record struct OutputColor(byte Format, byte Colorimetry, byte Range, int Bpc, int Policy)
{
    internal const byte Rgb = 0, Full = 0, Limited = 1;
    internal const int Bpc8 = 2, Bpc10 = 3;
    /// <summary>NV_COLOR_SELECTION_POLICY_USER: the driver keeps this choice instead of picking its own.</summary>
    internal const int PolicyUser = 0;

    /// <summary>RGB at this range and depth, chosen by the user.</summary>
    internal static OutputColor RgbWith(byte range, int bpc) => new(Rgb, 0, range, bpc, PolicyUser);

    internal bool SameSignal(OutputColor other) => Format == other.Format && Range == other.Range && (other.Bpc == 0 || Bpc == other.Bpc);
}

internal interface IDisplayModes
{
    IReadOnlyList<ScreenMode> Screens();
    /// <summary>Changes the refresh rate at the current resolution; false when Windows refuses. Not persisted until asked.</summary>
    bool SetRefresh(string device, int refresh, bool persist);
}

internal interface INvidiaColor
{
    /// <summary>NvAPI_Disp_ColorControl for the screen on this Windows output. Returns NvAPI_Status.</summary>
    int Control(string device, byte[] data);
}

/// <summary>
/// NV_COLOR_DATA_V5 of nvapi.h (#pragma pack(8)): version, size, cmd, then the data struct aligned to 4:
/// three bytes (format, colorimetry, range) followed by the bpc, selection policy and desktop depth enums.
/// </summary>
internal static class NvidiaColorData
{
    internal const int SizeField = 4, Command = 6, Format = 8, Colorimetry = 9, Range = 10, Bpc = 12, Policy = 16, Depth = 20, Length = 24;
    internal const uint Version = Length | 5 << 16;
    internal const byte Get = 1, Set = 2, IsSupported = 3; // NV_COLOR_CMD

    /// <summary>Depth stays 0, NV_DESKTOP_COLOR_DEPTH_DEFAULT: keep the current desktop depth.</summary>
    internal static byte[] Build(byte command, OutputColor color = default)
    {
        var data = new byte[Length];
        BitConverter.TryWriteBytes(data, Version);
        BitConverter.TryWriteBytes(data.AsSpan(SizeField), (ushort)Length);
        data[Command] = command;
        data[Format] = color.Format;
        data[Colorimetry] = color.Colorimetry;
        data[Range] = color.Range;
        BitConverter.TryWriteBytes(data.AsSpan(Bpc), color.Bpc);
        BitConverter.TryWriteBytes(data.AsSpan(Policy), color.Policy);
        return data;
    }

    internal static OutputColor Parse(byte[] data) =>
        new(data[Format], data[Colorimetry], data[Range], BitConverter.ToInt32(data, Bpc), BitConverter.ToInt32(data, Policy));
}

/// <summary>What a screen had before TweakHub first changed it; the resolution says when the refresh rate still applies.</summary>
internal sealed record ScreenBackup(int? Refresh, int Width, int Height, OutputColor? Color);

/// <summary>A change already on screen: <see cref="Keep"/> once the user confirms it, <see cref="Revert"/> otherwise.</summary>
internal sealed record DisplayChange(Action Keep, Action Revert);

/// <param name="Color">Null when the screen is not driven by an NVIDIA card or the driver does not answer.</param>
internal sealed record ScreenState(ScreenMode Mode, OutputColor? Color, IReadOnlyList<OutputColor> Choices, ScreenBackup? Backup);

internal sealed class DisplayService(IDisplayModes modes, INvidiaColor nvidia, string backupPath)
{
    public static DisplayService Instance { get; } = new(new WindowsDisplayModes(), new NvidiaColor(), Path.Combine(AppDataPath.UndoPath, "display-settings.json"));

    public IReadOnlyList<ScreenState> Read()
    {
        var backups = Load();
        return modes.Screens().Select(mode =>
        {
            var color = GetColor(mode.Device);
            IReadOnlyList<OutputColor> choices = color is null ? [] :
                new[] { OutputColor.Bpc8, OutputColor.Bpc10 }
                    .SelectMany(bpc => new[] { OutputColor.Full, OutputColor.Limited }.Select(range => OutputColor.RgbWith(range, bpc)))
                    .Where(choice => nvidia.Control(mode.Device, NvidiaColorData.Build(NvidiaColorData.IsSupported, choice)) == 0)
                    .ToList();
            return new ScreenState(mode, color, choices, backups.GetValueOrDefault(mode.Id));
        }).ToList();
    }

    public DisplayChange ChangeRefresh(ScreenMode screen, int refresh)
    {
        var saved = Load().GetValueOrDefault(screen.Id);
        // A value saved at another resolution says nothing about this one.
        var added = saved?.Refresh is null || saved.Width != screen.Width || saved.Height != screen.Height;
        if (added) Update(screen.Id, b => b with { Refresh = screen.Refresh, Width = screen.Width, Height = screen.Height });
        void Forget() { if (added) Update(screen.Id, b => b with { Refresh = null }); }

        if (!modes.SetRefresh(screen.Device, refresh, persist: false))
        {
            Forget();
            throw new InvalidOperationException(L.Get("Devices:DisplayPanelRefused"));
        }
        return new(
            () =>
            {
                if (!modes.SetRefresh(screen.Device, refresh, persist: true)) throw new InvalidOperationException(L.Get("Devices:DisplayPanelRefused"));
                Update(screen.Id, b => b.Refresh == refresh ? b with { Refresh = null } : b); // back where it started
            },
            () =>
            {
                if (!modes.SetRefresh(screen.Device, screen.Refresh, persist: false)) throw new InvalidOperationException(L.Get("Devices:DisplayPanelRefused"));
                Forget();
            });
    }

    public DisplayChange ChangeColor(ScreenMode screen, OutputColor target)
    {
        var previous = GetColor(screen.Device) ?? throw new InvalidOperationException(L.Get("Devices:DisplayPanelRefused"));
        var added = Load().GetValueOrDefault(screen.Id)?.Color is null;
        if (added) Update(screen.Id, b => b with { Color = previous }); // saved first: a crash still leaves the way back
        // Only what this call saved: an original kept by an earlier change stays.
        void Forget() { if (added) Update(screen.Id, b => b with { Color = null }); }
        void Revert()
        {
            SetColor(screen.Device, previous);
            Forget();
        }

        try { SetColor(screen.Device, target); }
        catch (NvidiaDrsException)
        {
            Forget(); // refused, so there is nothing to restore
            throw;
        }
        if (GetColor(screen.Device) is not { } now || !now.SameSignal(target))
        {
            Revert();
            throw new InvalidOperationException(L.Get("Devices:DisplayPanelNotKept"));
        }
        return new(() => Update(screen.Id, b => b.Color == target ? b with { Color = null } : b), Revert);
    }

    private OutputColor? GetColor(string device)
    {
        var data = NvidiaColorData.Build(NvidiaColorData.Get);
        return nvidia.Control(device, data) == 0 ? NvidiaColorData.Parse(data) : null;
    }

    private void SetColor(string device, OutputColor color)
    {
        var status = nvidia.Control(device, NvidiaColorData.Build(NvidiaColorData.Set, color));
        if (status != 0) throw new NvidiaDrsException("NvAPI_Disp_ColorControl", status);
    }

    private Dictionary<string, ScreenBackup> Load() => JsonStore.Load<Dictionary<string, ScreenBackup>>(backupPath);

    private void Update(string id, Func<ScreenBackup, ScreenBackup> change)
    {
        var backups = Load();
        var backup = change(backups.GetValueOrDefault(id) ?? new(null, 0, 0, null));
        if (backup is { Refresh: null, Color: null }) backups.Remove(id);
        else backups[id] = backup;
        JsonStore.Save(backupPath, backups);
    }
}

internal sealed class WindowsDisplayModes : IDisplayModes
{
    private const int CurrentSettings = -1, AttachedToDesktop = 1, PrimaryDevice = 4, InterfaceName = 1;
    private const uint UpdateRegistry = 1, Test = 2;
    // DM_BITSPERPEL | DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY
    private const uint ChangedFields = 0x40000 | 0x80000 | 0x100000 | 0x400000;

    public IReadOnlyList<ScreenMode> Screens()
    {
        var screens = new List<ScreenMode>();
        var adapter = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref adapter, 0); i++)
        {
            if ((adapter.Flags & AttachedToDesktop) == 0 || Current(adapter.Name) is not { } current) continue;
            var monitor = new DisplayDevice { Size = adapter.Size };
            var id = EnumDisplayDevices(adapter.Name, 0, ref monitor, InterfaceName) && monitor.Id.Length > 0 ? monitor.Id : adapter.Name;

            var highest = current.Frequency;
            var mode = new DevMode { Size = current.Size };
            for (var index = 0; EnumDisplaySettings(adapter.Name, index, ref mode); index++)
                if (mode.Width == current.Width && mode.Height == current.Height && mode.BitsPerPel == current.BitsPerPel && mode.Flags == current.Flags)
                    highest = Math.Max(highest, mode.Frequency);

            screens.Add(new(id, adapter.Name, (adapter.Flags & PrimaryDevice) != 0,
                (int)current.Width, (int)current.Height, (int)current.Frequency, (int)highest));
        }
        return screens;
    }

    public bool SetRefresh(string device, int refresh, bool persist)
    {
        if (Current(device) is not { } mode) return false;
        mode.Frequency = (uint)refresh;
        mode.Fields = ChangedFields;
        return ChangeDisplaySettingsEx(device, ref mode, 0, Test, 0) == 0
            && ChangeDisplaySettingsEx(device, ref mode, 0, persist ? UpdateRegistry : 0, 0) == 0; // DISP_CHANGE_SUCCESSFUL
    }

    private static DevMode? Current(string device)
    {
        var mode = new DevMode { Size = (ushort)Marshal.SizeOf<DevMode>() };
        return EnumDisplaySettings(device, CurrentSettings, ref mode) ? mode : null;
    }

    [StructLayout(LayoutKind.Explicit, Size = 220)] // DEVMODEW; the fields not listed travel back untouched
    internal struct DevMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(72)] public uint Fields;
        [FieldOffset(168)] public uint BitsPerPel;
        [FieldOffset(172)] public uint Width;
        [FieldOffset(176)] public uint Height;
        [FieldOffset(180)] public uint Flags;
        [FieldOffset(184)] public uint Frequency;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice info, uint flags);
    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string device, int mode, ref DevMode settings);
    [DllImport("user32.dll", EntryPoint = "ChangeDisplaySettingsExW", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string device, ref DevMode settings, nint window, uint flags, nint parameter);
}

/// <summary>Function ids from nvapi_interface.h; loaded through <see cref="NvidiaDrs"/>.</summary>
internal sealed unsafe class NvidiaColor : INvidiaColor
{
    private const int DeviceNotFound = -6; // NVAPI_NVIDIA_DEVICE_NOT_FOUND

    public int Control(string device, byte[] data)
    {
        if (!Environment.Is64BitProcess) return DeviceNotFound;
        try
        {
            var initialize = NvidiaDrs.QueryInterface(0x0150e828); // NvAPI_Initialize
            if (initialize == IntPtr.Zero || ((delegate* unmanaged[Cdecl]<int>)initialize)() != 0) return DeviceNotFound;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return DeviceNotFound; }
        var name = Marshal.StringToHGlobalAnsi(device);
        try
        {
            var find = NvidiaDrs.QueryInterface(0xae457190); // NvAPI_DISP_GetDisplayIdByDisplayName
            var control = NvidiaDrs.QueryInterface(0x92f9d80d); // NvAPI_Disp_ColorControl
            if (find == IntPtr.Zero || control == IntPtr.Zero) return -3; // NVAPI_NO_IMPLEMENTATION
            uint display;
            var status = ((delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)find)(name, &display);
            if (status != 0) return status;
            fixed (byte* pointer = data)
                return ((delegate* unmanaged[Cdecl]<uint, byte*, int>)control)(display, pointer);
        }
        finally
        {
            Marshal.FreeHGlobal(name);
            if (NvidiaDrs.QueryInterface(0xd22bdd7e) is var unload && unload != IntPtr.Zero) ((delegate* unmanaged[Cdecl]<int>)unload)(); // NvAPI_Unload
        }
    }
}
