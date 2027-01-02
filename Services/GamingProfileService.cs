using System.Diagnostics;
using System.IO;
using System.Text.Json;
using TweakHub.Localization;

namespace TweakHub.Services;

public enum GamingItemKind { Service, Login, Task }

public enum GamingOutcome { StoppedNow, StartupChanged, AlreadyConfigured, Skipped, Failed, Restored, AlreadyRestored, Conflict }

/// <summary>One thing the profile may switch off. Identity is exact: names alone never select an entry.</summary>
public sealed record GamingCatalogItem(string Id, GamingItemKind Kind, string Identity, string Image, string Signer, bool UserScope, bool LiveStop, bool Prefix = false)
{
    /// <summary>The one trigger list, as Windows writes it, accepted for this task besides the usual schedules.</summary>
    public string? ExactTriggers { get; init; }
    /// <summary>The account a machine task runs as.</summary>
    public string TaskAccount { get; init; } = "S-1-5-18";
}

/// <summary>Preset null means eligible; otherwise the outcome it already has and the GamingReason key explaining it.</summary>
public sealed record GamingPlanItem(GamingCatalogItem Catalog, string Key, string DisplayName, GamingOutcome? Preset, string Reason,
    StartupEntry? Entry, OptionalService? Service)
{
    public bool NeedsAdministrator => Entry?.ToggleNeedsAdministrator ?? Catalog.Kind != GamingItemKind.Login;
    public string Impact => L.Get($"Security:GamingImpact{Catalog.Id}");
}

public sealed record GamingChange(string Key, string Id, GamingItemKind Kind, string Name, string Location, string ApprovedKey,
    bool WasRunning, bool Stopped, DateTime ChangedAt, string? Command = null, string? TaskDefinition = null);

public sealed record GamingResult(string Key, string DisplayName, GamingOutcome Outcome, string Detail);

public sealed record GamingReport(IReadOnlyList<GamingResult> Results, int ProcessesBefore, int ProcessesAfter)
{
    /// <summary>Changes that only take effect at the next sign-in or restart.</summary>
    public int Deferred => Results.Count(result => result.Outcome == GamingOutcome.StartupChanged);
}

/// <summary>Reversible "Gaming setup": switches off a fixed catalog of background services, logon entries and tasks, never stops anything else.</summary>
public sealed class GamingProfileService
{
    private const string RunKey = @"HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRunKey = @"HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private const string TaskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    internal static readonly IReadOnlyList<GamingCatalogItem> Catalog =
    [
        new("MapsBroker", GamingItemKind.Service, "MapsBroker", "", "", false, true),
        new("PcaSvc", GamingItemKind.Service, "PcaSvc", "", "", false, false),
        new("RetailDemo", GamingItemKind.Service, "RetailDemo", "", "", false, false),
        new("Discord", GamingItemKind.Login, "Discord", "Update.exe", "Discord", true, false),
        new("Steam", GamingItemKind.Login, "Steam", "steam.exe", "Valve", true, false),
        new("EpicGamesLauncher", GamingItemKind.Login, "EpicGamesLauncher", "EpicGamesLauncher.exe", "Epic Games", true, false),
        // Teams classic and the Maps update task: identities as listed by TBOK (see issue #206).
        new("TeamsClassic", GamingItemKind.Login, "com.squirrel.Teams.Teams", "Update.exe", "Microsoft", true, false),
        new("MapsUpdate", GamingItemKind.Task, SystemTriageService.MapsUpdateTask, "mapsupdatetask.dll", "Microsoft", false, false)
            { TaskAccount = "S-1-5-20" },
        new("EdgeAutoLaunch", GamingItemKind.Login, "MicrosoftEdgeAutoLaunch_", "msedge.exe", "Microsoft", true, false, true),
        new("CeipConsolidator", GamingItemKind.Task, @"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator", "wsqmcons.exe", "Microsoft", false, false),
        new("FeedbackDmClient", GamingItemKind.Task, @"\Microsoft\Windows\Feedback\Siuf\DmClient", "dmclient.exe", "Microsoft", false, false)
            { ExactTriggers = $"<Triggers xmlns=\"{TaskNamespace}\" />" },
        new("FeedbackDmClientScenario", GamingItemKind.Task, @"\Microsoft\Windows\Feedback\Siuf\DmClientOnScenarioDownload", "dmclient.exe", "Microsoft", false, false)
            { ExactTriggers = $"<Triggers xmlns=\"{TaskNamespace}\"><WnfStateChangeTrigger><StateName>7518BEA3390B8A41</StateName></WnfStateChangeTrigger></Triggers>" },
        new("ChromePehDaily", GamingItemKind.Task, @"\GoogleUserPEH\RunPlatformExperienceHelper_Daily", "platform_experience_helper.exe", "Google", true, false),
        new("ChromePehMetrics", GamingItemKind.Task, @"\GoogleUserPEH\RunPlatformExperienceHelper_Metrics", "platform_experience_helper.exe", "Google", true, false),
    ];

    public static GamingProfileService Instance { get; } = new(AppDataPath.UndoPath, OptionalServicesService.Instance);

    private readonly string _path;
    private readonly OptionalServicesService _optional;
    private readonly Func<string, bool, Task<PowerShellResult>> _run;
    private readonly Func<int> _processCount;
    private readonly Func<string, bool> _legacyManaged;
    private readonly string _userSid;

    internal GamingProfileService(string dataPath, OptionalServicesService optional, Func<string, bool, Task<PowerShellResult>>? run = null,
        Func<int>? processCount = null, Func<string, bool>? legacyManaged = null, string? userSid = null)
    {
        _path = Path.Combine(dataPath, "gaming-profile.json");
        _optional = optional;
        _run = run ?? ((script, elevated) => PowerShellService.Instance.ExecuteScriptAsync(script, elevated, TimeSpan.FromMinutes(3)));
        _processCount = processCount ?? CountProcesses;
        _legacyManaged = legacyManaged ?? OptionalServicesService.LegacyManaged;
        _userSid = userSid ?? PowerShellService.CurrentUserSid;
    }

    private Dictionary<string, GamingChange> LoadSnapshot() => JsonStore.Load<Dictionary<string, GamingChange>>(_path);

    public bool HasChanges => LoadSnapshot().Count > 0;

    public IReadOnlyList<GamingPlanItem> Plan(IReadOnlyList<StartupEntry> startup, IReadOnlyList<OptionalService> services) =>
        BuildPlan(startup, services, _legacyManaged, _optional.Backup, LoadSnapshot(), _userSid);

    private static int CountProcesses()
    {
        var all = Process.GetProcesses();
        try { return all.Length; }
        finally { foreach (var process in all) process.Dispose(); }
    }

    // ---- Plan: pure matching against the catalog -------------------------------------------------------------

    internal static IReadOnlyList<GamingPlanItem> BuildPlan(IReadOnlyList<StartupEntry> startup, IReadOnlyList<OptionalService> services,
        Func<string, bool> legacyManaged, Func<string, OptionalService?> optionalBackup, IReadOnlyDictionary<string, GamingChange> snapshot, string userSid)
    {
        var plan = new List<GamingPlanItem>();
        foreach (var item in Catalog)
        {
            var name = L.Get($"Security:GamingItem{item.Id}");
            if (item.Kind == GamingItemKind.Service)
            {
                if (services.FirstOrDefault(service => service.Name == item.Identity) is { Exists: true } service)
                    plan.Add(PlanService(item, name, service, legacyManaged, optionalBackup, snapshot));
                continue;
            }
            plan.AddRange(startup.Where(entry => Matches(item, entry)).Select(entry => PlanEntry(item, name, entry, userSid)));
        }
        return plan;
    }

    private static GamingPlanItem PlanService(GamingCatalogItem item, string name, OptionalService service, Func<string, bool> legacyManaged,
        Func<string, OptionalService?> optionalBackup, IReadOnlyDictionary<string, GamingChange> snapshot)
    {
        GamingPlanItem Plan(GamingOutcome? preset, string reason = "") => new(item, item.Id, name, preset, reason, null, service);
        if (legacyManaged(item.Identity)) return Plan(GamingOutcome.Skipped, "ManagedElsewhere");
        if (service.Start is 3 or 4) return Plan(GamingOutcome.AlreadyConfigured);
        if (service.Start != 2 || service.Delayed is not (null or 0 or 1)) return Plan(GamingOutcome.Skipped, "Unknown");
        // A backup this profile did not write belongs to Maintenance: leave the service to it.
        return optionalBackup(item.Identity) is not null && !snapshot.ContainsKey(item.Id) ? Plan(GamingOutcome.Skipped, "ManagedElsewhere") : Plan(null);
    }

    private static GamingPlanItem PlanEntry(GamingCatalogItem item, string name, StartupEntry entry, string userSid)
    {
        GamingPlanItem Plan(GamingOutcome? preset, string reason = "") =>
            new(item, item.Prefix ? $"{item.Id}:{entry.Name}" : item.Id, name, preset, reason, entry, null);
        var verified = !string.IsNullOrWhiteSpace(entry.Command)
            && string.Equals(Path.GetFileName(entry.Path), item.Image, StringComparison.OrdinalIgnoreCase)
            && entry.Trust == TrustState.Signed && entry.Signer.Contains(item.Signer, StringComparison.OrdinalIgnoreCase);
        if (!verified) return Plan(GamingOutcome.Skipped, "Unverified");
        if (item.Kind == GamingItemKind.Task)
        {
            if (!string.Equals(entry.TaskUserSid, TaskSid(item, userSid), StringComparison.OrdinalIgnoreCase))
                return Plan(GamingOutcome.Skipped, "OtherAccount");
            var scheduled = entry.Trigger.Split(", ").All(trigger => trigger is "Time" or "Daily" or "Weekly" or "Monthly" or "Logon");
            var exact = item.ExactTriggers is { } triggers && entry.TaskDefinition.Contains(triggers, StringComparison.Ordinal);
            if (entry.TaskDefinition.Length == 0 || !scheduled && !exact)
                return Plan(GamingOutcome.Skipped, "Unverified");
        }
        if (!entry.Enabled) return Plan(GamingOutcome.AlreadyConfigured);
        return entry.CanToggle ? Plan(null) : Plan(GamingOutcome.Skipped, "Unknown");
    }

    private static string TaskSid(GamingCatalogItem item, string userSid) => item.UserScope ? userSid : item.TaskAccount;

    private static bool Matches(GamingCatalogItem item, StartupEntry entry) => item.Kind == GamingItemKind.Login
        ? entry.Kind == "Run" && entry.Location == RunKey && entry.ApprovedKey.Length > 0 && NameMatches(item, entry.Name)
        : entry.Kind == "Task" && string.Equals(entry.Location + entry.Name, item.Identity, StringComparison.OrdinalIgnoreCase);

    private static bool NameMatches(GamingCatalogItem item, string name) => item.Prefix
        ? name.StartsWith(item.Identity, StringComparison.OrdinalIgnoreCase)
        : name.Equals(item.Identity, StringComparison.OrdinalIgnoreCase);

    // ---- Scripts ---------------------------------------------------------------------------------------------

    private static string Q(string value) => PowerShellService.Literal(value);

    // One try/catch per item: a failure is reported for that item and the batch goes on. The flag is Stopped (apply) or Changed (restore).
    // Dot-sourced so $done/$note stay visible; Out-Null drops tool output such as sc.exe's "[SC] ... SUCCESS", which broke the JSON.
    internal static string Block(string key, string flag, string body) => $$"""
        $done = $false; $note = ''
        try {
        . {
        {{body}}
        } | Out-Null
            $out += [pscustomobject]@{ Key = {{Q(key)}}; Ok = $true; {{flag}} = $done; Note = $note; Error = '' }
        } catch { $out += [pscustomobject]@{ Key = {{Q(key)}}; Ok = $false; {{flag}} = $false; Note = ''; Error = $_.Exception.Message } }
        """;

    internal static string Script(IEnumerable<string> blocks) =>
        "$ErrorActionPreference = 'Stop'\n$out = @()\n" + string.Join("\n", blocks) + "\n@($out) | ConvertTo-Json -Compress" + PowerShellService.AsciiJson;

    private static StartupEntry LoginEntry(GamingChange change) =>
        new("Run", change.Name, "", change.Location, "") { ApprovedKey = change.ApprovedKey };

    private static StartupEntry TaskEntry(GamingChange change) => new("Task", change.Name, "", change.Location, "");

    private static string StateOf(GamingChange change) =>
        $"$key = Get-Item -LiteralPath {Q(change.ApprovedKey)} -ErrorAction SilentlyContinue; $state = if ($key) {{ $key.GetValue({Q(change.Name)}) }}";

    private string ApplyBody(GamingPlanItem item, GamingChange change)
    {
        switch (item.Catalog.Kind)
        {
            case GamingItemKind.Login:
                return $$"""
                    $value = [string](Get-Item -LiteralPath {{Q(change.Location)}}).GetValue({{Q(change.Name)}})
                    if ($value -cne {{Q(change.Command!)}}) { throw 'The startup command changed.' }
                    {{SystemTriageService.BuildToggleScript(LoginEntry(change), false)}}
                    {{StateOf(change)}}
                    if (-not $state -or -not ($state[0] -band 1)) { throw 'The change was not applied.' }
                    """;
            case GamingItemKind.Task:
                return $$"""
                    {{SystemTriageService.TaskScheduler(TaskEntry(change))}}$task = $folder.GetTask({{Q(change.Name)}})
                    {{MatchTaskIdentity(change, item.Catalog)}}
                    if (-not $match) { throw 'The task definition changed.' }
                    $task.Enabled = $false
                    if ($task.Enabled) { throw 'The change was not applied.' }
                    """;
            default:
                var body = OptionalServicesService.BuildScript(change.Name, 3, item.Service!.Delayed);
                if (!item.Catalog.LiveStop || item.Service.Status != "Running") return body;
                // Checked again right before stopping; dependents are never stopped.
                return body + $$"""

                    $service = Get-Service -Name {{Q(change.Name)}}
                    if ($service.Status -eq 'Running') {
                        if (@($service.DependentServices | Where-Object { $_.Status -ne 'Stopped' }).Count) { $note = 'DependentsRunning' }
                        {{(item.Catalog.Id == "MapsBroker" ? "elseif (Get-Process -Name Maps -ErrorAction SilentlyContinue) { $note = 'FeatureInUse' }" : "")}}
                        else { try { $service.Stop(); $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(20)); $done = $true } catch { } }
                    }
                    """;
        }
    }

    private string MatchTaskIdentity(GamingChange change, GamingCatalogItem catalog) => $$"""
        {{SystemTriageService.TaskIdentityFunction}}
        $identity = ReadTaskIdentity $task
        $match = $false
        $actions = $task.Definition.Actions
        if ($actions.Count -eq 1) {
            $action = $actions.Item(1)
            $command = if ($action.Type -eq 0) { ('"{0}" {1}' -f $action.Path, $action.Arguments).Trim() } elseif ($action.Type -eq 5) { [string]$action.ClassId }
            $match = $command -ceq {{Q(change.Command ?? "")}} -and
                $identity.Sid -eq {{Q(TaskSid(catalog, _userSid))}}
            {{(string.IsNullOrEmpty(change.TaskDefinition) ? "" : $"$match = $match -and ($identity.Definition -ceq {Q(change.TaskDefinition)})")}}
        }
        """;

    // Leave tasks with changed identities disabled.
    private string RestoreBody(GamingChange change, OptionalService? backup)
    {
        switch (change.Kind)
        {
            case GamingItemKind.Login:
                return $$"""
                    {{StateOf(change)}}
                    if ($state -and ($state[0] -band 1)) {
                        $key = Get-Item -LiteralPath {{Q(change.Location)}} -ErrorAction SilentlyContinue
                        if (-not $key -or -not {{Q(change.Command ?? "")}} -or [string]$key.GetValue({{Q(change.Name)}}) -cne {{Q(change.Command ?? "")}}) { $note = 'Replaced' }
                        else {
                            {{SystemTriageService.BuildToggleScript(LoginEntry(change), true)}}
                            if ((Get-Item -LiteralPath {{Q(change.ApprovedKey)}}).GetValue({{Q(change.Name)}})[0] -band 1) { throw 'The change was not applied.' }
                            $done = $true
                        }
                    }
                    """;
            case GamingItemKind.Task:
                return $$"""
                    $task = $null
                    try { {{SystemTriageService.TaskScheduler(TaskEntry(change))}}$task = $folder.GetTask({{Q(change.Name)}}) } catch { }
                    if (-not $task) { $note = 'NotFound' }
                    elseif (-not $task.Enabled) {
                        {{MatchTaskIdentity(change, Catalog.Single(item => item.Id == change.Id))}}
                        if (-not $match) { $note = 'Replaced' }
                        else {
                            $task.Enabled = $true
                            if (-not $task.Enabled) { throw 'The change was not applied.' }
                            $done = $true
                        }
                    }
                    """;
            default:
                return (backup is null ? "" : OptionalServicesService.BuildScript(change.Name, backup.Start, backup.Delayed) + "\n")
                    + (change.Stopped ? $"Start-Service -Name {Q(change.Name)} -ErrorAction Stop\n" : "") + "$done = $true";
        }
    }

    private sealed record Row(bool Ok, bool Flag, string Note, string Error);

    /// <summary>Runs one script and maps its per-item rows; a script that failed as a whole fails every item in it.</summary>
    private async Task<Dictionary<string, Row>> RunAsync(IReadOnlyList<string> keys, bool elevated, IEnumerable<string> blocks, string flag)
    {
        var result = await _run(Script(blocks), elevated);
        var rows = new Dictionary<string, Row>();
        if (result.Success)
        {
            try
            {
                using var document = JsonDocument.Parse(result.Output);
                foreach (var item in JsonRead.Items(document.RootElement))
                    rows[JsonRead.Text(item, "Key")] = new(JsonRead.Bool(item, "Ok"), JsonRead.Bool(item, flag), JsonRead.Text(item, "Note"), JsonRead.Text(item, "Error"));
            }
            catch (JsonException) { }
        }
        var failure = result.Success ? Reason("Unknown") : string.IsNullOrWhiteSpace(result.Error) ? result.ExitCode.ToString() : result.Error.Trim();
        foreach (var key in keys) rows.TryAdd(key, new(false, false, "", failure));
        return rows;
    }

    private static string Reason(string key) => key.Length == 0 ? "" : L.Get($"Security:GamingReason{key}");

    private static GamingResult Res(string key, string name, GamingOutcome outcome, string detail = "") => new(key, name, outcome, detail);

    // ---- Apply -----------------------------------------------------------------------------------------------

    public async Task<GamingReport> ApplyAsync(IReadOnlyList<GamingPlanItem> selected)
    {
        var before = _processCount();
        var results = selected.Where(item => item.Preset is not null)
            .Select(item => Res(item.Key, item.DisplayName, item.Preset!.Value, Reason(item.Reason))).ToList();
        var scan = await _optional.ScanAsync();
        var work = new List<GamingPlanItem>();
        foreach (var item in selected.Where(item => item.Preset is null))
        {
            if (item.Catalog.Kind != GamingItemKind.Service) { work.Add(item); continue; }
            var now = scan.FirstOrDefault(service => service.Name == item.Catalog.Identity);
            if (now is { Exists: true, Start: 2 } && now.Delayed is null or 0 or 1) work.Add(item with { Service = now });
            else results.Add(Res(item.Key, item.DisplayName, GamingOutcome.Skipped, Reason("Changed")));
        }
        if (work.Count == 0) return new(results, before, _processCount());

        // The snapshot is on disk before the first script runs: a crash leaves something Restore can undo.
        var snapshot = LoadSnapshot();
        var prior = new Dictionary<string, GamingChange>(snapshot);
        var recorded = new HashSet<string>();
        var changes = work.ToDictionary(item => item.Key, item => item.Catalog.Kind switch
        {
            GamingItemKind.Service => new GamingChange(item.Key, item.Catalog.Id, item.Catalog.Kind, item.Catalog.Identity, "", "",
                item.Service!.Status == "Running", false, DateTime.Now),
            _ => new GamingChange(item.Key, item.Catalog.Id, item.Catalog.Kind, item.Entry!.Name, item.Entry.Location,
                item.Catalog.Kind == GamingItemKind.Login ? item.Entry.ApprovedKey : "", false, false, DateTime.Now, item.Entry.Command, item.Entry.TaskDefinition)
        });
        foreach (var item in work)
        {
            // Applying again keeps what only the first run saw: a service it stopped must still be restarted by Restore.
            snapshot[item.Key] = prior.TryGetValue(item.Key, out var first)
                ? changes[item.Key] with { WasRunning = first.WasRunning, Stopped = first.Stopped }
                : changes[item.Key];
            if (item.Service is { } service && _optional.Record(service)) recorded.Add(item.Key);
        }
        JsonStore.Save(_path, snapshot);

        var rows = new Dictionary<string, Row>();
        foreach (var (elevated, group) in new[] { false, true }.Select(elevated => (elevated, work.Where(item => (item.Catalog.Kind != GamingItemKind.Login) == elevated).ToList())))
        {
            if (group.Count == 0) continue;
            foreach (var (key, row) in await RunAsync(group.Select(item => item.Key).ToList(), elevated,
                group.Select(item => Block(item.Key, "Stopped", ApplyBody(item, changes[item.Key]))), "Stopped"))
                rows[key] = row;
        }

        // A service that was not changed must not stay "managed": drop what this run added. Failed logons and tasks stay, Restore treats them as in place.
        var failedServices = work.Where(item => item.Catalog.Kind == GamingItemKind.Service && !rows[item.Key].Ok).ToList();
        if (failedServices.Count > 0)
        {
            var after = await _optional.ScanAsync();
            foreach (var item in failedServices.Where(item => after.FirstOrDefault(service => service.Name == item.Catalog.Identity)?.Start == item.Service!.Start))
            {
                if (recorded.Contains(item.Key)) _optional.Forget(item.Catalog.Identity);
                if (prior.TryGetValue(item.Key, out var old)) snapshot[item.Key] = old; else snapshot.Remove(item.Key);
            }
        }
        foreach (var item in work.Where(item => rows[item.Key] is { Ok: true, Flag: true } && snapshot.ContainsKey(item.Key)))
            snapshot[item.Key] = snapshot[item.Key] with { Stopped = true };
        JsonStore.Save(_path, snapshot);

        foreach (var item in work)
        {
            var row = rows[item.Key];
            results.Add(!row.Ok ? Res(item.Key, item.DisplayName, GamingOutcome.Failed, row.Error)
                : Res(item.Key, item.DisplayName, row.Flag ? GamingOutcome.StoppedNow : GamingOutcome.StartupChanged, Reason(row.Note)));
        }
        return new(results, before, _processCount());
    }

    // ---- Restore ---------------------------------------------------------------------------------------------

    // The snapshot is a file the user can edit and Restore runs elevated: only exact catalog identities are accepted.
    private static GamingCatalogItem? Validate(GamingChange change)
    {
        var item = Catalog.FirstOrDefault(candidate => candidate.Id == change.Id && candidate.Kind == change.Kind);
        if (item is null) return null;
        return item.Kind switch
        {
            GamingItemKind.Task => string.Equals(change.Location + change.Name, item.Identity, StringComparison.OrdinalIgnoreCase) ? item : null,
            GamingItemKind.Service => change.Name == item.Identity && OptionalServicesService.CanManage(change.Name) ? item : null,
            _ => change.Location == RunKey && change.ApprovedKey == ApprovedRunKey && NameMatches(item, change.Name) ? item : null
        };
    }

    public async Task<GamingReport> RestoreAsync()
    {
        var before = _processCount();
        var snapshot = LoadSnapshot();
        var results = new List<GamingResult>();
        var items = new List<(GamingChange Change, string Name)>();
        foreach (var change in snapshot.Values)
        {
            if (Validate(change) is { } item) items.Add((change, L.Get($"Security:GamingItem{item.Id}")));
            else results.Add(Res(change.Key, change.Key, GamingOutcome.Skipped, Reason("Unverified")));
        }

        var blocks = new Dictionary<string, (string Block, bool Elevated)>();
        var backups = new Dictionary<string, OptionalService>();
        var services = items.Where(item => item.Change.Kind == GamingItemKind.Service).ToList();
        var scan = services.Count > 0 ? await _optional.ScanAsync() : [];
        foreach (var (change, name) in services)
        {
            var backup = _optional.Backup(change.Name);
            var now = scan.FirstOrDefault(service => service.Name == change.Name);
            if (now is not { Exists: true }) results.Add(Res(change.Key, name, GamingOutcome.AlreadyRestored, Reason("NotFound")));
            else if (backup is null || now.Start == backup.Start)
            {
                // A failed restart must leave enough information to retry.
                if (change.Stopped && now.Status != "Running")
                {
                    blocks[change.Key] = (Block(change.Key, "Changed", RestoreBody(change, null)), true);
                    if (backup is not null) backups[change.Key] = backup;
                }
                else
                {
                    if (backup is not null) _optional.Forget(change.Name);
                    results.Add(Res(change.Key, name, GamingOutcome.AlreadyRestored));
                }
            }
            else if (now.Start != 3) results.Add(Res(change.Key, name, GamingOutcome.Conflict)); // the user or a policy chose something else since
            else
            {
                try { blocks[change.Key] = (Block(change.Key, "Changed", RestoreBody(change, backup)), true); backups[change.Key] = backup; }
                catch (ArgumentException) { results.Add(Res(change.Key, name, GamingOutcome.Failed, Reason("Unknown"))); }
            }
        }
        foreach (var (change, _) in items.Where(item => item.Change.Kind != GamingItemKind.Service))
            blocks[change.Key] = (Block(change.Key, "Changed", RestoreBody(change, null)), change.Kind == GamingItemKind.Task);

        var rows = new Dictionary<string, Row>();
        foreach (var elevated in new[] { false, true })
        {
            var group = blocks.Where(block => block.Value.Elevated == elevated).ToList();
            if (group.Count == 0) continue;
            foreach (var (key, row) in await RunAsync(group.Select(block => block.Key).ToList(), elevated, group.Select(block => block.Value.Block), "Changed"))
                rows[key] = row;
        }

        var confirmed = rows.Any(row => backups.ContainsKey(row.Key) && row.Value.Ok) ? await _optional.ScanAsync() : scan;
        foreach (var (change, name) in items.Where(item => rows.ContainsKey(item.Change.Key)))
        {
            var row = rows[change.Key];
            if (backups.TryGetValue(change.Key, out var backup) && row.Ok)
            {
                // The backup is only dropped once a new scan shows the original mode back.
                if (confirmed.Any(service => service.Name == change.Name && service.Start == backup.Start))
                {
                    _optional.Forget(change.Name);
                    results.Add(Res(change.Key, name, GamingOutcome.Restored, Reason(row.Note)));
                }
                else results.Add(Res(change.Key, name, GamingOutcome.Failed, Reason("Unknown")));
            }
            else results.Add(!row.Ok ? Res(change.Key, name, GamingOutcome.Failed, row.Error)
                : row.Note == "Replaced" ? Res(change.Key, name, GamingOutcome.Conflict)
                : Res(change.Key, name, row.Flag ? GamingOutcome.Restored : GamingOutcome.AlreadyRestored, Reason(row.Note)));
        }

        foreach (var key in snapshot.Keys.Where(key => !results.Any(result => result.Key == key && result.Outcome == GamingOutcome.Failed)).ToList())
            snapshot.Remove(key);
        JsonStore.Save(_path, snapshot);
        return new(results, before, _processCount());
    }
}
