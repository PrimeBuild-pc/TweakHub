using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TweakHub.Services;

/// <summary>The numbers are stored in the backup file: never reuse one.</summary>
internal enum AmdOption : uint
{
    AntiLag = 1, Chill, Boost, Sharpening, EnhancedSync, Vsync, FrameLimit, Tessellation, SuperResolution, FluidMotion, ShaderCache, Ulps
}

/// <param name="status">ADLX_RESULT from ADLXDefines.h.</param>
internal sealed class AdlxException(string function, int status) : Exception($"{function}: {status}");

/// <summary>The driver settings of one AMD graphics card. A change counts at once; there is nothing to save.</summary>
internal interface IAmdSession : IDisposable
{
    string GpuName { get; }
    /// <summary>Device instance id: a backup belongs to one card.</summary>
    string GpuId { get; }
    /// <summary>The limits Frame Rate Target Control accepts; null when the driver does not say.</summary>
    (int Min, int Max)? FrameLimitRange { get; }
    /// <summary>
    /// Everything needed to put the option back; null when this card or driver does not have it.
    /// FrameLimit: on, FPS. Tessellation: mode, level. Ulps: EnableUlps, EnableUlps_NA (-1 when missing).
    /// ShaderCache: 0 to 2, -1 when no value is stored. The others: one number.
    /// </summary>
    int[]? Read(AmdOption option);
    void Write(AmdOption option, int[] state);
}

internal interface IAmdDriver
{
    /// <summary>Null when there is no AMD card or its driver does not answer.</summary>
    IAmdSession? Open();
}

/// <summary>
/// Adrenalin's global graphics settings through ADLX, AMD's public interface (https://github.com/GPUOpen-LibrariesAndSDKs/ADLX),
/// and two values ADLX does not offer from the card's registry key.
/// </summary>
internal sealed unsafe class AmdDriver : IAmdDriver
{
    // Vtable slots from I3DSettings.h, I3DSettings1.h and ISystem.h of the ADLX SDK.
    private const int SystemGet3DSettings = 7, GpuType = 5, GpuName = 7, IsSupported = 3, IsEnabled = 4, GetMode = 5, SetMode = 6;
    private const int Discrete = 2; // GPUTYPE_DISCRETE

    public IAmdSession? Open()
    {
        if (!Environment.Is64BitProcess) return null;
        AdlxService.Gate.Enter();
        try
        {
            if (AdlxService.ADLXQueryFullVersion(out var version) == 0 && AdlxService.ADLXInitialize(version, out var system) == 0)
            {
                Session? session = null;
                try { session = Session.Create(system); }
                finally { if (session is null) AdlxService.ADLXTerminate(); }
                if (session is not null) return session; // leaves the gate when disposed
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
        catch
        {
            AdlxService.Gate.Exit();
            throw;
        }
        AdlxService.Gate.Exit();
        return null;
    }

    private static void Check(int status, string function)
    {
        if (status is not (0 or 1)) throw new AdlxException(function, status); // ADLX_OK, ADLX_ALREADY_ENABLED
    }

    private static IntPtr Get(IntPtr instance, int slot, string function)
    {
        IntPtr result;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)AdlxService.Slot(instance, slot))(instance, &result), function);
        return result;
    }

    private static int Number(IntPtr instance, int slot, string function)
    {
        int result = 0;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)AdlxService.Slot(instance, slot))(instance, &result), function);
        return result;
    }

    private static bool Flag(IntPtr instance, int slot, string function)
    {
        byte result = 0; // adlx_bool is a C++ bool
        Check(((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)AdlxService.Slot(instance, slot))(instance, &result), function);
        return result != 0;
    }

    private static void SetFlag(IntPtr instance, int slot, bool value, string function) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, byte, int>)AdlxService.Slot(instance, slot))(instance, value ? (byte)1 : (byte)0), function);

    private static void SetNumber(IntPtr instance, int slot, int value, string function) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, int, int>)AdlxService.Slot(instance, slot))(instance, value), function);

    private static string Text(IntPtr instance, int slot, string function) => Marshal.PtrToStringUTF8(Get(instance, slot, function)) ?? string.Empty;

    private sealed class Session : IAmdSession
    {
        private readonly IntPtr _gpu, _settings;
        public string GpuName { get; }
        public string GpuId { get; }

        private Session(IntPtr gpu, IntPtr settings)
        {
            (_gpu, _settings) = (gpu, settings);
            GpuName = Text(gpu, AmdDriver.GpuName, "Name");
            GpuId = Text(gpu, AdlxService.GpuPnpString, "PNPString");
        }

        // shortcut: only one card, the first discrete one or else the first; add a choice when somebody has two Radeon cards.
        internal static Session? Create(IntPtr system)
        {
            IntPtr list = IntPtr.Zero, chosen = IntPtr.Zero, settings = IntPtr.Zero;
            try
            {
                list = Get(system, AdlxService.SystemGetGpus, "GetGPUs");
                var count = ((delegate* unmanaged[Stdcall]<IntPtr, uint>)AdlxService.Slot(list, AdlxService.ListSize))(list);
                for (uint index = 0; index < count; index++)
                {
                    IntPtr gpu;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)AdlxService.Slot(list, AdlxService.ListAtGpu))(list, index, &gpu) != 0) continue;
                    var discrete = Number(gpu, GpuType, "Type") == Discrete;
                    if (chosen == IntPtr.Zero || discrete)
                    {
                        AdlxService.ReleaseInstance(chosen);
                        chosen = gpu;
                    }
                    else AdlxService.ReleaseInstance(gpu);
                    if (discrete) break;
                }
                if (chosen == IntPtr.Zero) return null;
                settings = Get(system, SystemGet3DSettings, "Get3DSettingsServices");
                var session = new Session(chosen, settings);
                chosen = settings = IntPtr.Zero; // the session releases them
                return session;
            }
            finally
            {
                AdlxService.ReleaseInstance(settings);
                AdlxService.ReleaseInstance(chosen);
                AdlxService.ReleaseInstance(list);
            }
        }

        /// <summary>Runs with the option's ADLX interface, or returns the fallback when the card does not have the option.</summary>
        private T With<T>(AmdOption option, T fallback, Func<IntPtr, T> action)
        {
            var feature = Feature(option);
            if (feature == IntPtr.Zero) return fallback;
            try { return Flag(feature, IsSupported, $"{option}.IsSupported") ? action(feature) : fallback; }
            finally { AdlxService.ReleaseInstance(feature); }
        }

        private IntPtr Feature(AmdOption option)
        {
            IntPtr feature = IntPtr.Zero;
            if (option == AmdOption.FluidMotion)
            {
                IntPtr newer; // the driver may be older than this interface
                fixed (char* iid = "IADLX3DSettingsServices1")
                    if (((delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr*, int>)AdlxService.Slot(_settings, AdlxService.QueryInterface))(_settings, iid, &newer) != 0) return IntPtr.Zero;
                try { return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)AdlxService.Slot(newer, 17))(newer, &feature) == 0 ? feature : IntPtr.Zero; }
                finally { AdlxService.ReleaseInstance(newer); }
            }
            if (option == AmdOption.SuperResolution) // for the whole system, not one card
                return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)AdlxService.Slot(_settings, 14))(_settings, &feature) == 0 ? feature : IntPtr.Zero;
            var slot = option switch
            {
                AmdOption.AntiLag => 3,
                AmdOption.Chill => 4,
                AmdOption.Boost => 5,
                AmdOption.Sharpening => 6,
                AmdOption.EnhancedSync => 7,
                AmdOption.Vsync => 8,
                AmdOption.FrameLimit => 9,
                AmdOption.Tessellation => 13,
                _ => throw new ArgumentOutOfRangeException(nameof(option))
            };
            return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)AdlxService.Slot(_settings, slot))(_settings, _gpu, &feature) == 0 ? feature : IntPtr.Zero;
        }

        public (int Min, int Max)? FrameLimitRange => With(AmdOption.FrameLimit, ((int, int)?)null, feature =>
        {
            int* range = stackalloc int[3]; // ADLX_IntRange: min, max, step
            Check(((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)AdlxService.Slot(feature, 5))(feature, range), "GetFPSRange");
            return (range[0], range[1]);
        });

        public int[]? Read(AmdOption option)
        {
            if (option is AmdOption.ShaderCache or AmdOption.Ulps)
            {
                using var adapter = OpenAdapter(false);
                return adapter is null ? null : ReadRegistry(adapter, option);
            }
            return With<int[]?>(option, null, feature => option switch
            {
                AmdOption.Vsync => [Number(feature, GetMode, "GetMode")],
                AmdOption.FrameLimit => [Flag(feature, IsEnabled, "IsEnabled") ? 1 : 0, Number(feature, 6, "GetFPS")],
                AmdOption.Tessellation => [Number(feature, 4, "GetMode"), Number(feature, 5, "GetLevel")],
                _ => [Flag(feature, IsEnabled, "IsEnabled") ? 1 : 0]
            });
        }

        public void Write(AmdOption option, int[] state)
        {
            if (option is AmdOption.ShaderCache or AmdOption.Ulps)
            {
                using var adapter = OpenAdapter(true) ?? throw new System.IO.IOException(GpuId);
                WriteRegistry(adapter, option, state);
                return;
            }
            if (!With(option, false, feature =>
            {
                switch (option)
                {
                    case AmdOption.Vsync:
                        SetNumber(feature, SetMode, state[0], "SetMode");
                        break;
                    case AmdOption.FrameLimit:
                        if (Number(feature, 6, "GetFPS") != state[1])
                        {
                            // The value can only be set while the limit is on; it goes off again below when it was off.
                            SetFlag(feature, 7, true, "SetEnabled");
                            SetNumber(feature, 8, state[1], "SetFPS");
                        }
                        SetFlag(feature, 7, state[0] != 0, "SetEnabled");
                        break;
                    case AmdOption.Tessellation:
                        if (state[1] > 0 && Number(feature, 5, "GetLevel") != state[1])
                        {
                            SetNumber(feature, 6, AmdSettingsService.TessellationOverride, "SetMode");
                            SetNumber(feature, 7, state[1], "SetLevel");
                        }
                        SetNumber(feature, 6, state[0], "SetMode");
                        break;
                    case AmdOption.Boost or AmdOption.Sharpening:
                        SetFlag(feature, 7, state[0] != 0, "SetEnabled");
                        break;
                    case AmdOption.Chill:
                        SetFlag(feature, 8, state[0] != 0, "SetEnabled");
                        break;
                    default: // Anti-Lag, Enhanced Sync, Super Resolution, Fluid Motion Frames
                        SetFlag(feature, 5, state[0] != 0, "SetEnabled");
                        break;
                }
                return true;
            })) throw new AdlxException(option.ToString(), 12); // ADLX_NOT_SUPPORTED
        }

        /// <summary>The card's driver key, HKLM\SYSTEM\CurrentControlSet\Control\Class\{display}\NNNN.</summary>
        private RegistryKey? OpenAdapter(bool writable)
        {
            using var device = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{GpuId}");
            return device?.GetValue("Driver") is string { Length: > 0 } driver
                ? Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{driver}", writable) : null;
        }

        public void Dispose()
        {
            AdlxService.ReleaseInstance(_settings);
            AdlxService.ReleaseInstance(_gpu);
            AdlxService.ADLXTerminate();
            AdlxService.Gate.Exit();
        }
    }

    // Names and formats as read on an RX 6950 XT, driver 32.0.21045: EnableUlps is a DWORD and EnableUlps_NA the same digit
    // as text; UMD\ShaderCache is a digit in UTF-16 stored as binary, or as text once AMD Software has rewritten it.
    internal static int[]? ReadRegistry(RegistryKey adapter, AmdOption option)
    {
        if (option == AmdOption.Ulps)
            return adapter.GetValue("EnableUlps") is int ulps ? [ulps, Digit(adapter.GetValue("EnableUlps_NA")) ?? -1] : null;
        using var umd = adapter.OpenSubKey("UMD");
        if (umd is null) return null;
        var value = umd.GetValue("ShaderCache");
        return value is null ? [-1] : Digit(value) is { } digit ? [digit] : null;
    }

    internal static void WriteRegistry(RegistryKey adapter, AmdOption option, int[] state)
    {
        if (option == AmdOption.Ulps)
        {
            adapter.SetValue("EnableUlps", state[0], RegistryValueKind.DWord);
            if (state[1] >= 0) adapter.SetValue("EnableUlps_NA", state[1].ToString(), RegistryValueKind.String);
            return;
        }
        using var umd = adapter.OpenSubKey("UMD", writable: true) ?? throw new System.IO.IOException("UMD");
        if (state[0] < 0) umd.DeleteValue("ShaderCache", throwOnMissingValue: false);
        else if (umd.GetValue("ShaderCache") is string) umd.SetValue("ShaderCache", state[0].ToString(), RegistryValueKind.String);
        else umd.SetValue("ShaderCache", new byte[] { (byte)('0' + state[0]), 0 }, RegistryValueKind.Binary);
    }

    private static int? Digit(object? value) => value switch
    {
        byte[] { Length: 2 or 4 } bytes when bytes[0] is >= (byte)'0' and <= (byte)'9' && bytes[1..].All(other => other == 0) => bytes[0] - '0',
        string { Length: 1 } text when char.IsAsciiDigit(text[0]) => text[0] - '0',
        _ => null
    };
}
