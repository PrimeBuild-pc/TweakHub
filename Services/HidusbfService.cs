using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using TweakHub.Localization;

namespace TweakHub.Services;

/// <summary>Other: a hidusbf.sys TweakHub did not verify. Broken: devices still ask for a service that is gone.</summary>
internal enum HidusbfState { NotInstalled, Installed, Other, Broken, RestartPending }

/// <param name="Speed">Negotiated USB speed as in <see cref="UsbPortSpeed"/>; null when unknown.</param>
internal sealed record HidusbfDevice(string Id, string Name, bool Present, bool Filtered, int? Interval, int? Speed)
{
    public string RateText => Interval is not { } interval ? L.Get("Tools:HidusbfRateDefault")
        : HidusbfService.RateOf(interval, Speed) is { } rate ? $"{rate} Hz" : $"bInterval {interval}";
    public override string ToString() => $"{Name} · {Id.Split('\\').ElementAtOrDefault(1)}";
}

internal sealed record HidusbfStatus(HidusbfState State, IReadOnlyList<HidusbfDevice> Devices);

/// <summary>
/// Installs SweetLow's hidusbf without redistributing it: the "NoPatch" driver only, from one pinned commit, by hash.
/// The driver replaces bInterval in the endpoint descriptors of the devices that list it in LowerFilters.
/// </summary>
internal static class HidusbfService
{
    public const string ProjectUrl = "https://github.com/LordOfMice/hidusbf";
    internal const string DownloadUrl = "https://raw.githubusercontent.com/LordOfMice/hidusbf/8bfc7608d9a22e6adeaf35fb125d19da858af83a/hidusbf.zip";
    internal const string ZipHash = "F895C5935C6363AFA00B20557B6096CEF2B29DAA97C1B399DCEB85E5AF855229";
    internal const string DriverHash = "2F82CDEB36BDAA42EA1933A9B11F3B8E1BDB28E6D3E3DA7E65B4631B3375412D";
    // The other drivers in the archive patch Windows' USB drivers in memory and need memory integrity off.
    internal const string DriverEntry = "DRIVER/AMD64_AS/NoPatch/hidusbf.sys";
    private const int ZipSize = 616769;

    private const string Name = "hidusbf";
    private const string EnumPath = @"SYSTEM\CurrentControlSet\Enum";
    private const string ServiceKey = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + Name;
    private static readonly TimeSpan ScriptTimeout = TimeSpan.FromMinutes(3);
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromMinutes(2), MaxResponseContentBufferSize = ZipSize
    };

    public static bool IsSupported => RuntimeInformation.OSArchitecture == Architecture.X64;
    private static string DriverPath => SystemTools.System32(@"drivers\hidusbf.sys");

    public static Task<HidusbfStatus> ReadAsync() => Task.Run(() =>
    {
        var inventory = DeviceTree.ReadInventory();
        var byId = DeviceService.ById(inventory);
        var inputs = UsbService.BuildChains(inventory).Where(chain => chain.IsUsb)
            .ToDictionary(chain => chain.UsbDevice!.Id, chain => $"{chain.Name} ({chain.KindText})", StringComparer.OrdinalIgnoreCase);
        var filtered = FilteredDevices().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nodes = inputs.Keys.Union(filtered, StringComparer.OrdinalIgnoreCase)
            .Select(id => (Id: id, Device: byId.GetValueOrDefault(id))).ToList();
        var speeds = UsbSpeedService.Read(nodes.Where(node => node.Device is { Present: true, Address: > 0 })
            .Select(node => (node.Device!.Parent, node.Device.Address, node.Id)).ToList());
        var devices = nodes.Select(node => new HidusbfDevice(node.Id,
            inputs.GetValueOrDefault(node.Id) ?? node.Device?.DisplayName ?? node.Id,
            node.Device?.Present == true, filtered.Contains(node.Id),
            IntervalKey(node.Id) is { } key ? RegistryService.Instance.GetRegistryValue(key, "bInterval") as int? : null,
            node.Device is { } device ? speeds.GetValueOrDefault((device.Parent, device.Address))?.Speed : null)).ToList();

        using var service = Registry.LocalMachine.OpenSubKey(ServiceKey[(ServiceKey.IndexOf('\\') + 1)..]);
        var hash = File.Exists(DriverPath) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(DriverPath))) : null;
        using var session = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager");
        var deletePending = service?.GetValue("DeleteFlag") is 1
            || IsFileDeletePending(session?.GetValue("PendingFileRenameOperations") as string[]);
        return new HidusbfStatus(StateOf(service is not null, deletePending, hash, filtered.Count), devices);
    });

    // The service can go at once while the file waits for the restart: a reinstall in between would lose its driver.
    internal static bool IsFileDeletePending(string[]? operations) =>
        operations?.Any(path => path.EndsWith(@"\drivers\hidusbf.sys", StringComparison.OrdinalIgnoreCase)) == true;

    internal static HidusbfState StateOf(bool service, bool deletePending, string? driverHash, int filteredDevices) =>
        service && !deletePending ? driverHash == DriverHash ? HidusbfState.Installed : HidusbfState.Other
        : filteredDevices > 0 ? HidusbfState.Broken
        : deletePending ? HidusbfState.RestartPending : HidusbfState.NotInstalled;

    /// <summary>
    /// Rates the NoPatch driver can really reach. Low speed devices can only be slowed down without patching Windows;
    /// the author promises no overclock beyond 1000 Hz without patches, and nothing for SuperSpeed.
    /// </summary>
    internal static IReadOnlyList<int> Rates(int? speed) => speed switch
    {
        0 => [125, 62],
        1 or 2 => [1000, 500, 250, 125],
        _ => []
    };

    /// <summary>bInterval counts milliseconds at low and full speed, 2^(n-1) microframes of 125 µs at high speed.</summary>
    internal static int IntervalOf(int rate, int speed) =>
        !Rates(speed).Contains(rate) ? throw new ArgumentOutOfRangeException(nameof(rate))
        : speed == 2 ? (int)Math.Log2(8000 / rate) + 1 : 1000 / rate;

    internal static int? RateOf(int interval, int? speed) => speed switch
    {
        0 or 1 when interval is > 0 and <= 255 => 1000 / interval,
        2 when interval is > 0 and <= 16 => 8000 >> (interval - 1),
        _ => null
    };

    internal static string[] AddFilter(string[]? filters) =>
        filters?.Contains(Name, StringComparer.OrdinalIgnoreCase) == true ? filters : [.. filters ?? [], Name];

    private static string DeviceKey(string id) => $@"HKEY_LOCAL_MACHINE\{EnumPath}\{id}";

    private static string? IntervalKey(string id) =>
        RegistryService.Instance.GetRegistryValue(DeviceKey(id), "Driver") is string driver && Regex.IsMatch(driver, @"\A\{[0-9A-Fa-f-]{36}\}\\\d{4}\z")
            ? $@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Class\{driver}" : null;

    /// <summary>Every node that loads the filter, unplugged ones included: they would fail at the next connection.</summary>
    private static IEnumerable<string> FilteredDevices()
    {
        using var root = Registry.LocalMachine.OpenSubKey(EnumPath)!;
        foreach (var bus in root.GetSubKeyNames())
        {
            using var busKey = root.OpenSubKey(bus);
            foreach (var device in busKey?.GetSubKeyNames() ?? [])
            {
                using var deviceKey = busKey!.OpenSubKey(device);
                foreach (var instance in deviceKey?.GetSubKeyNames() ?? [])
                {
                    using var key = deviceKey!.OpenSubKey(instance);
                    if (key?.GetValue("LowerFilters") is string[] filters && filters.Contains(Name, StringComparer.OrdinalIgnoreCase))
                        yield return $@"{bus}\{device}\{instance}";
                }
            }
        }
    }

    internal static byte[] ExtractDriver(byte[] zip, string zipHash = ZipHash, string driverHash = DriverHash)
    {
        Verify(zip, zipHash);
        using var archive = new ZipArchive(new MemoryStream(zip));
        var entry = archive.GetEntry(DriverEntry) ?? throw new InvalidDataException(DriverEntry);
        using var driver = new MemoryStream();
        using (var stream = entry.Open()) stream.CopyTo(driver);
        Verify(driver.ToArray(), driverHash);
        return driver.ToArray();

        static void Verify(byte[] data, string expected)
        {
            if (!Convert.ToHexString(SHA256.HashData(data)).Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(L.Get("Tools:HidusbfHashMismatch"));
        }
    }

    /// <summary>Downloads, verifies and loads the driver once. No device uses it yet, so a refused driver breaks nothing.</summary>
    public static async Task InstallAsync()
    {
        if (!IsSupported) throw new PlatformNotSupportedException(L.Get("Tools:HidusbfUnsupported"));
        var driver = ExtractDriver(await Client.GetByteArrayAsync(DownloadUrl));
        var path = Path.Combine(AppDataPath.GetTemporaryDirectory(), $"{AppDataPath.TemporaryFilePrefix}{Guid.NewGuid():N}.sys");
        try
        {
            await File.WriteAllBytesAsync(path, driver);
            await RunAsync(BuildInstallScript(path));
        }
        finally { File.Delete(path); }
    }

    // The bytes are hashed again in the elevated process: the temporary file is writable by the user.
    internal static string BuildInstallScript(string source) => $$"""
        $bytes = [IO.File]::ReadAllBytes({{PowerShellService.Literal(source)}})
        $hash = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($bytes)).Replace('-', '')
        if ($hash -ne '{{DriverHash}}') { throw {{PowerShellService.Literal(L.Get("Tools:HidusbfHashMismatch"))}} }
        $sc = "$env:windir\System32\sc.exe"
        $target = "$env:windir\System32\drivers\hidusbf.sys"
        if (Test-Path -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\hidusbf') { throw 'The hidusbf service already exists.' }
        if ((Test-Path -LiteralPath $target) -and (Get-FileHash -LiteralPath $target).Hash -ne $hash) { throw "$target is a different file." }
        [IO.File]::WriteAllBytes($target, $bytes)
        $log = & $sc create hidusbf type= kernel start= demand error= normal binPath= System32\drivers\hidusbf.sys DisplayName= 'USB Mouse Rate Adjuster Lower Filter by SweetLow'
        $created = $LASTEXITCODE -eq 0
        if ($created) { $log = & $sc start hidusbf }
        if ($LASTEXITCODE -ne 0) {
            if ($created) { & $sc delete hidusbf | Out-Null }
            Remove-Item -LiteralPath $target -Force
            throw (($log | Where-Object { $_ }) -join ' ')
        }
        """;

    /// <summary>Adds the filter and the rate, restarts the device and checks the driver is in its stack; undoes everything otherwise.</summary>
    public static async Task ApplyAsync(HidusbfDevice device, int rate)
    {
        var interval = IntervalOf(rate, device.Speed ?? -1);
        var intervalKey = IntervalKey(device.Id) ?? throw new InvalidOperationException(L.Get("Tools:HidusbfNotActive"));
        var before = RegistryService.Instance.ReadValue(DeviceKey(device.Id), "LowerFilters");
        if (before.Value is not (null or string[])) throw new InvalidDataException("LowerFilters");
        var filters = before.Value as string[];
        List<RegistryValueChange> changes = [new(intervalKey, "bInterval", interval)];
        // Already filtered: a backup holding hidusbf could bring the filter back after the driver is gone.
        if (AddFilter(filters) is var wanted && wanted != filters)
            changes.Add(before with { Value = wanted, Kind = RegistryValueKind.MultiString });
        if (await RegistryService.Instance.ApplyValuesWithDetailsAsync(changes, before) is { } error)
            throw new InvalidOperationException(error);
        await ActivateOrUndoAsync(() => RunAsync(BuildActivateScript(device.Id)), () => RemoveAsync(device.Id));
    }

    // When Windows cannot restart the device for the new rate, it usually cannot for the undo either: say so.
    internal static async Task ActivateOrUndoAsync(Func<Task> activate, Func<Task<bool>> undo)
    {
        try { await activate(); }
        catch (Exception ex)
        {
            bool restart;
            try { restart = await undo(); }
            catch (Exception failure) { throw new InvalidOperationException($"{ex.Message}\n{failure.Message}", ex); }
            if (restart) throw new InvalidOperationException($"{ex.Message}\n{L.Get("Tools:HidusbfRestart")}", ex);
            throw;
        }
    }

    internal static string BuildActivateScript(string id) => $$"""
        $id = {{PowerShellService.Literal(id)}}
        $log = & "$env:windir\System32\pnputil.exe" /restart-device $id
        if ($LASTEXITCODE -ne 0) { throw (($log | Where-Object { $_ }) -join ' ') }
        for ($i = 0; $i -lt 20; $i++) {
            Start-Sleep -Milliseconds 500
            $device = Get-PnpDevice -InstanceId $id
            $stack = (Get-PnpDeviceProperty -InstanceId $id -KeyName DEVPKEY_Device_Stack).Data
            if ($device.Status -eq 'OK' -and $stack -contains '\Driver\hidusbf') { return }
        }
        throw {{PowerShellService.Literal(L.Get("Tools:HidusbfNotActive"))}}
        """;

    /// <summary>Takes one device back to its own rate. True when Windows must restart to finish.</summary>
    public static async Task<bool> RemoveAsync(string id)
    {
        var restart = await RunAsync(BuildRemoveScript([id]));
        await ForgetAsync([id]);
        return restart;
    }

    /// <summary>Removes the filter from every device, then the service and the file. True when Windows must restart to finish.</summary>
    public static async Task<bool> UninstallAsync()
    {
        var ids = FilteredDevices().ToList();
        var restart = await RunAsync(BuildRemoveScript([]) + UninstallServiceScript);
        await ForgetAsync(ids);
        return restart;
    }

    /// <summary>Restores bInterval, unused without the filter, and drops the backups the script has already satisfied.</summary>
    private static async Task ForgetAsync(IEnumerable<string> ids)
    {
        var registry = RegistryService.Instance;
        foreach (var id in ids)
        {
            if (IntervalKey(id) is { } key && registry.HasBackup(key, "bInterval"))
                await registry.RestoreValuesWithDetailsAsync([new(key, "bInterval", null)]);
            // Another program changed the list meanwhile: restoring the old one would drop its filter.
            if (registry.IsAtOriginal(DeviceKey(id), "LowerFilters") == true)
                await registry.RestoreValuesWithDetailsAsync([new(DeviceKey(id), "LowerFilters", null)]);
        }
    }

    /// <summary>
    /// Removes only hidusbf from LowerFilters, reads the registry back and restarts the connected devices. No id means
    /// every device. It throws before <see cref="UninstallServiceScript"/> if anything still names the driver.
    /// </summary>
    internal static string BuildRemoveScript(IReadOnlyCollection<string> ids, string hive = "LocalMachine", string control = @"SYSTEM\CurrentControlSet") => $$"""
        $only = @({{string.Join(", ", ids.Select(PowerShellService.Literal))}})
        $root = [Microsoft.Win32.Registry]::{{hive}}
        $enum = '{{control}}\Enum'
        $class = '{{control}}\Control\Class'
        $restart = $false
        function Get-Filtered {
            $enumKey = $root.OpenSubKey($enum)
            foreach ($bus in $enumKey.GetSubKeyNames()) {
                $busKey = $enumKey.OpenSubKey($bus)
                foreach ($device in $busKey.GetSubKeyNames()) {
                    $deviceKey = $busKey.OpenSubKey($device)
                    foreach ($instance in $deviceKey.GetSubKeyNames()) {
                        $key = $deviceKey.OpenSubKey($instance)
                        if (@($key.GetValue('LowerFilters')) -contains 'hidusbf') { "$bus\$device\$instance" }
                        $key.Dispose()
                    }
                    $deviceKey.Dispose()
                }
                $busKey.Dispose()
            }
        }
        $removed = @(Get-Filtered | Where-Object { $only.Count -eq 0 -or $only -contains $_ })
        foreach ($id in $removed) {
            $key = $root.OpenSubKey("$enum\$id", $true)
            [string[]]$rest = @($key.GetValue('LowerFilters') | Where-Object { $_ -ne 'hidusbf' })
            if ($rest.Count) { $key.SetValue('LowerFilters', $rest, 'MultiString') } else { $key.DeleteValue('LowerFilters') }
            $key.Dispose()
        }
        $left = @(Get-Filtered | Where-Object { $only.Count -eq 0 -or $only -contains $_ })
        if ($only.Count -eq 0) {
            $classKey = $root.OpenSubKey($class)
            if ($classKey) {
                foreach ($name in $classKey.GetSubKeyNames()) {
                    $key = $classKey.OpenSubKey($name)
                    if (@($key.GetValue('LowerFilters')) + @($key.GetValue('UpperFilters')) -contains 'hidusbf') { $left += "Class\$name" }
                    $key.Dispose()
                }
            }
        }
        if ($left.Count) { throw ({{PowerShellService.Literal(L.Get("Tools:HidusbfFilterRemains"))}} + ' ' + ($left -join ', ')) }
        foreach ($id in $removed) {
            if (-not (Get-PnpDevice -InstanceId $id -PresentOnly -ErrorAction SilentlyContinue)) { continue }
            & "$env:windir\System32\pnputil.exe" /restart-device $id | Out-Null
            if ($LASTEXITCODE -ne 0) { $restart = $true }
        }
        if ($restart) { 'RestartRequired' }

        """;

    // Windows cannot stop the driver while a device still runs it, or if no device ever did: it goes at the next start.
    internal const string UninstallServiceScript = """
        if (Test-Path -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\hidusbf') {
            $log = & "$env:windir\System32\sc.exe" delete hidusbf
            if ($LASTEXITCODE -notin 0, 1072) { throw (($log | Where-Object { $_ }) -join ' ') }
        }
        $target = "$env:windir\System32\drivers\hidusbf.sys"
        if (Test-Path -LiteralPath $target) {
            try { [IO.File]::Delete($target) } catch {
                Add-Type -Namespace TweakHub -Name PendingDelete -MemberDefinition '[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool MoveFileExW(string source, string target, int flags);'
                if (-not [TweakHub.PendingDelete]::MoveFileExW($target, [NullString]::Value, 4)) { throw }
                'RestartRequired'
            }
        }
        if (Test-Path -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\hidusbf') { 'RestartRequired' }
        """;

    private static async Task<bool> RunAsync(string script)
    {
        var result = await PowerShellService.Instance.ExecuteScriptAsync(script, requireAdministrator: true, ScriptTimeout);
        if (!result.Success) throw new InvalidOperationException(RegistryService.VerificationError(result));
        return result.Output.Contains("RestartRequired", StringComparison.Ordinal);
    }
}
