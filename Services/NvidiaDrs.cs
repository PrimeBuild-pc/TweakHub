using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace TweakHub.Services;

/// <summary>A setting as the driver reports it in the global profile.</summary>
/// <param name="IsUser">Chosen by somebody; false when it is the driver's own value (predefined, or not stored at all).</param>
internal readonly record struct DrsValue(uint? Value, bool IsUser);

/// <summary>NVDRS_SETTING_TYPE, the values of nvapi.h.</summary>
internal enum DrsType { Dword, Binary, String, WString }

/// <summary>A value of any type as canonical text: decimal for a DWORD, Base64 for binary, the string itself otherwise.</summary>
internal sealed record DrsData(DrsType Type, string Text);

/// <summary>A setting stored in the profile.</summary>
/// <param name="Value">Null when its type is not one of <see cref="DrsType"/>.</param>
internal sealed record DrsEntry(uint Id, string Name, DrsData? Value, bool IsUser);

/// <summary>One open copy of the NVIDIA driver settings. Nothing reaches the driver before <see cref="Save"/>.</summary>
internal interface INvidiaDrsSession : IDisposable
{
    /// <summary>The first NVIDIA card's name, empty when the driver does not say.</summary>
    string GpuName { get; }
    /// <summary>Whether this driver knows the setting.</summary>
    bool Supports(uint id);
    DrsValue Read(uint id);
    void Write(uint id, uint value);
    /// <summary>Removes the user's value, so the driver uses its own again.</summary>
    void Delete(uint id);
    void Save();

    // What .nip files need. The defaults keep implementations that only deal with DWORD settings compiling.

    /// <summary>The name the driver gives the base profile.</summary>
    string BaseProfileName => "Base Profile";
    /// <summary>Every setting stored in the profile, the user's and the predefined ones.</summary>
    IReadOnlyList<DrsEntry> Entries() => throw new NotSupportedException();
    /// <summary>The setting as stored in the profile, of any type; null when it is not stored.</summary>
    DrsEntry? Get(uint id) => throw new NotSupportedException();
    void Write(uint id, DrsData value) => throw new NotSupportedException();
}

internal interface INvidiaDrs
{
    /// <summary>Loads the settings from the driver; null when there is no NVIDIA driver or GPU to talk to.</summary>
    INvidiaDrsSession? Open();
}

/// <param name="status">NvAPI_Status from nvapi_lite_common.h.</param>
internal sealed class NvidiaDrsException(string function, int status) : Exception($"{function}: {status}")
{
    internal const int InvalidUserPrivilege = -137;
    public int Status { get; } = status;
}

/// <summary>
/// Driver settings (DRS) of the base profile, the one behind "Global Settings" in the NVIDIA Control Panel, through nvapi64.dll.
/// Function ids and layouts come from NVIDIA's public NVAPI headers (nvapi_interface.h, nvapi.h).
/// </summary>
internal sealed unsafe class NvidiaDrs : INvidiaDrs
{
    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] // the driver installs it there; never load one from another folder
    internal static extern IntPtr QueryInterface(uint id);

    private const int Ok = 0, NotSupported = -104, EndEnumeration = -7, SettingNotFound = -160;

    private static IntPtr Function(uint id, string name) =>
        QueryInterface(id) is var pointer && pointer != IntPtr.Zero ? pointer : throw new NvidiaDrsException(name, -3); // NVAPI_NO_IMPLEMENTATION

    private static void Check(int status, string function)
    {
        if (status != Ok) throw new NvidiaDrsException(function, status);
    }

    public INvidiaDrsSession? Open()
    {
        if (!Environment.Is64BitProcess) return null;
        try
        {
            var initialize = QueryInterface(0x0150e828);
            // Every failure here means the same to the user: no NVIDIA GPU or driver that answers.
            if (initialize == IntPtr.Zero || ((delegate* unmanaged[Cdecl]<int>)initialize)() != Ok) return null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return null; }
        try { return new Session(); }
        catch
        {
            Unload();
            throw;
        }
    }

    private static void Unload()
    {
        if (QueryInterface(0xd22bdd7e) is var unload && unload != IntPtr.Zero) ((delegate* unmanaged[Cdecl]<int>)unload)();
    }

    /// <summary>NVDRS_SETTING_V1 as raw bytes: #pragma pack(4), names of 2048 UTF-16 units, value unions as large as a binary setting (4 + 4096).</summary>
    internal static class Layout
    {
        internal const int SettingId = 4 + 2048 * 2, SettingType = SettingId + 4, Location = SettingId + 8, IsCurrentPredefined = SettingId + 12,
            CurrentValue = SettingId + 20 + 4 + 4096, Size = CurrentValue + 4 + 4096;
        /// <summary>MAKE_NVAPI_VERSION(NVDRS_SETTING_V1, 1).</summary>
        internal const uint Version = Size | 1 << 16;
        internal const int DefaultProfileLocation = 3, BinaryMax = 4096, StringMax = 2047;
        /// <summary>NVDRS_PROFILE_V1: version, name, gpuSupport, isPredefined, numOfApps, numOfSettings.</summary>
        internal const int ProfileName = 4, ProfileSettingCount = 4 + 4096 + 4 + 4 + 4, ProfileSize = ProfileSettingCount + 4;
        internal const uint ProfileVersion = ProfileSize | 1 << 16;

        internal static byte[] ForWrite(uint id, uint value) => ForWrite(id, new DrsData(DrsType.Dword, value.ToString(CultureInfo.InvariantCulture)));

        /// <summary>The value must already be valid for its type; location 0 is this profile.</summary>
        internal static byte[] ForWrite(uint id, DrsData value)
        {
            var buffer = new byte[Size];
            BitConverter.TryWriteBytes(buffer, Version);
            BitConverter.TryWriteBytes(buffer.AsSpan(SettingId), id);
            BitConverter.TryWriteBytes(buffer.AsSpan(SettingType), (int)value.Type);
            var current = buffer.AsSpan(CurrentValue);
            switch (value.Type)
            {
                case DrsType.Dword:
                    BitConverter.TryWriteBytes(current, uint.Parse(value.Text, CultureInfo.InvariantCulture));
                    break;
                case DrsType.Binary:
                    var bytes = Convert.FromBase64String(value.Text);
                    BitConverter.TryWriteBytes(current, bytes.Length);
                    bytes.CopyTo(current[4..]); // throws when longer than the union
                    break;
                default:
                    if (value.Text.Length > StringMax) throw new ArgumentException("The string is too long for a driver setting.", nameof(value));
                    Encoding.Unicode.GetBytes(value.Text, current);
                    break;
            }
            return buffer;
        }

        /// <summary>Null when the setting is not a DWORD.</summary>
        internal static DrsValue? Parse(byte[] buffer) => BitConverter.ToInt32(buffer, SettingType) != (int)DrsType.Dword ? null
            : new DrsValue(BitConverter.ToUInt32(buffer, CurrentValue), IsUser(buffer));

        private static bool IsUser(ReadOnlySpan<byte> buffer) =>
            BitConverter.ToInt32(buffer[IsCurrentPredefined..]) == 0 && BitConverter.ToInt32(buffer[Location..]) != DefaultProfileLocation;

        internal static DrsEntry ParseEntry(ReadOnlySpan<byte> buffer)
        {
            var type = (DrsType)BitConverter.ToInt32(buffer[SettingType..]);
            var current = buffer[CurrentValue..];
            var data = type switch
            {
                DrsType.Dword => new DrsData(type, BitConverter.ToUInt32(current).ToString(CultureInfo.InvariantCulture)),
                DrsType.Binary when BitConverter.ToUInt32(current) <= BinaryMax => new DrsData(type, Convert.ToBase64String(current.Slice(4, BitConverter.ToInt32(current)))),
                DrsType.String or DrsType.WString => new DrsData(type, Text(current)),
                _ => null
            };
            return new(BitConverter.ToUInt32(buffer[SettingId..]), Text(buffer[4..]), data, IsUser(buffer));
        }

        /// <summary>A NUL-terminated NvAPI_UnicodeString.</summary>
        internal static string Text(ReadOnlySpan<byte> bytes)
        {
            var characters = MemoryMarshal.Cast<byte, char>(bytes[..4096]);
            var end = characters.IndexOf('\0');
            return new string(end < 0 ? characters : characters[..end]);
        }
    }

    private sealed class Session : INvidiaDrsSession
    {
        private readonly IntPtr _session, _profile;

        internal Session()
        {
            IntPtr session, profile;
            Check(((delegate* unmanaged[Cdecl]<IntPtr*, int>)Function(0x0694d52e, "NvAPI_DRS_CreateSession"))(&session), "NvAPI_DRS_CreateSession");
            _session = session;
            try
            {
                Check(((delegate* unmanaged[Cdecl]<IntPtr, int>)Function(0x375dbd6b, "NvAPI_DRS_LoadSettings"))(session), "NvAPI_DRS_LoadSettings");
                Check(((delegate* unmanaged[Cdecl]<IntPtr, IntPtr*, int>)Function(0xda8466a0, "NvAPI_DRS_GetBaseProfile"))(session, &profile), "NvAPI_DRS_GetBaseProfile");
                _profile = profile;
            }
            catch
            {
                DestroySession();
                throw;
            }
        }

        public bool Supports(uint id)
        {
            const string name = "NvAPI_DRS_GetSettingNameFromId";
            var text = new byte[2048 * 2];
            fixed (byte* pointer = text)
            {
                var status = ((delegate* unmanaged[Cdecl]<uint, byte*, int>)Function(0xd61cbe6e, name))(id, pointer);
                if (status == SettingNotFound) return false;
                Check(status, name);
                return true;
            }
        }

        private byte[] ProfileInfo()
        {
            const string name = "NvAPI_DRS_GetProfileInfo";
            var buffer = new byte[Layout.ProfileSize];
            BitConverter.TryWriteBytes(buffer, Layout.ProfileVersion);
            fixed (byte* pointer = buffer)
                Check(((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, byte*, int>)Function(0x61cd6fd6, name))(_session, _profile, pointer), name);
            return buffer;
        }

        public string BaseProfileName => Layout.Text(ProfileInfo().AsSpan(Layout.ProfileName));

        public IReadOnlyList<DrsEntry> Entries()
        {
            const string name = "NvAPI_DRS_EnumSettings";
            const int page = 32;
            // The newer entry point, the one NVIDIA Profile Inspector calls: driver 616 leaves some stored settings out of the public one.
            var enumerate = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, uint*, byte*, int>)(QueryInterface(0xcfd6983e) is var newer && newer != IntPtr.Zero
                ? newer : Function(0xae3039da, name));
            var entries = new List<DrsEntry>();
            var buffer = new byte[page * Layout.Size];
            fixed (byte* pointer = buffer)
            {
                while (true)
                {
                    Array.Clear(buffer);
                    for (var i = 0; i < page; i++) BitConverter.TryWriteBytes(buffer.AsSpan(i * Layout.Size), Layout.Version);
                    uint count = page;
                    var status = enumerate(_session, _profile, (uint)entries.Count, &count, pointer);
                    if (status == EndEnumeration) break;
                    Check(status, name);
                    if (count is 0 or > page) break;
                    for (var i = 0; i < count; i++) entries.Add(Layout.ParseEntry(buffer.AsSpan(i * Layout.Size, Layout.Size)));
                }
            }
            return entries.DistinctBy(entry => entry.Id).ToList(); // driver 616 lists some twice
        }

        public DrsEntry? Get(uint id)
        {
            var buffer = new byte[Layout.Size];
            return TryGet(id, buffer) ? Layout.ParseEntry(buffer) : null;
        }

        private bool TryGet(uint id, byte[] buffer)
        {
            const string name = "NvAPI_DRS_GetSetting";
            BitConverter.TryWriteBytes(buffer, Layout.Version);
            fixed (byte* pointer = buffer)
            {
                var status = ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, byte*, int>)Function(0x73bf8338, name))(_session, _profile, id, pointer);
                // The public entry point does not see the settings left out above; the newer one takes the same structure.
                if (status == SettingNotFound)
                {
                    if (QueryInterface(0xea99498d) is var newer && newer != IntPtr.Zero)
                    {
                        BitConverter.TryWriteBytes(buffer, Layout.Version); // the failed call above clears the buffer
                        uint unused = 0;
                        if (((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, byte*, uint*, int>)newer)(_session, _profile, id, pointer, &unused) == Ok) return true;
                    }
                    return false;
                }
                Check(status, name);
                return true;
            }
        }

        public DrsValue Read(uint id)
        {
            var buffer = new byte[Layout.Size];
            if (!TryGet(id, buffer)) return new(null, false);
            return Layout.Parse(buffer) ?? throw new NvidiaDrsException("NvAPI_DRS_GetSetting", SettingNotFound);
        }

        public string GpuName
        {
            get
            {
                if (QueryInterface(0xe5ac921f) is var enumerate && enumerate == IntPtr.Zero) return string.Empty; // NvAPI_EnumPhysicalGPUs
                if (QueryInterface(0xceee8e9f) is var fullName && fullName == IntPtr.Zero) return string.Empty; // NvAPI_GPU_GetFullName
                IntPtr* cards = stackalloc IntPtr[64];
                int count;
                if (((delegate* unmanaged[Cdecl]<IntPtr*, int*, int>)enumerate)(cards, &count) != Ok || count < 1) return string.Empty;
                byte* name = stackalloc byte[64];
                return ((delegate* unmanaged[Cdecl]<IntPtr, byte*, int>)fullName)(cards[0], name) == Ok
                    ? Marshal.PtrToStringAnsi((IntPtr)name) ?? string.Empty : string.Empty;
            }
        }

        public void Write(uint id, uint value) => Set(Layout.ForWrite(id, value));

        public void Write(uint id, DrsData value) => Set(Layout.ForWrite(id, value));

        private void Set(byte[] setting)
        {
            fixed (byte* pointer = setting)
            {
                var status = ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, byte*, int>)Function(0x577dd202, "NvAPI_DRS_SetSetting"))(_session, _profile, pointer);
                // Driver 616 refuses some settings here (Ansel: not supported; the hidden ones: not found) but stores them through
                // the newer entry point that NVIDIA Profile Inspector calls. It is not in the public headers, so it is only the second try.
                if (status is NotSupported or SettingNotFound && QueryInterface(0x8a2cf5f5) is var newer && newer != IntPtr.Zero)
                {
                    BitConverter.TryWriteBytes(setting, Layout.Version);
                    status = ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, byte*, uint, uint, int>)newer)(_session, _profile, pointer, 0, 0);
                }
                Check(status, "NvAPI_DRS_SetSetting");
            }
        }

        public void Delete(uint id)
        {
            const string name = "NvAPI_DRS_DeleteProfileSetting";
            var status = ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, int>)Function(0xe4a26362, name))(_session, _profile, id);
            // The hidden settings are not found here; the newer entry point removes them.
            if (status == SettingNotFound && QueryInterface(0xd20d29df) is var newer && newer != IntPtr.Zero)
                status = ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, int>)newer)(_session, _profile, id);
            if (status != SettingNotFound) Check(status, name); // not stored: already the driver's own value
        }

        public void Save() => Check(((delegate* unmanaged[Cdecl]<IntPtr, int>)Function(0xfcbc7e14, "NvAPI_DRS_SaveSettings"))(_session), "NvAPI_DRS_SaveSettings");

        private void DestroySession()
        {
            if (QueryInterface(0xdad9cff8) is var destroy && destroy != IntPtr.Zero) ((delegate* unmanaged[Cdecl]<IntPtr, int>)destroy)(_session);
        }

        public void Dispose()
        {
            DestroySession();
            Unload();
        }
    }
}
