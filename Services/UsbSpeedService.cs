using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TweakHub.Services;

/// <summary>Negotiated USB speed of one hub port, as the hub driver reports it.</summary>
/// <param name="Speed">0 = low (1.5 Mb/s), 1 = full (12 Mb/s), 2 = high (480 Mb/s), 3 = SuperSpeed (5 Gb/s or more).</param>
public sealed record UsbPortSpeed(int Speed, bool SuperSpeedCapable, bool SuperSpeedPlus)
{
    public string Manufacturer { get; init; } = string.Empty;
    public string Product { get; init; } = string.Empty;
    /// <summary>bMaxPower of the active configuration: the most the device may draw, not what it draws.</summary>
    public int? MaxPowerMilliamps { get; init; }
}

/// <summary>One logical hub port. Status is USB_CONNECTION_STATUS, or -1 when the hub cannot be asked.</summary>
internal sealed record UsbPortState(string Hub, int Port, int Status)
{
    /// <summary>Null when the hub does not report connector properties.</summary>
    public bool? UserConnectable { get; init; }
    public bool TypeC { get; init; }
    /// <summary>Instance id of the hub that holds the other half (USB 2 or USB 3) of the same connector.</summary>
    public string? CompanionHub { get; init; }
    public int CompanionPort { get; init; }
    /// <summary>The port supports USB 3, from USB_NODE_CONNECTION_INFORMATION_EX_V2; null when unknown.</summary>
    public bool? SuperSpeed { get; init; }
    /// <summary>Shortest interrupt IN interval the connected device declares, in microseconds.</summary>
    public int? PollingMicroseconds { get; init; }

    public static implicit operator UsbPortState((string Hub, int Port, int Status) port) => new(port.Hub, port.Port, port.Status);
}

/// <summary>Reads negotiated speeds with the hub IOCTLs USBView uses; hubs open without administrator rights.</summary>
internal static class UsbSpeedService
{
    private static readonly Guid HubInterface = new("f18a0e88-c30c-11d0-8815-00a0c906bed8");
    private const uint IoctlConnectionInfoEx = 0x220448, IoctlConnectionInfoExV2 = 0x22045C, IoctlDescriptor = 0x220410, IoctlConnectorProperties = 0x220458;

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_List_SizeW(out int length, in Guid interfaceGuid, string deviceId, int flags);

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_ListW(in Guid interfaceGuid, string deviceId, char[] buffer, int length, int flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputLength, byte[] output, int outputLength,
        out int returned, IntPtr overlapped);

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey { public Guid Category; public uint Id; }

    // DEVPKEY_Device_PowerData: a CM_POWER_DATA whose second field is the most recent device power state.
    private static readonly DevPropKey PowerData = new() { Category = new("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 32 };

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, int flags);

    [DllImport("CfgMgr32.dll")]
    private static extern int CM_Get_DevNode_PropertyW(uint devInst, in DevPropKey key, out uint type, byte[] buffer, ref int size, int flags);

    /// <summary>
    /// A string descriptor is a control transfer: the hub resumes a suspended device to answer it. Only an awake (D0)
    /// device is asked, including during automatic refresh.
    /// </summary>
    private static bool IsAwake(string deviceId)
    {
        var buffer = new byte[64];
        var size = buffer.Length;
        return CM_Locate_DevNodeW(out var node, deviceId, 0) == 0
            && CM_Get_DevNode_PropertyW(node, PowerData, out _, buffer, ref size, 0) == 0
            && IsAwake(buffer, size);
    }

    // DEVPKEY_Device_PhysicalDeviceLocation: the ACPI _PLD buffer the firmware declares for the port the device uses.
    private static readonly DevPropKey PhysicalLocation = new() { Category = new("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), Id = 9 };

    /// <summary>Panel declared by the motherboard for the port this device is plugged into; null when it declares none.</summary>
    internal static string? DeclaredPanel(string deviceId)
    {
        var buffer = new byte[256];
        var size = buffer.Length;
        return CM_Locate_DevNodeW(out var node, deviceId, 0) == 0
            && CM_Get_DevNode_PropertyW(node, PhysicalLocation, out _, buffer, ref size, 0) == 0 ? Panel(buffer, size) : null;
    }

    /// <summary>_PLD (ACPI): bit 64 user visible, bits 67–69 panel (0 top, 1 bottom, 2 left, 3 right, 4 front, 5 back, 6 unknown).</summary>
    internal static string? Panel(byte[] pld, int size)
    {
        if (size < 16 || size > pld.Length || (pld[8] & 1) == 0) return null;
        return ((pld[8] >> 3) & 7) switch { 0 => "Top", 1 => "Bottom", 2 => "Left", 3 => "Right", 4 => "Front", 5 => "Back", _ => null };
    }

    internal static bool IsAwake(byte[] powerData, int size) => size >= 8 && size <= powerData.Length && BitConverter.ToInt32(powerData, 4) == 1;

    internal static UsbPortSpeed? NegotiatedSpeed(int? basic, int flags)
    {
        if ((flags & 5) != 0) return new(3, true, (flags & 4) != 0);
        return basic is >= 0 and <= 3 ? new(basic.Value, (flags & 10) != 0, false) : null;
    }

    // Packed USB_NODE_INFORMATION and USB_NODE_CONNECTION_INFORMATION_EX from usbioctl.h.
    internal static List<UsbPortState> ReadPortStates(IEnumerable<string> hubs)
    {
        var ports = new List<UsbPortState>();
        foreach (var hub in hubs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (HubPath(hub) is not { } path) continue;
            using var handle = CreateFileW(path, 0x40000000, 2, IntPtr.Zero, 3, 0, IntPtr.Zero);
            var node = new byte[128];
            if (handle.IsInvalid || !DeviceIoControl(handle, 0x220408, node, node.Length, node, node.Length, out var length, IntPtr.Zero) || length < 7) continue;
            for (int port = 1; port <= node[6]; port++)
            {
                var info = new byte[512];
                BitConverter.GetBytes(port).CopyTo(info, 0);
                var status = DeviceIoControl(handle, IoctlConnectionInfoEx, info, info.Length, info, info.Length, out length, IntPtr.Zero) && length >= 35
                    ? BitConverter.ToInt32(info, 31) : -1;
                var connector = new byte[1024];
                BitConverter.GetBytes(port).CopyTo(connector, 0);
                var properties = DeviceIoControl(handle, IoctlConnectorProperties, connector, connector.Length, connector, connector.Length, out length, IntPtr.Zero)
                    ? ConnectorProperties(connector, length) : null;
                var v2 = new byte[16];
                BitConverter.GetBytes(port).CopyTo(v2, 0);
                BitConverter.GetBytes(16).CopyTo(v2, 4);
                BitConverter.GetBytes(7).CopyTo(v2, 8);
                // SupportedUsbProtocols comes back with only the protocols the port supports: bit 2 is USB 3.
                bool? superSpeed = DeviceIoControl(handle, IoctlConnectionInfoExV2, v2, v2.Length, v2, v2.Length, out length, IntPtr.Zero) && length >= 12
                    ? (BitConverter.ToInt32(v2, 8) & 4) != 0 : null;
                ports.Add(new(hub, port, status)
                {
                    UserConnectable = properties?.UserConnectable, TypeC = properties?.TypeC == true,
                    CompanionPort = properties?.CompanionPort ?? 0,
                    CompanionHub = properties is { CompanionPort: > 0 } p ? p.CompanionHub ?? hub : null,
                    SuperSpeed = superSpeed,
                    PollingMicroseconds = status == 1 ? PollingMicroseconds(info, info.Length) : null
                });
            }
        }
        return ports;
    }

    /// <summary>
    /// USB_NODE_CONNECTION_INFORMATION_EX (packed): Speed @23, NumberOfOpenPipes @27, PipeList @35, 11 bytes per pipe
    /// (7-byte endpoint descriptor, then ScheduleOffset). Interrupt IN only: high speed and faster count 125 µs × 2^(bInterval−1),
    /// low and full speed count bInterval milliseconds.
    /// </summary>
    internal static int? PollingMicroseconds(byte[] info, int returned)
    {
        if (returned < 35 || returned > info.Length) return null;
        var pipes = Math.Min(BitConverter.ToInt32(info, 27), (returned - 35) / 11);
        int? shortest = null;
        for (var i = 0; i < pipes; i++)
        {
            var at = 35 + i * 11;
            if (info[at] < 7 || info[at + 1] != 5 || (info[at + 2] & 0x80) == 0 || (info[at + 3] & 3) != 3) continue;
            var interval = info[at + 6];
            int? us = info[23] >= 2 ? interval is >= 1 and <= 16 ? 125 << (interval - 1) : null : interval >= 1 ? interval * 1000 : null;
            if (us < (shortest ?? int.MaxValue)) shortest = us;
        }
        return shortest;
    }

    /// <summary>
    /// USB_PORT_CONNECTOR_PROPERTIES: ConnectionIndex @0, ActualLength @4, UsbPortProperties @8 (bit 0 user connectable,
    /// bit 3 Type-C), CompanionIndex @12, CompanionPortNumber @14, CompanionHubSymbolicLinkName (UTF-16) @16.
    /// </summary>
    internal static (bool UserConnectable, bool TypeC, int CompanionPort, string? CompanionHub)? ConnectorProperties(byte[] data, int returned)
    {
        if (returned < 16 || returned > data.Length) return null;
        var actual = BitConverter.ToInt32(data, 4);
        var end = Math.Min(returned, actual is >= 16 ? actual : returned);
        var flags = BitConverter.ToInt32(data, 8);
        int companion = BitConverter.ToUInt16(data, 14);
        var name = end > 16 ? Encoding.Unicode.GetString(data, 16, (end - 16) & ~1).Split('\0')[0] : "";
        return ((flags & 1) != 0, (flags & 8) != 0, companion, companion > 0 ? HubInstanceId(name) : null);
    }

    /// <summary>Hub interface link (USB#ROOT_HUB30#4&amp;1&amp;0#{guid}) → instance id (USB\ROOT_HUB30\4&amp;1&amp;0); null if it is not one.</summary>
    internal static string? HubInstanceId(string link)
    {
        if (link.StartsWith(@"\\?\", StringComparison.Ordinal) || link.StartsWith(@"\??\", StringComparison.Ordinal)) link = link[4..];
        var guid = link.LastIndexOf("#{", StringComparison.Ordinal);
        if (guid > 0) link = link[..guid];
        return link.Count(c => c == '#') >= 2 ? link.Replace('#', '\\') : null;
    }

    private static string? HubPath(string hubInstanceId)
    {
        if (CM_Get_Device_Interface_List_SizeW(out var length, HubInterface, hubInstanceId, 0) != 0 || length <= 1) return null;
        var buffer = new char[length];
        if (CM_Get_Device_Interface_ListW(HubInterface, hubInstanceId, buffer, length, 0) != 0) return null;
        var path = new string(buffer).Split('\0')[0];
        return path.Length > 0 ? path : null;
    }

    // USB_DESCRIPTOR_REQUEST: 4-byte port index, 8-byte setup packet, then the USB descriptor.
    private static (byte[] Response, int Returned) Request(SafeFileHandle handle, int port, byte type, byte index, ushort language, ushort length)
    {
        var request = new byte[12 + length];
        BitConverter.GetBytes(port).CopyTo(request, 0);
        request[4] = 0x80;
        request[5] = 6; // GET_DESCRIPTOR
        request[6] = index;
        request[7] = type;
        BitConverter.GetBytes(language).CopyTo(request, 8);
        BitConverter.GetBytes(length).CopyTo(request, 10);
        return DeviceIoControl(handle, IoctlDescriptor, request, request.Length, request, request.Length, out var returned, IntPtr.Zero)
            ? (request, returned) : ([], 0);
    }

    private static byte[] ReadDescriptor(SafeFileHandle handle, int port, byte index, ushort language)
    {
        var (response, returned) = Request(handle, port, 3, index, language, 255); // STRING
        return DescriptorData(response, returned);
    }

    /// <summary>Configuration descriptor after the 12-byte request header: bMaxPower @8, in 2 mA units, or 8 mA at SuperSpeed.</summary>
    internal static int? MaxPowerMilliamps(byte[] response, int returned, bool superSpeed) =>
        returned >= 21 && returned <= response.Length && response[12] >= 9 && response[13] == 2
            ? response[20] * (superSpeed ? 8 : 2) : null;

    internal static byte[] DescriptorData(byte[] response, int returned)
    {
        if (returned < 14 || returned > response.Length || response[13] != 3) return [];
        var length = response[12];
        if (length < 2 || length % 2 != 0 || length > returned - 12) return [];
        return response.AsSpan(14, length - 2).ToArray();
    }

    /// <summary>(hub instance id, port) → speed and USB identity; ports that cannot be read are left out.</summary>
    public static Dictionary<(string Hub, int Port), UsbPortSpeed> Read(IEnumerable<(string Hub, int Port, string Device)> ports)
    {
        var speeds = new Dictionary<(string Hub, int Port), UsbPortSpeed>();
        foreach (var hub in ports.GroupBy(port => port.Hub, StringComparer.OrdinalIgnoreCase))
        {
            if (HubPath(hub.Key) is not { } path) continue;
            // GENERIC_WRITE, FILE_SHARE_WRITE, OPEN_EXISTING: what the hub driver expects for these IOCTLs.
            using var handle = CreateFileW(path, 0x40000000, 2, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (handle.IsInvalid) continue;
            foreach (var (_, port, device) in hub)
            {
                // USB_NODE_CONNECTION_INFORMATION_EX (packed): index at 0, Speed at 23 after the 18-byte device descriptor.
                var info = new byte[512];
                BitConverter.GetBytes(port).CopyTo(info, 0);
                var hasBasic = DeviceIoControl(handle, IoctlConnectionInfoEx, info, info.Length, info, info.Length, out var infoLength, IntPtr.Zero) && infoLength >= 24;
                if (hasBasic && infoLength >= 35 && BitConverter.ToInt32(info, 31) != 1) continue;
                // USB_NODE_CONNECTION_INFORMATION_EX_V2: index, length, protocols to ask about (USB 3), flags.
                var v2 = new byte[16];
                BitConverter.GetBytes(port).CopyTo(v2, 0);
                BitConverter.GetBytes(16).CopyTo(v2, 4);
                BitConverter.GetBytes(4).CopyTo(v2, 8);
                var flags = DeviceIoControl(handle, IoctlConnectionInfoExV2, v2, v2.Length, v2, v2.Length, out var v2Length, IntPtr.Zero) && v2Length >= 16
                    ? BitConverter.ToInt32(v2, 12) : 0;
                // Flags: 1 operating at SuperSpeed, 2 SuperSpeed capable, 4 operating at SuperSpeedPlus.
                // iManufacturer/iProduct belong to the device descriptor at offset 4, not the Windows driver provider.
                if (NegotiatedSpeed(hasBasic ? info[23] : null, flags) is not { } speed) continue;
                var awake = IsAwake(device);
                var languages = hasBasic && (info[18] != 0 || info[19] != 0) && awake ? ReadDescriptor(handle, port, 0, 0) : [];
                var language = languages.Length >= 2 ? BitConverter.ToUInt16(languages, 0) : (ushort)0;
                string Text(byte index) => index == 0 || language == 0 ? string.Empty
                    : Encoding.Unicode.GetString(ReadDescriptor(handle, port, index, language)).Trim('\0', ' ');
                speeds[(hub.Key, port)] = speed with
                {
                    Manufacturer = Text(info[18]), Product = Text(info[19]),
                    MaxPowerMilliamps = awake && Request(handle, port, 2, 0, 0, 9) is var (configuration, returned)
                        ? MaxPowerMilliamps(configuration, returned, speed.Speed == 3) : null
                };
            }
        }
        return speeds;
    }
}
