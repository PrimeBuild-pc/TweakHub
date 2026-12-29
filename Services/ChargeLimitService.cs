using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using TweakHub.Localization;

namespace TweakHub.Services;

public enum LaptopVendor { Other, Hp, Dell, Asus, Lenovo }

public enum ChargeLimitStatus { Supported, NeedsAdministrator, PasswordSet, Unsupported }

/// <summary>A charging mode the firmware offers. <see cref="Id"/> is what the vendor interface understands.</summary>
public sealed record ChargeMode(string Id)
{
    public string Label => Describe(Id);
    public override string ToString() => Label;

    /// <summary>True when the battery stops before it is full.</summary>
    public bool Limits => Id == ChargeLimitService.Conservation || Percent(Id) is < 100 || IsHpMaximum || Window is { Stop: < 100 };

    // "Maximize my battery health" on older models, "Maximize Battery Health Management" on current ones.
    private bool IsHpMaximum => Id.StartsWith("Maximize", StringComparison.OrdinalIgnoreCase);

    internal (int Start, int Stop)? Window =>
        Id.Split(':', '-') is ["Custom", var start, var stop] && int.TryParse(start, out var from) && int.TryParse(stop, out var to) ? (from, to) : null;

    private static int? Percent(string id) => int.TryParse(id, out var value) ? value : null;

    private static string Describe(string id)
    {
        var mode = new ChargeMode(id);
        if (mode.Window is { } window) return L.Format("Battery:ModeWindow", window.Start, window.Stop);
        if (mode.IsHpMaximum) return L.Get("Battery:ModeHpHealth");
        if (Percent(id) is < 100 and var percent) return L.Format("Battery:ModeStop", percent);
        if (id == ChargeLimitService.Conservation) return L.Get("Battery:ModeConservation");
        if (id is "100" or "Standard" or ChargeLimitService.Normal || id.StartsWith("Minimize", StringComparison.OrdinalIgnoreCase)) return L.Get("Battery:ModeFull");
        if (id == "Adaptive" || id.StartsWith("Let HP", StringComparison.OrdinalIgnoreCase)) return L.Get("Battery:ModeAdaptive");
        return id;
    }
}

public sealed record ChargeLimitState(LaptopVendor Vendor, ChargeLimitStatus Status, IReadOnlyList<ChargeMode> Modes, ChargeMode? Current);

/// <summary>
/// The charge limit lives in the laptop's firmware and Windows has no common way to set it, so each manufacturer
/// needs its own interface:
/// HP business models and Dell expose their BIOS settings through WMI, ASUS a WMI method, Lenovo IdeaPad and Legion
/// the Energy Management driver. HP's own modes do not always stop at a level, so <see cref="HpChargePause"/> does that. Reads run as the user where the firmware allows it; writes always ask for UAC.
/// </summary>
public sealed class ChargeLimitService
{
    internal const string Conservation = "Conservation", Normal = "Normal", RapidCharge = "RapidCharge";
    private const string HpSetting = "Battery Health Manager";

    public static ChargeLimitService Instance { get; } = new(AppDataPath.UndoPath);

    private readonly string _path;
    private readonly Func<string, bool, Task<PowerShellResult>> _run;
    public LaptopVendor Vendor { get; }

    internal ChargeLimitService(string dataPath, LaptopVendor? vendor = null, Func<string, bool, Task<PowerShellResult>>? run = null)
    {
        _path = Path.Combine(dataPath, "charge-limit-backup.json");
        // Longer than the two minutes a UAC prompt stays open: a late approval must not be cut off during the write.
        _run = run ?? ((script, elevated) => PowerShellService.Instance.ExecuteScriptAsync(script, elevated, TimeSpan.FromMinutes(4)));
        Vendor = vendor ?? ParseVendor(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer", null) as string);
    }

    internal static LaptopVendor ParseVendor(string? manufacturer) => manufacturer?.Trim().ToUpperInvariant() switch
    {
        "HP" or "HEWLETT-PACKARD" => LaptopVendor.Hp,
        { } name when name.StartsWith("DELL", StringComparison.Ordinal) || name == "ALIENWARE" => LaptopVendor.Dell,
        { } name when name.StartsWith("ASUS", StringComparison.Ordinal) => LaptopVendor.Asus,
        "LENOVO" => LaptopVendor.Lenovo,
        _ => LaptopVendor.Other
    };

    private sealed class Backup { public string? Original { get; set; } }

    public bool HasBackup => JsonStore.Load<Backup>(_path).Original is not null;

    private sealed record Reading(string? Status, string? Current, string[]? Modes, bool Password, uint? Raw, bool Pause = false);

    public async Task<ChargeLimitState> ReadAsync(bool elevated = false)
    {
        if (Vendor == LaptopVendor.Other) return Unsupported;
        var result = await _run(BuildReadScript(Vendor), elevated);
        // Asked for administrator and refused: the check can be tried again.
        return result.Success ? Interpret(Vendor, result.Output) : elevated ? Unsupported with { Status = ChargeLimitStatus.NeedsAdministrator } : Unsupported;
    }

    private ChargeLimitState Unsupported => new(Vendor, ChargeLimitStatus.Unsupported, [], null);

    internal static ChargeLimitState Interpret(LaptopVendor vendor, string output)
    {
        Reading? reading = null;
        // An elevated run returns its output line by line; the JSON itself never contains a line break.
        try { reading = JsonSerializer.Deserialize<Reading>(output.ReplaceLineEndings(string.Empty), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }); }
        catch (JsonException) { }
        if (reading?.Status == "admin") return new(vendor, ChargeLimitStatus.NeedsAdministrator, [], null);
        if (reading?.Status != "ok") return new(vendor, ChargeLimitStatus.Unsupported, [], null);

        var current = vendor == LaptopVendor.Lenovo ? reading.Raw is { } raw ? DecodeLenovo(raw) : null : reading.Current;
        if (vendor == LaptopVendor.Lenovo && current is null) return new(vendor, ChargeLimitStatus.Unsupported, [], null);
        // Pausing the charge needs neither the BIOS setting nor its password.
        var bios = reading.Pause && reading.Password ? [] : reading.Modes ?? [];
        if (reading.Pause && bios.Length == 0 && (current is null || new ChargeMode(current).Window is null)) current = "100";
        var modes = (vendor switch
        {
            LaptopVendor.Hp when reading.Pause => HpChargePause.Windows.Concat(bios.Length > 0 ? bios : ["100"]),
            LaptopVendor.Hp => bios,
            LaptopVendor.Dell => new[] { "Custom:50-80", "Custom:50-70", "Custom:50-60" }.Concat(new[] { "Adaptive", "Standard" }.Intersect(reading.Modes ?? [])),
            LaptopVendor.Asus => ["80", "60", "100"],
            _ => [Conservation, Normal]
        }).ToList();
        if (modes.Count == 0) return new(vendor, ChargeLimitStatus.Unsupported, [], null);
        // A value chosen in the vendor's own tool stays visible instead of being shown as something else.
        if (!string.IsNullOrEmpty(current) && !modes.Contains(current)) modes.Add(current);
        var list = modes.Select(mode => new ChargeMode(mode)).ToList();
        return new(vendor, reading.Password && !reading.Pause ? ChargeLimitStatus.PasswordSet : ChargeLimitStatus.Supported, list,
            list.FirstOrDefault(mode => mode.Id == current));
    }

    /// <summary>Writes the mode and reads it back from the firmware. Returns the new state, or the error.</summary>
    public async Task<(ChargeLimitState? State, string? Error)> ApplyAsync(ChargeLimitState state, string mode)
    {
        if (state.Status != ChargeLimitStatus.Supported) return (null, L.Get("Battery:LimitUnsupported"));
        var backup = JsonStore.Load<Backup>(_path);
        var first = backup.Original is null;
        if (first)
        {
            // ASUS firmware cannot be read: without MyASUS' saved value the factory state is a full charge.
            backup.Original = state.Current?.Id ?? "100";
            JsonStore.Save(_path, backup);
        }
        var result = await _run(BuildWriteScript(Vendor, mode, state.Current?.Id) + "\n" + BuildReadScript(Vendor), true);
        var updated = result.Success ? Interpret(Vendor, result.Output) : null;
        // ASUS confirms with the method's return value, which the write script checks.
        if (updated?.Current?.Id == mode || Vendor == LaptopVendor.Asus && updated?.Status == ChargeLimitStatus.Supported)
        {
            if (mode == backup.Original) JsonStore.Save(_path, new Backup());
            return (updated! with { Current = updated.Modes.FirstOrDefault(item => item.Id == mode) }, null);
        }
        if (first && !result.Success) JsonStore.Save(_path, new Backup());
        return (null, result.Success ? L.Get("Battery:LimitNotConfirmed") : result.Error.Trim());
    }

    public Task<(ChargeLimitState? State, string? Error)> RestoreAsync(ChargeLimitState state) =>
        JsonStore.Load<Backup>(_path).Original is { } original
            ? ApplyAsync(state, original)
            : Task.FromResult<(ChargeLimitState?, string?)>((null, L.Get("Tweaks:NoBackupAvailable")));

    // The driver answers in the other byte order. Bits as used by Lenovo Legion Toolkit (GPL-3.0).
    internal static string? DecodeLenovo(uint raw)
    {
        var bits = System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(raw);
        if ((bits & 1u << 17) != 0) return (bits & 1u << 26) != 0 ? RapidCharge : Normal;
        return (bits & 1u << 29) != 0 ? Conservation : null;
    }

    // Conservation and rapid charge exclude each other: the driver wants the active one switched off first.
    internal static int[] LenovoCodes(string mode, string? current) => mode switch
    {
        Conservation => current == RapidCharge ? [8, 3] : [3],
        RapidCharge => current == Conservation ? [5, 7] : [7],
        Normal => current == Conservation ? [5] : [8],
        _ => throw new ArgumentException(null, nameof(mode))
    };

    internal static string BuildReadScript(LaptopVendor vendor)
    {
        var body = vendor switch
        {
            LaptopVendor.Hp => $$"""
                $s = try { Get-CimInstance -Namespace root/HP/InstrumentedBIOS -ClassName HP_BIOSEnumeration -Filter "Name='{{HpSetting}}'" } catch { $failure = $_ }
                if ($s -and -not $s.IsReadOnly) {
                    $r.current = $s.CurrentValue
                    $r.modes = @($s.PossibleValues)
                }
                {{HpChargePause.Read}}
                # Without the BIOS mode the wrong original would be saved, so a denied read is not skipped.
                if (-not $r.current -and $failure -and ($failure.Exception.GetBaseException() -is [UnauthorizedAccessException] -or "$($failure.Exception.GetBaseException().NativeErrorCode)" -eq 'AccessDenied')) { throw $failure }
                if (-not $r.modes -and -not $r.pause) { if ($failure) { throw $failure } else { throw 'missing' } }
                if ($r.modes) { $r.password = [bool](Get-CimInstance -Namespace root/HP/InstrumentedBIOS -ClassName HP_BIOSPassword -Filter "Name='Setup Password'" | Where-Object { $_.IsSet }) }
                """,
            LaptopVendor.Dell => """
                $ns = 'root/dcim/sysman/biosattributes'
                $s = Get-CimInstance -Namespace $ns -ClassName EnumerationAttribute -Filter "AttributeName='PrimaryBattChargeCfg'"
                if (-not $s) { throw 'missing' }
                $r.modes = @($s.PossibleValue)
                if ($r.modes -notcontains 'Custom') { throw 'missing' }
                $r.current = [string]$s.CurrentValue
                if ($r.current -eq 'Custom') {
                    $start = Get-CimInstance -Namespace $ns -ClassName IntegerAttribute -Filter "AttributeName='CustomChargeStart'"
                    $stop = Get-CimInstance -Namespace $ns -ClassName IntegerAttribute -Filter "AttributeName='CustomChargeStop'"
                    $r.current = "Custom:$($start.CurrentValue)-$($stop.CurrentValue)"
                }
                $r.password = [bool](Get-CimInstance -Namespace root/dcim/sysman/wmisecurity -ClassName PasswordObject -Filter "NameId='Admin'" | Where-Object { $_.IsPasswordSet })
                """,
            LaptopVendor.Asus => $$"""
                $null = Get-CimClass -Namespace root/wmi -ClassName AsusAtkWmi_WMNB
                $value = (Get-ItemProperty -LiteralPath '{{AsusKey}}' -Name ChargingRate -ErrorAction SilentlyContinue).ChargingRate
                if ($value) { $r.current = [string]$value }
                """,
            _ => LenovoDriver + "\n$r.raw = [TweakHubEnergy]::Send(0xFF)"
        };
        return $$"""
        $r = @{ status = 'ok'; current = $null; modes = @(); password = $false; raw = $null }
        try {
        {{body}}
        } catch {
            $e = $_.Exception.GetBaseException()
            $denied = $e -is [UnauthorizedAccessException] -or "$($e.NativeErrorCode)" -eq 'AccessDenied' -or ($e -is [ComponentModel.Win32Exception] -and $e.NativeErrorCode -eq 5)
            $r = @{ status = $(if ($denied) { 'admin' } else { 'none' }) }
        }
        $r | ConvertTo-Json -Compress{{PowerShellService.AsciiJson}}
        """;
    }

    private const string AsusKey = @"HKLM:\SOFTWARE\ASUS\ASUS System Control Interface\AsusOptimization\ASUS Keyboard Hotkeys";

    internal static string BuildWriteScript(LaptopVendor vendor, string mode, string? current)
    {
        switch (vendor)
        {
            case LaptopVendor.Hp when new ChargeMode(mode).Window is { } pause:
                return HpChargePause.Install(pause.Start, pause.Stop);
            case LaptopVendor.Hp when mode == "100":
                return HpChargePause.Remove;
            case LaptopVendor.Hp:
                // The BIOS first: when it refuses, the limit in use stays.
                return $$"""
                    $i = Get-CimInstance -Namespace root/HP/InstrumentedBIOS -ClassName HP_BIOSSettingInterface
                    $code = (Invoke-CimMethod -InputObject $i -MethodName SetBIOSSetting -Arguments @{ Name = '{{HpSetting}}'; Value = {{PowerShellService.Literal(mode)}}; Password = '<utf-16/>' }).Return
                    if ($code -ne 0) { throw "HP BIOS: $code" }

                    """ + HpChargePause.Remove;
            case LaptopVendor.Dell:
                // 50 is the lowest start the BIOS accepts, so it never collides with the stop value while both change.
                var values = new ChargeMode(mode).Window is { } window
                    ? new[] { ("PrimaryBattChargeCfg", "Custom"), ("CustomChargeStart", "50"), ("CustomChargeStop", $"{window.Stop}"), ("CustomChargeStart", $"{window.Start}") }
                    : [("PrimaryBattChargeCfg", mode)];
                return "$i = Get-WmiObject -Namespace root/dcim/sysman/biosattributes -Class BIOSAttributeInterface\n" + string.Join("\n", values.Select(value =>
                    $"$code = $i.SetAttribute(0, 0, 0, '{value.Item1}', {PowerShellService.Literal(value.Item2)}).Status\nif ($code -ne 0) {{ throw \"Dell BIOS: $code\" }}"));
            case LaptopVendor.Asus:
                var percent = int.Parse(mode, System.Globalization.CultureInfo.InvariantCulture);
                if (percent is < 40 or > 100) throw new ArgumentOutOfRangeException(nameof(mode));
                // 0x00120057 is the battery limit device. MyASUS' own value makes its service apply the limit again after a restart.
                return $$"""
                    $i = Get-WmiObject -Namespace root/wmi -Class AsusAtkWmi_WMNB
                    $code = $i.DEVS(0x00120057, {{percent}}).result
                    if ($code -ne 1) { throw "ASUS firmware: $code" }
                    if (Test-Path -LiteralPath '{{AsusKey}}') { Set-ItemProperty -LiteralPath '{{AsusKey}}' -Name ChargingRate -Value {{percent}} -Type DWord }
                    """;
            case LaptopVendor.Lenovo:
                return LenovoDriver + "\n" + string.Join("\n", LenovoCodes(mode, current).Select(code => $"$null = [TweakHubEnergy]::Send({code})"))
                    + "\nStart-Sleep -Milliseconds 500";
            default:
                throw new ArgumentOutOfRangeException(nameof(vendor));
        }
    }

    private const string LenovoDriver = """
        if (-not ('TweakHubEnergy' -as [type])) { Add-Type -TypeDefinition @'
        using System; using System.ComponentModel; using System.Runtime.InteropServices; using Microsoft.Win32.SafeHandles;
        public static class TweakHubEnergy {
            [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
            [DllImport("kernel32.dll", SetLastError = true)]
            static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref uint input, int inputSize, out uint output, int outputSize, out int returned, IntPtr overlapped);
            public static uint Send(uint value) {
                using (var device = CreateFileW(@"\\.\EnergyDrv", 3, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero)) {
                    if (device.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                    uint output; int returned;
                    if (!DeviceIoControl(device, 0x831020F8, ref value, 4, out output, 4, out returned, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    return output;
                }
            }
        }
        '@ }
        """;
}
