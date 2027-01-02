namespace TweakHub.Services;

internal enum RepairSymptom { Games, Crashes, Dropouts, Slow, Broken, Network, Update, Features, General }

internal enum RepairCheck { BlueScreens, Shutdowns, Hardware, Display, AppCrashes, Disks, Devices, Memory, PendingRestart, FreeSpace, NetworkLink, NetworkDns, NetworkServices, NetworkAdapters, UpdateHistory, Services }

internal enum FindingState { NoIssue, Suspected, Confirmed, NotChecked }

/// <summary>What the collectors read. Null means the source could not be read: it never counts as healthy.</summary>
internal sealed record RepairFacts
{
    public IncidentChannel? System { get; init; }
    public IncidentChannel? Application { get; init; }
    public IncidentChannel? Updates { get; init; }
    public DiskHealth[]? Disks { get; init; }
    public DeviceProblem[]? Devices { get; init; }
    public PoolCounters? Memory { get; init; }
    public string[]? PendingRestart { get; init; }
    public DriveSpace? SystemDrive { get; init; }
    public NetworkState? Network { get; init; }
    public string[]? DisabledServices { get; init; }
    /// <summary>Of those, the ones the user turned off in Security > Services: not a fault, and not to be undone.</summary>
    public string[] ChosenServices { get; init; } = [];
    public NetworkServiceState[]? NetworkServices { get; init; }
    public int? Dumps { get; init; }
}

internal sealed record DeviceProblem(string Name, int Code, string Id);
internal sealed record DriveSpace(long Free, long Total);
internal sealed record NetworkState(bool Connected, bool? GatewayReplies, bool? NameResolves);

/// <summary>Key names the explanation in Repair.resx (Find_Key); Evidence holds raw names and codes only.</summary>
internal sealed record RepairFinding(RepairCheck Check, FindingState State, string Key, object[] Args,
    string[] Evidence, int Count = 0, DateTimeOffset? Last = null)
{
    public string[] Chosen { get; init; } = [];
}

internal enum RepairActionKind { Advice, Section, Recording, Restart, Script }
internal enum RepairUndo { NothingChanges, Partly, No, Saved }

/// <summary>Supported: a finding points to it. Otherwise it is offered as an attempt, never as the fix.</summary>
internal sealed record RepairAction(string Id, RepairActionKind Kind, bool Supported,
    bool Restart = false, RepairUndo Undo = RepairUndo.NothingChanges);

internal static class RepairRules
{
    internal const int EventDays = 14;
    private const long GiB = 1024L * 1024 * 1024;
    private static readonly string[] UpdateServices = ["wuauserv", "BITS", "CryptSvc"];
    private static readonly string[] FeatureServices = ["Spooler", "GamingServices"];

    internal static RepairCheck[] Checks(RepairSymptom symptom) => symptom switch
    {
        RepairSymptom.Games => [RepairCheck.Display, RepairCheck.Hardware, RepairCheck.Disks, RepairCheck.Devices, RepairCheck.Memory, RepairCheck.FreeSpace, RepairCheck.PendingRestart],
        RepairSymptom.Crashes => [RepairCheck.BlueScreens, RepairCheck.Shutdowns, RepairCheck.Hardware, RepairCheck.Display, RepairCheck.AppCrashes, RepairCheck.Disks, RepairCheck.Devices, RepairCheck.Memory],
        RepairSymptom.Dropouts => [RepairCheck.Devices, RepairCheck.Hardware, RepairCheck.PendingRestart],
        RepairSymptom.Slow => [RepairCheck.Memory, RepairCheck.Disks, RepairCheck.FreeSpace, RepairCheck.PendingRestart],
        RepairSymptom.Broken => [RepairCheck.Disks, RepairCheck.AppCrashes, RepairCheck.Shutdowns, RepairCheck.FreeSpace, RepairCheck.PendingRestart],
        RepairSymptom.Network => [RepairCheck.NetworkLink, RepairCheck.NetworkDns, RepairCheck.NetworkServices, RepairCheck.NetworkAdapters, RepairCheck.Devices, RepairCheck.PendingRestart],
        RepairSymptom.Update => [RepairCheck.UpdateHistory, RepairCheck.Services, RepairCheck.PendingRestart, RepairCheck.FreeSpace, RepairCheck.Disks],
        RepairSymptom.Features => [RepairCheck.Services, RepairCheck.PendingRestart, RepairCheck.FreeSpace],
        _ => Enum.GetValues<RepairCheck>()
    };

    internal static RepairFinding[] Evaluate(RepairSymptom symptom, RepairFacts facts) =>
        Checks(symptom).Select(check => Evaluate(symptom, check, facts)).ToArray();

    private static RepairFinding Evaluate(RepairSymptom symptom, RepairCheck check, RepairFacts facts) => check switch
    {
        RepairCheck.BlueScreens => Events(check, facts.System, "EventBugcheck", FindingState.Confirmed,
            facts.Dumps is > 0 ? [$"{facts.Dumps} × *.dmp"] : []),
        RepairCheck.Shutdowns => Events(check, facts.System, "EventShutdown", FindingState.Suspected, []),
        RepairCheck.Hardware => Events(check, facts.System, "EventHardware", FindingState.Suspected, []),
        RepairCheck.Display => Events(check, facts.System, "EventDisplay", FindingState.Suspected, []),
        RepairCheck.AppCrashes => AppCrashes(facts.Application),
        RepairCheck.Disks => Disks(facts),
        RepairCheck.Devices => facts.Devices switch
        {
            null => NotChecked(check),
            { Length: 0 } => Fine(check, "Devices"),
            var problems => new(check, FindingState.Confirmed, "Devices", [problems.Length],
                problems.Select(device => $"{device.Name} · code {device.Code} · {device.Id}").ToArray(), problems.Length)
        },
        RepairCheck.Memory => Memory(facts.Memory),
        RepairCheck.PendingRestart => facts.PendingRestart switch
        {
            null => NotChecked(check),
            { Length: 0 } => Fine(check, "PendingRestart"),
            var markers => new(check, FindingState.Confirmed, "PendingRestart", [], markers)
        },
        RepairCheck.FreeSpace => FreeSpace(facts.SystemDrive),
        RepairCheck.NetworkLink => facts.Network switch
        {
            null => NotChecked(check),
            { Connected: false } => new(check, FindingState.Confirmed, "NetworkLink", [], []),
            // Many routers ignore pings, so a silent gateway is only shown as evidence.
            var network => Fine(check, "NetworkLink", network.GatewayReplies is { } replies ? [$"gateway ping: {(replies ? "reply" : "no reply")}"] : [])
        },
        RepairCheck.NetworkDns => facts.Network switch
        {
            { Connected: true, NameResolves: false } => new(check, FindingState.Suspected, "NetworkDns", [], ["dns.msftncsi.com"]),
            { Connected: true, NameResolves: true } => Fine(check, "NetworkDns", ["dns.msftncsi.com"]),
            _ => NotChecked(check)
        },
        RepairCheck.NetworkServices => JudgeNetworkServices(facts.NetworkServices),
        RepairCheck.NetworkAdapters => facts.Devices switch
        {
            null => NotChecked(check),
            // Windows sets up network adapters through NetSetupSvc; code 56 is that step not finishing. It can also be brief.
            var devices when devices.Where(device => device.Code == TweakHub.Services.NetworkServices.NetSetupProblem).ToArray() is { Length: > 0 } stuck =>
                new(check, FindingState.Confirmed, "NetworkAdapters", [stuck.Length], stuck.Select(device => $"{device.Name} · code {device.Code} · {device.Id}").ToArray(), stuck.Length),
            _ => Fine(check, "NetworkAdapters")
        },
        RepairCheck.UpdateHistory => Events(check, facts.Updates, "EventUpdate", FindingState.Suspected, []),
        RepairCheck.Services => Services(symptom, facts.DisabledServices, facts.ChosenServices),
        _ => NotChecked(check)
    };

    private static RepairFinding NotChecked(RepairCheck check, string key = "NotChecked") =>
        new(check, FindingState.NotChecked, key, [], []);

    private static RepairFinding Fine(RepairCheck check, string name, string[]? evidence = null) =>
        new(check, FindingState.NoIssue, "No" + name, [], evidence ?? []);

    private static RepairFinding Events(RepairCheck check, IncidentChannel? channel, string category, FindingState found, string[] extra)
    {
        if (channel is null) return NotChecked(check);
        var events = channel.Events.Where(entry => entry.Category == category).ToArray();
        // One unexpected shutdown writes both Kernel-Power 41 and EventLog 6008: count the fuller of the two.
        var count = category == "EventShutdown"
            ? events.GroupBy(entry => entry.Provider).Select(group => group.Count()).DefaultIfEmpty().Max()
            : events.Length;
        if (count == 0)
        {
            // A partial read cannot prove that nothing is there.
            if (channel.Failed) return NotChecked(check);
            if (channel.Truncated) return NotChecked(check, "LogTruncated");
            return new(check, FindingState.NoIssue, "No" + check, [EventDays], extra);
        }
        return new(check, found, check.ToString(), [count, EventDays], [.. extra, .. Lines(events)],
            count, events.Max(entry => entry.Time));
    }

    private static IEnumerable<string> Lines(IEnumerable<Incident> events) => events.OrderByDescending(entry => entry.Time).Take(10)
        .Select(entry => $"{entry.Time.LocalDateTime:g} · {entry.Provider} · {entry.Id}" + (entry.Component.Length > 0 ? $" · {entry.Component}" : ""));

    private static RepairFinding AppCrashes(IncidentChannel? channel)
    {
        const RepairCheck check = RepairCheck.AppCrashes;
        if (channel is null) return NotChecked(check);
        var events = channel.Events;
        var lines = events.GroupBy(entry => entry.Component.Length > 0 ? entry.Component : "?", StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count()).Take(8).Select(group => $"{group.Key} × {group.Count()}").ToArray();
        // An occasional crash is normal; three or more in two weeks is worth a look.
        if (events.Length >= 3)
            return new(check, FindingState.Suspected, "AppCrashes", [events.Length, EventDays], lines, events.Length, events.Max(entry => entry.Time));
        if (channel.Failed) return NotChecked(check);
        return new(check, FindingState.NoIssue, "NoAppCrashes", [events.Length, EventDays], lines);
    }

    private static RepairFinding Disks(RepairFacts facts)
    {
        const RepairCheck check = RepairCheck.Disks;
        var disks = facts.Disks ?? [];
        var unhealthy = disks.Where(disk => disk.Health.Length > 0 && disk.Health is not ("Healthy" or "Unknown")).ToArray();
        var errors = disks.Where(disk => disk.UncorrectedRead > 0 || disk.UncorrectedWrite > 0).ToArray();
        var events = facts.System?.Events.Where(entry => entry.Category == "EventDisk").ToArray() ?? [];
        string[] evidence = [.. disks.Select(disk => $"{disk.Name} · {disk.Health}" + (disk.Counters
            ? $" · uncorrected read {disk.UncorrectedRead ?? 0}, write {disk.UncorrectedWrite ?? 0}" : "")), .. Lines(events)];
        if (unhealthy.Length > 0)
            return new(check, FindingState.Confirmed, "DiskUnhealthy", [unhealthy.Length], evidence, unhealthy.Length);
        if (errors.Length > 0 || events.Length > 0)
            return new(check, FindingState.Suspected, "DiskErrors", [events.Length, EventDays], evidence, events.Length,
                events.Length > 0 ? events.Max(entry => entry.Time) : null);
        if (disks.Length == 0 || disks.Any(disk => disk.Health is "" or "Unknown") || facts.System is not { Failed: false, Truncated: false })
            return new(check, FindingState.NotChecked, "NotChecked", [], evidence);
        return new(check, FindingState.NoIssue, disks.All(disk => disk.Counters) ? "NoDisks" : "NoDisksNoCounters", [EventDays], evidence);
    }

    // shortcut: fixed thresholds on one reading; it cannot see a trend, which is what the recording is for.
    private static RepairFinding Memory(PoolCounters? memory)
    {
        const RepairCheck check = RepairCheck.Memory;
        if (memory is not { } now) return NotChecked(check);
        string[] evidence = [$"commit {now.CommitMiB:N0} / {now.CommitLimitMiB:N0} MiB", $"available {now.AvailableMiB:N0} MiB",
            $"nonpaged pool {now.NonpagedMiB:N0} MiB", $"paged pool {now.PagedMiB:N0} MiB"];
        if (now.CommitPercent >= 90 || now.AvailableMiB < 1024)
            return new(check, FindingState.Suspected, "MemoryFull", [Math.Round(now.CommitPercent), Math.Round(now.AvailableMiB)], evidence);
        if (now.NonpagedMiB > 2048)
            return new(check, FindingState.Suspected, "PoolLarge", [Math.Round(now.NonpagedMiB)], evidence);
        return Fine(check, "Memory", evidence);
    }

    private static RepairFinding FreeSpace(DriveSpace? drive)
    {
        const RepairCheck check = RepairCheck.FreeSpace;
        if (drive is not { Total: > 0 } space) return NotChecked(check);
        object[] args = [Math.Round((double)space.Free / GiB, 1), Math.Round(100d * space.Free / space.Total)];
        if (space.Free < 10 * GiB) return new(check, FindingState.Confirmed, "FreeSpace", args, []);
        if (space.Free * 10 < space.Total) return new(check, FindingState.Suspected, "FreeSpace", args, []);
        return new(check, FindingState.NoIssue, "NoFreeSpace", args, []);
    }

    private static RepairFinding Services(RepairSymptom symptom, string[]? disabled, string[] chosenByUser)
    {
        const RepairCheck check = RepairCheck.Services;
        if (disabled is null) return NotChecked(check);
        var relevant = symptom switch
        {
            RepairSymptom.Update => UpdateServices,
            RepairSymptom.Features => FeatureServices,
            _ => [.. UpdateServices, .. FeatureServices]
        };
        var found = disabled.Intersect(relevant, StringComparer.OrdinalIgnoreCase).ToArray();
        if (found.Length == 0) return Fine(check, "Services");
        var chosen = found.Intersect(chosenByUser, StringComparer.OrdinalIgnoreCase).ToArray();
        var faults = found.Except(chosen).ToArray();
        // Chosen on purpose still explains a printing problem, so that symptom gets it as its cause.
        var (state, key, named) = faults.Length > 0 ? (FindingState.Confirmed, "Services", faults)
            : (symptom == RepairSymptom.Features ? FindingState.Confirmed : FindingState.NoIssue, "ServicesByChoice", chosen);
        return new(check, state, key, [string.Join(", ", named)], named, named.Length) { Chosen = chosen };
    }

    private const string CannotUnlock = " · TweakHub cannot unlock it: ";

    private static RepairFinding JudgeNetworkServices(NetworkServiceState[]? services)
    {
        const RepairCheck check = RepairCheck.NetworkServices;
        // No key at all means the list could not be read, not that Windows has no network.
        if (services is null or { Length: 0 }) return NotChecked(check);
        var bad = services.Where(service => service.Disabled || service.Locked).ToArray();
        if (bad.Length == 0) return Fine(check, "NetworkServices");
        var names = string.Join(", ", bad.Select(service => service.Name));
        var evidence = bad.Select(service => $"{service.Name} · start {service.Start?.ToString() ?? "?"}" + (service.Locked ? " · registry key locked (Deny)" : "")
            + (service.Obstacle.Length > 0 ? CannotUnlock + service.Obstacle : "")).ToArray();
        // Said first: here the repair would fail, and the user needs to know why.
        if (bad.Where(service => service.Obstacle.Length > 0).Select(service => service.Name).ToArray() is { Length: > 0 } stuck)
            return new(check, FindingState.Confirmed, "NetworkServicesStuck", [string.Join(", ", stuck)], evidence, bad.Length);
        // A locked key is never a normal setting. Turning off only discovery, capture or Wi-Fi can be somebody's choice.
        if (bad.Any(service => service.Locked)) return new(check, FindingState.Confirmed, "NetworkServicesLocked", [names], evidence, bad.Length);
        return bad.Any(service => TweakHub.Services.NetworkServices.IsCore(service.Name))
            ? new(check, FindingState.Confirmed, "NetworkServices", [names], evidence, bad.Length)
            : new(check, FindingState.Suspected, "NetworkServicesOptional", [names], evidence, bad.Length);
    }

    internal static (RepairCheck Check, FindingState Before, FindingState After)[] Changes(RepairFinding[] before, RepairFinding[] after) =>
        after.Join(before, now => now.Check, old => old.Check, (now, old) => (now.Check, old.State, now.State))
            .Where(change => change.Item2 != change.Item3).ToArray();

    /// <summary>Safest first: look, record, restart, and only then the scripts.</summary>
    internal static RepairAction[] Actions(RepairSymptom symptom, IReadOnlyCollection<RepairFinding> findings)
    {
        bool Found(params RepairCheck[] checks) => findings.Any(finding =>
            finding.State is FindingState.Suspected or FindingState.Confirmed && checks.Contains(finding.Check));
        var actions = new List<RepairAction>();
        void Open(string section, bool supported) => actions.Add(new(section, RepairActionKind.Section, supported));
        void Record(string what, bool supported) => actions.Add(new(what, RepairActionKind.Recording, supported));
        void Script(string id, bool supported, bool restart = false, RepairUndo undo = RepairUndo.No) =>
            actions.Add(new(id, RepairActionKind.Script, supported, restart, undo));
        bool Is(params RepairSymptom[] symptoms) => symptom == RepairSymptom.General || symptoms.Contains(symptom);

        // A failing drive comes first: everything below, a long scan above all, can stress it.
        if (Found(RepairCheck.Disks)) actions.Add(new("backup", RepairActionKind.Advice, true));
        var unhealthy = findings.Any(finding => finding.Key == "DiskUnhealthy");

        if (Found(RepairCheck.FreeSpace) || Is(RepairSymptom.Games)) Open("cleanup", Found(RepairCheck.FreeSpace));
        if (Found(RepairCheck.Devices, RepairCheck.Display) || Is(RepairSymptom.Games, RepairSymptom.Dropouts))
            Open("devices", Found(RepairCheck.Devices, RepairCheck.Display));
        if (Is(RepairSymptom.Games, RepairSymptom.Dropouts)) Open("power", false);
        if (Is(RepairSymptom.Slow)) Open("startup", false);
        if (Found(RepairCheck.Disks, RepairCheck.Hardware, RepairCheck.Shutdowns, RepairCheck.BlueScreens))
            Open("diagnostics", true);
        if (Is(RepairSymptom.Slow, RepairSymptom.Games)) Record("memory", Found(RepairCheck.Memory));
        if (Is(RepairSymptom.Dropouts, RepairSymptom.Games)) Record("device", false);
        if (Found(RepairCheck.PendingRestart)) actions.Add(new("restart", RepairActionKind.Restart, true, Restart: true));

        if (Is(RepairSymptom.Features))
        {
            // The script sets the spooler to automatic: never offered against the user's own choice.
            if (!findings.Any(finding => finding.Chosen.Contains("Spooler")))
                Script("print-spooler-repair", findings.Any(finding => finding.Check == RepairCheck.Services && finding.Evidence.Contains("Spooler")));
            Script("onedrive-repair", false);
            Script("gaming-services-repair", findings.Any(finding => finding.Check == RepairCheck.Services && finding.Evidence.Contains("GamingServices")));
        }
        if (Is(RepairSymptom.Broken)) Script("microsoft-store-repair", false);
        if (Is(RepairSymptom.Update))
            Script("windows-update-reset", Found(RepairCheck.UpdateHistory), restart: true, RepairUndo.Partly);
        if (Is(RepairSymptom.Broken, RepairSymptom.Crashes, RepairSymptom.Update)) Script("dism-sfc-chkdsk", Found(RepairCheck.Disks) && !unhealthy);
        // Before the reset: Windows cannot rewrite keys that are still locked.
        if (findings.Any(finding => finding.Check == RepairCheck.NetworkServices && finding.State is FindingState.Confirmed or FindingState.Suspected
            && finding.Evidence.Any(line => !line.Contains(CannotUnlock)))) Script("network-services-repair", true, restart: true, RepairUndo.Saved);
        if (Is(RepairSymptom.Network)) Script("network-reset", Found(RepairCheck.NetworkDns), restart: true);
        // A general check has no symptom to justify an attempt: keep what the findings point to, plus the recordings.
        if (symptom == RepairSymptom.General)
            actions.RemoveAll(action => !action.Supported && action.Kind != RepairActionKind.Recording);
        return [.. actions];
    }
}
