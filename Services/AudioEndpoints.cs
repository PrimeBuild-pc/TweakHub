using System.Runtime.InteropServices;

namespace TweakHub.Services;

/// <summary>A default audio endpoint (playback or recording) and whether a front-panel jack of it is in use.</summary>
internal sealed record AudioEndpoint(string Id, bool Capture, bool FrontJack);

/// <summary>An active playback or recording endpoint; FormFactor is EndpointFormFactor (3 headphones, 5 headset) and Defaults the roles it is default for.</summary>
public sealed record AudioDevice(string Id, string Name, bool Capture, int FormFactor, AudioRoles Defaults);

[Flags]
public enum AudioRoles { None = 0, Console = 1, Multimedia = 2, Communications = 4 }

public sealed record AudioState(IReadOnlyList<AudioDevice> Endpoints);

/// <summary>Default playback and recording devices from Core Audio; jack positions come from the driver (KSJACK_DESCRIPTION).</summary>
internal static class AudioEndpoints
{
    public static IReadOnlyList<AudioEndpoint> ReadDefaults()
    {
        var result = new List<AudioEndpoint>();
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            foreach (var capture in new[] { false, true })
            {
                // eRender = 0, eCapture = 1; eConsole = 0, the role games use.
                if (enumerator.GetDefaultAudioEndpoint(capture ? 1 : 0, 0, out var device) != 0 || device is null) continue;
                if (device.GetId(out var id) != 0 || string.IsNullOrEmpty(id)) continue;
                result.Add(new AudioEndpoint(id, capture, UsesFrontJack(device)));
            }
        }
        catch (COMException) { /* No audio service or no devices: nothing to suggest. */ }
        return result;
    }

    /// <summary>Every active endpoint with its default roles; null when Core Audio cannot be read (unknown, not "none").</summary>
    public static AudioState? ReadAll()
    {
        const int endpointNotFound = unchecked((int)0x80070490); // The flow/role has no default.
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            var result = new List<AudioDevice>();
            foreach (var flow in new[] { 0, 1 })
            {
                // eRender = 0, eCapture = 1; roles eConsole 0, eMultimedia 1, eCommunications 2.
                var defaults = new Dictionary<string, AudioRoles>(StringComparer.OrdinalIgnoreCase);
                foreach (var role in new[] { 0, 1, 2 })
                {
                    var status = enumerator.GetDefaultAudioEndpoint(flow, role, out var current);
                    if (status == endpointNotFound) continue;
                    if (status != 0 || current is null || current.GetId(out var currentId) != 0 || string.IsNullOrEmpty(currentId)) return null;
                    defaults[currentId] = defaults.GetValueOrDefault(currentId) | (AudioRoles)(1 << role);
                }
                // DEVICE_STATE_ACTIVE = 1.
                Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(flow, 1, out var devices));
                Marshal.ThrowExceptionForHR(devices.GetCount(out var count));
                for (uint index = 0; index < count; index++)
                {
                    if (devices.Item(index, out var device) != 0 || device.GetId(out var id) != 0 || string.IsNullOrEmpty(id)) continue;
                    var (name, formFactor) = ReadProperties(device);
                    defaults.Remove(id, out var roles);
                    result.Add(new AudioDevice(id, name, flow == 1, formFactor, roles));
                }
                if (defaults.Count > 0) return null; // A default disappeared while reading, so the snapshot is incomplete.
            }
            return new AudioState(result);
        }
        catch (COMException) { return null; }
    }

    // PKEY_Device_FriendlyName is a VT_LPWSTR (31); PKEY_AudioEndpoint_FormFactor a VT_UI4 (19). 10 = unknown form factor.
    private static (string Name, int FormFactor) ReadProperties(IMMDevice device)
    {
        if (device.OpenPropertyStore(0, out var store) != 0) return (string.Empty, 10);
        try
        {
            var (name, formFactor) = (string.Empty, 10);
            var key = new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
            if (store.GetValue(ref key, out var value) == 0)
            {
                if (value.Type == 31) name = Marshal.PtrToStringUni(value.Data) ?? string.Empty;
                PropVariantClear(ref value);
            }
            key = new PropertyKey(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0);
            if (store.GetValue(ref key, out value) == 0)
            {
                if (value.Type == 19) formFactor = unchecked((int)(long)value.Data);
                PropVariantClear(ref value);
            }
            return (name, formFactor);
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid formatId, uint propertyId)
    {
        public Guid FormatId = formatId;
        public uint PropertyId = propertyId;
    }

    // The union starts at offset 8: Data holds the pointer of a string or the low bytes of a number.
    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type;
        public ushort Reserved1, Reserved2, Reserved3;
        public IntPtr Data;
        public IntPtr Data2;
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    // eGeoLocFront = 2 and eGenLocPrimaryBox = 0: the jacks on the front of the case.
    internal static bool IsFrontPanel(KsJackDescription jack) => jack.IsConnected != 0 && jack.GeoLocation == 2 && jack.GenLocation == 0;

    private static bool UsesFrontJack(IMMDevice device)
    {
        try
        {
            var topologyId = typeof(IDeviceTopology).GUID;
            if (device.Activate(ref topologyId, 1, IntPtr.Zero, out var topologyObject) != 0) return false;
            var topology = (IDeviceTopology)topologyObject;
            if (topology.GetConnector(0, out var connector) != 0 || connector.GetConnectedTo(out var other) != 0) return false;
            var jackId = typeof(IKsJackDescription).GUID;
            if (((IPart)other).Activate(1, ref jackId, out var jackObject) != 0) return false;
            var jacks = (IKsJackDescription)jackObject;
            if (jacks.GetJackCount(out var count) != 0) return false;
            for (uint index = 0; index < count; index++)
                if (jacks.GetJackDescription(index, out var jack) == 0 && IsFrontPanel(jack)) return true;
        }
        catch (Exception error) when (error is COMException or InvalidCastException) { /* Many USB drivers describe no jacks. */ }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KsJackDescription
    {
        public uint ChannelMapping;
        public uint Color;
        public int ConnectionType;
        public int GeoLocation;
        public int GenLocation;
        public int PortConnection;
        public int IsConnected;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceTopology
    {
        [PreserveSig] int GetConnectorCount(out uint count);
        [PreserveSig] int GetConnector(uint index, out IConnector connector);
    }

    [ComImport, Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IConnector
    {
        [PreserveSig] int GetType(out int type);
        [PreserveSig] int GetDataFlow(out int flow);
        [PreserveSig] int ConnectTo(IConnector other);
        [PreserveSig] int Disconnect();
        [PreserveSig] int IsConnected(out int connected);
        [PreserveSig] int GetConnectedTo(out IConnector other);
    }

    [ComImport, Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPart
    {
        [PreserveSig] int GetName(out IntPtr name);
        [PreserveSig] int GetLocalId(out uint id);
        [PreserveSig] int GetGlobalId(out IntPtr id);
        [PreserveSig] int GetPartType(out int type);
        [PreserveSig] int GetSubType(out Guid subType);
        [PreserveSig] int GetControlInterfaceCount(out uint count);
        [PreserveSig] int GetControlInterface(uint index, out IntPtr control);
        [PreserveSig] int EnumPartsIncoming(out IntPtr parts);
        [PreserveSig] int EnumPartsOutgoing(out IntPtr parts);
        [PreserveSig] int GetTopologyObject(out IntPtr topology);
        [PreserveSig] int Activate(int clsContext, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    [ComImport, Guid("4509F757-2D46-4637-8E62-CE7DB944F57B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IKsJackDescription
    {
        [PreserveSig] int GetJackCount(out uint count);
        [PreserveSig] int GetJackDescription(uint index, out KsJackDescription description);
    }
}
