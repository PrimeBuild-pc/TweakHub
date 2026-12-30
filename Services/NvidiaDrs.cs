using System.Runtime.InteropServices;

namespace TweakHub.Services;

/// <summary>A setting as the driver reports it in the global profile.</summary>
/// <param name="IsUser">Chosen by somebody; false when it is the driver's own value (predefined, or not stored at all).</param>
internal readonly record struct DrsValue(uint? Value, bool IsUser);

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
    private static extern IntPtr QueryInterface(uint id);

    private const int Ok = 0, NotSupported = -104, SettingNotFound = -160;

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
        internal const int DwordType = 0, DefaultProfileLocation = 3;

        internal static byte[] ForWrite(uint id, uint value)
        {
            var buffer = new byte[Size];
            BitConverter.TryWriteBytes(buffer, Version);
            BitConverter.TryWriteBytes(buffer.AsSpan(SettingId), id);
            BitConverter.TryWriteBytes(buffer.AsSpan(CurrentValue), value); // type and location 0: DWORD, this profile
            return buffer;
        }

        /// <summary>Null when the setting is not a DWORD, which none of the settings used here should be.</summary>
        internal static DrsValue? Parse(byte[] buffer) => BitConverter.ToInt32(buffer, SettingType) != DwordType ? null
            : new DrsValue(BitConverter.ToUInt32(buffer, CurrentValue),
                BitConverter.ToInt32(buffer, IsCurrentPredefined) == 0 && BitConverter.ToInt32(buffer, Location) != DefaultProfileLocation);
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

        public DrsValue Read(uint id)
        {
            const string name = "NvAPI_DRS_GetSetting";
            var buffer = new byte[Layout.Size];
            BitConverter.TryWriteBytes(buffer, Layout.Version);
            fixed (byte* pointer = buffer)
            {
                var status = ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, byte*, int>)Function(0x73bf8338, name))(_session, _profile, id, pointer);
                if (status == SettingNotFound) return new(null, false);
                Check(status, name);
            }
            return Layout.Parse(buffer) ?? throw new NvidiaDrsException(name, SettingNotFound);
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

        public void Write(uint id, uint value)
        {
            fixed (byte* pointer = Layout.ForWrite(id, value))
            {
                var status = ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, byte*, int>)Function(0x577dd202, "NvAPI_DRS_SetSetting"))(_session, _profile, pointer);
                // Driver 616 refuses some settings (Ansel) here but stores them through the newer entry point that
                // NVIDIA Profile Inspector calls. It is not in the public headers, so it is only the second try.
                if (status == NotSupported && QueryInterface(0x8a2cf5f5) is var newer && newer != IntPtr.Zero)
                    status = ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, byte*, uint, uint, int>)newer)(_session, _profile, pointer, 0, 0);
                Check(status, "NvAPI_DRS_SetSetting");
            }
        }

        public void Delete(uint id)
        {
            const string name = "NvAPI_DRS_DeleteProfileSetting";
            var status = ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, int>)Function(0xe4a26362, name))(_session, _profile, id);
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
