using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security;
using Microsoft.Win32;

namespace TweakHub.Services;

/// <summary>Reads what RepairRules judges. Read-only: a source that fails or times out stays null.</summary>
internal static class RepairCollector
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(18);
    // One failing disk can log hundreds of events: the usual cap of 200 would leave every other System check unanswered.
    private const int Events = 5000;

    internal static async Task<RepairFacts> CollectAsync(IReadOnlyList<RepairCheck> checks, Action<RepairCheck> done, CancellationToken token)
    {
        var sources = new Dictionary<string, Task>();
        Task<T?> Source<T>(string name, Func<CancellationToken, Task<T?>> read)
        {
            if (!sources.TryGetValue(name, out var task)) sources[name] = task = Guard(read, token);
            return (Task<T?>)task;
        }
        Task<IncidentChannel?> System() => Source<IncidentChannel>("system", _ => Task.Run<IncidentChannel?>(
            () => WorkshopDiagnostics.WindowsEvents(RepairRules.EventDays, false, false, limit: Events)));
        Task<IncidentChannel?> Application() => Source<IncidentChannel>("application", _ => Task.Run<IncidentChannel?>(
            () => WorkshopDiagnostics.WindowsEvents(RepairRules.EventDays, false, true, limit: Events)));
        Task<IncidentChannel?> Updates() => Source<IncidentChannel>("updates", _ => Task.Run<IncidentChannel?>(
            () => WorkshopDiagnostics.WindowsEvents(RepairRules.EventDays, false, false, updates: true, limit: Events)));
        Task<DiskHealth[]?> Disks() => Source<DiskHealth[]>("disks", async stop => await WorkshopDiagnostics.DisksAsync(stop));
        Task<DeviceProblem[]?> Devices() => Source<DeviceProblem[]>("devices", async _ => Problems(await DeviceService.Instance.GetDevicesAsync()));
        Task<NetworkState?> Network() => Source<NetworkState>("network", async stop => await ReadNetworkAsync(stop));

        async Task Report(RepairCheck check)
        {
            Task[] needed = check switch
            {
                RepairCheck.BlueScreens or RepairCheck.Shutdowns or RepairCheck.Hardware or RepairCheck.Display => [System()],
                RepairCheck.AppCrashes => [Application()],
                RepairCheck.UpdateHistory => [Updates()],
                RepairCheck.Disks => [Disks(), System()],
                RepairCheck.Devices or RepairCheck.NetworkAdapters => [Devices()],
                RepairCheck.NetworkLink or RepairCheck.NetworkDns => [Network()],
                _ => []
            };
            await Task.WhenAll(needed);
            token.ThrowIfCancellationRequested();
            done(check);
        }

        await Task.WhenAll(checks.Select(Report).ToArray());
        bool Has(params RepairCheck[] any) => any.Any(checks.Contains);
        return new RepairFacts
        {
            System = Has(RepairCheck.BlueScreens, RepairCheck.Shutdowns, RepairCheck.Hardware, RepairCheck.Display, RepairCheck.Disks) ? await System() : null,
            Application = Has(RepairCheck.AppCrashes) ? await Application() : null,
            Updates = Has(RepairCheck.UpdateHistory) ? await Updates() : null,
            Disks = Has(RepairCheck.Disks) ? await Disks() : null,
            Devices = Has(RepairCheck.Devices, RepairCheck.NetworkAdapters) ? await Devices() : null,
            Network = Has(RepairCheck.NetworkLink, RepairCheck.NetworkDns) ? await Network() : null,
            Memory = PoolDiagnostics.Read().Counters,
            PendingRestart = Read(ReadPendingRestart),
            SystemDrive = Read(ReadSystemDrive),
            DisabledServices = Read(ReadDisabledServices),
            ChosenServices = Read(() => OptionalServicesService.Names.Where(OptionalServicesService.Instance.HasBackup).ToArray()) ?? [],
            NetworkServices = Has(RepairCheck.NetworkServices) ? Read(NetworkServices.Read) : null,
            Dumps = Has(RepairCheck.BlueScreens) ? Read(CountDumps) : null
        };
    }

    private static async Task<T?> Guard<T>(Func<CancellationToken, Task<T?>> read, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        stop.CancelAfter(Limit);
        try { return await read(stop.Token).WaitAsync(Limit, token); }
        catch (Exception) when (!token.IsCancellationRequested) { return default; }
    }

    private static T? Read<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { return default; }
    }

    private static DeviceProblem[] Problems(IReadOnlyList<PnpDeviceInfo> devices) => devices.Count == 0
        ? throw new InvalidOperationException()
        : devices.Where(device => device.Category == DeviceCategory.Problem)
            .Select(device => new DeviceProblem(device.DisplayName, device.Problem, device.Id)).ToArray();

    private static string[] ReadPendingRestart()
    {
        const string servicing = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\";
        string[] keys =
        [
            servicing + "RebootPending",
            servicing + "PackagesPending",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"
        ];
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        return keys.Where(path =>
        {
            using var key = machine.OpenSubKey(path);
            return key is not null;
        }).Select(path => @"HKLM\" + path).ToArray();
    }

    private static DriveSpace ReadSystemDrive()
    {
        var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        return new(drive.TotalFreeSpace, drive.TotalSize);
    }

    // shortcut: reads only the start type, so a service that fails to start is not seen.
    private static string[] ReadDisabledServices() => new[] { "wuauserv", "BITS", "CryptSvc", "Spooler", "GamingServices" }
        .Where(name =>
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
            return key?.GetValue("Start") is 4;
        }).ToArray();

    private static int? CountDumps()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var folder = new DirectoryInfo(Path.Combine(windows, "Minidump"));
        var full = File.Exists(Path.Combine(windows, "MEMORY.DMP")) ? 1 : 0;
        return full + (folder.Exists ? folder.GetFiles("*.dmp").Length : 0);
    }

    // The name looked up is the one Windows itself uses to test connectivity; nothing about the PC is sent.
    private static async Task<NetworkState> ReadNetworkAsync(CancellationToken token)
    {
        var gateways = NetworkInterface.GetAllNetworkInterfaces()
            .Where(nic => nic.OperationalStatus == OperationalStatus.Up && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(nic => nic.GetIPProperties().GatewayAddresses.Select(gateway => gateway.Address))
            .Where(address => !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any)).ToArray();
        if (gateways.Length == 0) return new(false, null, null);

        bool? replies = null;
        try
        {
            using var ping = new Ping();
            replies = (await ping.SendPingAsync(gateways[0], 1000).WaitAsync(token)).Status == IPStatus.Success;
        }
        catch (PingException) { }

        bool? resolves;
        try { resolves = (await Dns.GetHostAddressesAsync("dns.msftncsi.com", token).WaitAsync(TimeSpan.FromSeconds(5), token)).Length > 0; }
        catch (SocketException) { resolves = false; }
        catch (TimeoutException) { resolves = false; }
        return new(true, replies, resolves);
    }
}
