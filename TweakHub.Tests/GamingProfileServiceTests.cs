using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class GamingProfileServiceTests
{
    private const string RunKey = @"HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private string _directory = null!;
    private List<(string Script, bool Elevated)> _scripts = null!;
    private List<OptionalService> _services = null!;
    private bool _failElevated;
    private bool _changed;
    private string _note = "";
    private OptionalServicesService _optional = null!;
    private GamingProfileService _gaming = null!;

    private const string CallerSid = "S-1-5-21-1-2-3-1001";

    [SetUp]
    public void SetUp()
    {
        _directory = Path.Combine(Path.GetTempPath(), "TweakHubGaming-" + Guid.NewGuid().ToString("N"));
        _scripts = [];
        _services = [new("MapsBroker", 2, 1, "Running", true), new("RetailDemo", 2, 0, "Stopped", true)];
        _failElevated = false;
        _changed = true;
        _note = "";
        _optional = new OptionalServicesService(_directory, () => Task.FromResult<IReadOnlyList<OptionalService>>(_services.ToList()),
            _ => throw new AssertionException("Gaming setup must not use Maintenance's runner"), _ => false);
        _gaming = new GamingProfileService(_directory, _optional, Run, () => 100, _ => false, CallerSid);
    }

    [TearDown] public void TearDown() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }

    private string SnapshotPath => Path.Combine(_directory, "gaming-profile.json");

    // A fake PowerShell: answers every item of a script as done, and applies the service mode the script asks for.
    private Task<PowerShellResult> Run(string script, bool elevated)
    {
        _scripts.Add((script, elevated));
        if (elevated && _failElevated) return Task.FromResult(new PowerShellResult { Success = false, Error = "denied" });
        var keys = Regex.Matches(script, @"Key = '([^']+)'").Select(match => match.Groups[1].Value).Distinct();
        var rows = keys.Select(key => new { Key = key, Ok = true, Stopped = false, Changed = _changed, Note = _note, Error = "" });
        for (var i = 0; i < _services.Count; i++)
        {
            var name = _services[i].Name;
            if (script.Contains($"config '{name}' start= demand")) _services[i] = _services[i] with { Start = 3 };
            else if (script.Contains($"config '{name}' start= delayed-auto") || script.Contains($"config '{name}' start= auto")) _services[i] = _services[i] with { Start = 2 };
        }
        return Task.FromResult(new PowerShellResult { Success = true, Output = JsonSerializer.Serialize(rows) });
    }

    private static StartupEntry Login(string name, string image, string signer, bool enabled = true) =>
        new("Run", name, $"\"C:\\Games\\{image}\" --silent", RunKey, @"C:\Games\" + image) { Trust = TrustState.Signed, Signer = signer, Enabled = enabled, ApprovedKey = ApprovedKey };

    private static StartupEntry Task_(string location, string name, string image, string signer, string sid = CallerSid) =>
        new("Task", name, $"\"C:\\Windows\\System32\\{image}\"", location, @"C:\Windows\System32\" + image) {
            Trust = TrustState.Signed, Signer = signer, User = @"PC\Lorenzo", TaskUserSid = sid, Trigger = "Daily",
            TaskDefinition = "<Triggers><CalendarTrigger /></Triggers>"
        };

    private IReadOnlyList<GamingPlanItem> Plan(IReadOnlyList<StartupEntry>? startup = null, bool legacy = false) =>
        GamingProfileService.BuildPlan(startup ?? [], _services, _ => legacy, _optional.Backup, JsonStore.Load<Dictionary<string, GamingChange>>(SnapshotPath), CallerSid);

    [Test]
    public void PlanMatchesOnlyVerifiedExactIdentities()
    {
        var plan = Plan([
            Login("Discord", "Update.exe", "Discord Inc."),
            Login("Steam", "steam.exe", "Someone Else"),
            Login("EpicGamesLauncher", "Other.exe", "Epic Games, Inc."),
            Login("MicrosoftEdgeAutoLaunch_ABC123", "msedge.exe", "Microsoft Corporation"),
            Login("Unrelated", "unrelated.exe", "Acme"),
            Task_(@"\GoogleUserPEH\", "RunPlatformExperienceHelper_Daily", "platform_experience_helper.exe", "Google LLC", "S-1-5-21-9-8-7-1001"),
            Task_(@"\GoogleUserPEH\", "RunPlatformExperienceHelper_Metrics", "platform_experience_helper.exe", "Google LLC"),
        ]);
        GamingPlanItem Item(string key) => plan.Single(item => item.Key == key);
        Assert.Multiple(() =>
        {
            Assert.That(Item("Discord").Preset, Is.Null);
            Assert.That(Item("Steam").Reason, Is.EqualTo("Unverified"), "other signer");
            Assert.That(Item("EpicGamesLauncher").Reason, Is.EqualTo("Unverified"), "other image");
            Assert.That(Item("EdgeAutoLaunch:MicrosoftEdgeAutoLaunch_ABC123").Preset, Is.Null);
            Assert.That(Item("ChromePehDaily").Reason, Is.EqualTo("OtherAccount"));
            Assert.That(Item("ChromePehMetrics").Preset, Is.Null);
            Assert.That(plan.Any(item => item.Key == "Unrelated"), Is.False);
        });
    }

    [Test]
    public void PlanAcceptsTheTwoIdentitiesListedByTheReferenceProject()
    {
        var maps = Task_(@"\Microsoft\Windows\Maps\", "MapsUpdateTask", "mapsupdatetask.dll", "Microsoft Windows", "S-1-5-20")
            with { Trigger = "Time" };
        var plan = Plan([Login("com.squirrel.Teams.Teams", "Update.exe", "Microsoft Corporation"), maps]);
        Assert.Multiple(() =>
        {
            Assert.That(plan.Single(item => item.Key == "TeamsClassic").Preset, Is.Null);
            Assert.That(plan.Single(item => item.Key == "MapsUpdate").Preset, Is.Null);
            Assert.That(Plan([maps with { TaskUserSid = "S-1-5-18" }]).Single(item => item.Key == "MapsUpdate").Reason, Is.EqualTo("OtherAccount"));
        });
    }

    [TestCase("")]
    [TestCase("Daily, Boot")]
    [TestCase("Event")]
    public void PlanSkipsTasksWithMissingOrUnexpectedTriggers(string trigger)
    {
        var task = Task_(@"\GoogleUserPEH\", "RunPlatformExperienceHelper_Daily", "platform_experience_helper.exe", "Google LLC")
            with { Trigger = trigger };

        Assert.That(Plan([task]).Single(item => item.Key == "ChromePehDaily").Reason, Is.EqualTo("Unverified"));
    }

    private const string TaskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    private const string NoTriggers = $"<Triggers xmlns=\"{TaskNamespace}\" />";
    private const string FeedbackDownload = $"<Triggers xmlns=\"{TaskNamespace}\"><WnfStateChangeTrigger><StateName>7518BEA3390B8A41</StateName></WnfStateChangeTrigger></Triggers>";
    private const string OtherState = $"<Triggers xmlns=\"{TaskNamespace}\"><WnfStateChangeTrigger><StateName>7518BEA3390B8A42</StateName></WnfStateChangeTrigger></Triggers>";
    private const string DownloadAndBoot = $"<Triggers xmlns=\"{TaskNamespace}\"><WnfStateChangeTrigger><StateName>7518BEA3390B8A41</StateName></WnfStateChangeTrigger><BootTrigger /></Triggers>";

    // The trigger texts were read from Windows 11 build 26200.
    [TestCase("DmClient", "", NoTriggers, true)]
    [TestCase("DmClientOnScenarioDownload", "Other", FeedbackDownload, true)]
    [TestCase("DmClient", "Other", FeedbackDownload, false)]
    [TestCase("DmClient", "", "", false)]
    [TestCase("DmClientOnScenarioDownload", "", NoTriggers, false)]
    [TestCase("DmClientOnScenarioDownload", "Other", OtherState, false)]
    [TestCase("DmClientOnScenarioDownload", "Other, Boot", DownloadAndBoot, false)]
    public void PlanAcceptsOnlyTheExactFeedbackTaskTriggers(string name, string trigger, string definition, bool eligible)
    {
        var task = Task_(@"\Microsoft\Windows\Feedback\Siuf\", name, "dmclient.exe", "Microsoft Windows", "S-1-5-18")
            with { Trigger = trigger, TaskDefinition = definition };

        var item = Plan([task]).Single(item => item.Catalog.Kind == GamingItemKind.Task);

        Assert.That((item.Preset, item.Reason), Is.EqualTo(eligible ? ((GamingOutcome?)null, "") : (GamingOutcome.Skipped, "Unverified")));
    }

    [Test]
    public void AnotherTaskWithoutTriggersStaysUnverified()
    {
        var task = Task_(@"\GoogleUserPEH\", "RunPlatformExperienceHelper_Daily", "platform_experience_helper.exe", "Google LLC")
            with { Trigger = "", TaskDefinition = NoTriggers };

        Assert.That(Plan([task]).Single(item => item.Key == "ChromePehDaily").Reason, Is.EqualTo("Unverified"));
    }

    [Test]
    public void PlanSkipsDisabledMissingAndManagedServices()
    {
        _services = [new("MapsBroker", 3, null, "Stopped", true), new("RetailDemo", 2, 0, "Stopped", true), new("PcaSvc", 2, 1, "Running", true)];
        Assert.That(Plan([Login("Discord", "Update.exe", "Discord Inc.", enabled: false)])
            .ToDictionary(item => item.Key, item => item.Preset), Is.EquivalentTo(new Dictionary<string, GamingOutcome?>
        {
            ["MapsBroker"] = GamingOutcome.AlreadyConfigured, ["RetailDemo"] = null, ["PcaSvc"] = null, ["Discord"] = GamingOutcome.AlreadyConfigured
        }));
        Assert.That(Plan(legacy: true).Where(item => item.Catalog.Kind == GamingItemKind.Service).Select(item => item.Reason), Is.All.EqualTo("ManagedElsewhere"));
        _optional.Record(_services[1]);
        Assert.That(Plan().Single(item => item.Key == "RetailDemo").Reason, Is.EqualTo("ManagedElsewhere"));
        Assert.That(Plan().Any(item => item.Key == "PcaSvc" && item.Preset is null), Is.True);
    }

    [Test]
    public async Task ApplyWritesTheSnapshotBeforeTheFirstScriptAndRunsOneElevatedScript()
    {
        var startup = new[] { Login("Discord", "Update.exe", "Discord Inc."), Task_(@"\GoogleUserPEH\", "RunPlatformExperienceHelper_Daily", "platform_experience_helper.exe", "Google LLC") };
        var snapshotAtFirstScript = "";
        var gaming = new GamingProfileService(_directory, _optional, (script, elevated) =>
        {
            if (_scripts.Count == 0) snapshotAtFirstScript = File.Exists(SnapshotPath) ? File.ReadAllText(SnapshotPath) : "";
            return Run(script, elevated);
        }, () => 100, _ => false, CallerSid);
        var report = await gaming.ApplyAsync(Plan(startup).Where(item => item.Preset is null).ToList());
        Assert.Multiple(() =>
        {
            Assert.That(snapshotAtFirstScript, Does.Contain("Discord").And.Contain("MapsBroker").And.Contain("ChromePehDaily"));
            Assert.That(_scripts.Count(script => script.Elevated), Is.EqualTo(1), "services and tasks share one administrator prompt");
            Assert.That(_scripts.Count(script => !script.Elevated), Is.EqualTo(1));
            Assert.That(report.Results.Count(result => result.Outcome == GamingOutcome.StartupChanged), Is.EqualTo(4));
            Assert.That(report.Deferred, Is.EqualTo(4));
            Assert.That(_gaming.HasChanges, Is.True);
        });
    }

    [Test]
    public async Task FailedElevatedScriptRemovesTheServiceBackupButKeepsTheLogonChange()
    {
        _failElevated = true;
        var report = await _gaming.ApplyAsync(Plan([Login("Discord", "Update.exe", "Discord Inc.")]).Where(item => item.Preset is null).ToList());
        var snapshot = JsonStore.Load<Dictionary<string, GamingChange>>(SnapshotPath);
        Assert.Multiple(() =>
        {
            Assert.That(report.Results.Single(result => result.Key == "Discord").Outcome, Is.EqualTo(GamingOutcome.StartupChanged));
            Assert.That(report.Results.Single(result => result.Key == "MapsBroker").Outcome, Is.EqualTo(GamingOutcome.Failed));
            Assert.That(_optional.HasBackup("MapsBroker"), Is.False);
            Assert.That(_optional.HasBackup("RetailDemo"), Is.False);
            Assert.That(snapshot.Keys, Is.EquivalentTo(new[] { "Discord" }));
        });
    }

    [Test]
    public async Task ApplyingTwiceChangesNothingAndKeepsTheOriginalServiceBackup()
    {
        var startup = new[] { Login("Discord", "Update.exe", "Discord Inc.") };
        await _gaming.ApplyAsync(Plan(startup).Where(item => item.Preset is null).ToList());
        Assert.That(_services.Select(service => service.Start), Is.All.EqualTo(3));
        startup = [Login("Discord", "Update.exe", "Discord Inc.", enabled: false)];
        var again = Plan(startup);
        Assert.Multiple(() =>
        {
            Assert.That(again.Select(item => item.Preset), Is.All.EqualTo(GamingOutcome.AlreadyConfigured));
            Assert.That(_optional.Backup("MapsBroker"), Is.EqualTo(new OptionalService("MapsBroker", 2, 1, "Running", true)));
        });
    }

    [Test]
    public async Task ApplyingAgainKeepsThatTheFirstRunStoppedTheService()
    {
        await _gaming.ApplyAsync(Plan().Where(item => item.Preset is null).ToList());
        var snapshot = JsonStore.Load<Dictionary<string, GamingChange>>(SnapshotPath);
        var key = snapshot.Single(item => item.Value.Name == "MapsBroker").Key;
        snapshot[key] = snapshot[key] with { Stopped = true };
        JsonStore.Save(SnapshotPath, snapshot);
        _services[0] = _services[0] with { Start = 2, Status = "Stopped" }; // set back by hand, never started

        await _gaming.ApplyAsync(Plan().Where(item => item.Preset is null).ToList());

        Assert.That(JsonStore.Load<Dictionary<string, GamingChange>>(SnapshotPath)[key].Stopped, Is.True);
    }

    [Test]
    public async Task RestoreTwiceIsSafe()
    {
        var startup = new[] { Login("Discord", "Update.exe", "Discord Inc."), Task_(@"\GoogleUserPEH\", "RunPlatformExperienceHelper_Daily", "platform_experience_helper.exe", "Google LLC") };
        await _gaming.ApplyAsync(Plan(startup).Where(item => item.Preset is null).ToList());
        var copy = File.ReadAllText(SnapshotPath);
        var first = await _gaming.RestoreAsync();
        Assert.Multiple(() =>
        {
            Assert.That(first.Results.Select(result => result.Outcome), Is.All.EqualTo(GamingOutcome.Restored));
            Assert.That(_services.Select(service => service.Start), Is.All.EqualTo(2));
            Assert.That(_optional.HasBackup("MapsBroker"), Is.False);
            Assert.That(_gaming.HasChanges, Is.False);
        });
        File.WriteAllText(SnapshotPath, copy); // a crash before the snapshot was cleaned up
        _changed = false;
        var second = await _gaming.RestoreAsync();
        Assert.That(second.Results.Select(result => result.Outcome), Is.All.EqualTo(GamingOutcome.AlreadyRestored));
    }

    [Test]
    public async Task RestoreLeavesAServiceTheUserChangedAfterwards()
    {
        await _gaming.ApplyAsync(Plan().Where(item => item.Preset is null).ToList());
        _services[0] = _services[0] with { Start = 4 };
        _scripts.Clear();
        var report = await _gaming.RestoreAsync();
        Assert.Multiple(() =>
        {
            Assert.That(report.Results.Single(result => result.Key == "MapsBroker").Outcome, Is.EqualTo(GamingOutcome.Conflict));
            Assert.That(_scripts.Any(script => script.Script.Contains("MapsBroker")), Is.False);
            Assert.That(_services[0].Start, Is.EqualTo(4));
        });
    }

    [Test]
    public async Task RestoreRestartsAStoppedServiceWhoseModeCameBackElsewhere()
    {
        _services[0] = _services[0] with { Start = 2, Status = "Stopped" };
        JsonStore.Save(SnapshotPath, new Dictionary<string, GamingChange>
        {
            ["MapsBroker"] = new("MapsBroker", "MapsBroker", GamingItemKind.Service, "MapsBroker", "", "", true, true, DateTime.Now)
        });
        var report = await _gaming.RestoreAsync();
        Assert.Multiple(() =>
        {
            Assert.That(report.Results.Single().Outcome, Is.EqualTo(GamingOutcome.Restored));
            Assert.That(_scripts.Single().Script, Does.Contain("Start-Service -Name 'MapsBroker'").And.Not.Contain("sc.exe"));
            Assert.That(_gaming.HasChanges, Is.False);
        });
    }

    [Test]
    public async Task RestoreKeepsTheServiceBackupAndRetriesWhenRestartFails()
    {
        _optional.Record(_services[0]);
        _services[0] = _services[0] with { Start = 3, Status = "Stopped" };
        JsonStore.Save(SnapshotPath, new Dictionary<string, GamingChange>
        {
            ["MapsBroker"] = new("MapsBroker", "MapsBroker", GamingItemKind.Service, "MapsBroker", "", "", true, true, DateTime.Now)
        });
        var failRestart = true;
        var gaming = new GamingProfileService(_directory, _optional, async (script, elevated) =>
        {
            var result = await Run(script, elevated);
            if (!failRestart) return result;
            return new PowerShellResult { Success = true, Output = """{"Key":"MapsBroker","Ok":false,"Changed":false,"Error":"Service start failed"}""" };
        }, () => 100, _ => false, CallerSid);

        var first = await gaming.RestoreAsync();
        Assert.Multiple(() =>
        {
            Assert.That(first.Results.Single().Outcome, Is.EqualTo(GamingOutcome.Failed));
            Assert.That(_services[0].Start, Is.EqualTo(2));
            Assert.That(_optional.Backup("MapsBroker"), Is.Not.Null);
            Assert.That(gaming.HasChanges, Is.True);
        });

        failRestart = false;
        var second = await gaming.RestoreAsync();
        Assert.Multiple(() =>
        {
            Assert.That(second.Results.Single().Outcome, Is.EqualTo(GamingOutcome.Restored));
            Assert.That(_scripts.Last().Script, Does.Contain("Start-Service -Name 'MapsBroker'").And.Not.Contain("sc.exe"));
            Assert.That(_optional.Backup("MapsBroker"), Is.Null);
            Assert.That(gaming.HasChanges, Is.False);
        });
    }

    [Test]
    public async Task RestoreLeavesAReplacedEntryDisabled()
    {
        var startup = new[] { Login("Discord", "Update.exe", "Discord Inc."), Task_(@"\GoogleUserPEH\", "RunPlatformExperienceHelper_Daily", "platform_experience_helper.exe", "Google LLC") };
        await _gaming.ApplyAsync(Plan(startup).Where(item => item.Preset is null && item.Service is null).ToList());
        _scripts.Clear();
        _note = "Replaced";
        var report = await _gaming.RestoreAsync();
        Assert.Multiple(() =>
        {
            Assert.That(report.Results.Select(result => result.Outcome), Is.All.EqualTo(GamingOutcome.Conflict));
            Assert.That(_scripts.Select(script => script.Script), Has.Some.Contains(startup[0].Command).And.Some.Contains(startup[1].Command));
            Assert.That(_gaming.HasChanges, Is.False);
        });
    }

    [TestCase(false, GamingOutcome.Restored)]
    [TestCase(true, GamingOutcome.Conflict)]
    public async Task LoginRestoreChecksTheCommandIncludingArguments(bool changed, GamingOutcome expected)
    {
        var root = @"Software\TweakHubGamingTest-" + Guid.NewGuid().ToString("N");
        var entry = Login("Discord", "Update.exe", "Discord Inc.");
        using var run = Registry.CurrentUser.CreateSubKey(root + @"\Run");
        using var approved = Registry.CurrentUser.CreateSubKey(root + @"\Approved");
        try
        {
            run.SetValue(entry.Name, entry.Command);
            var gaming = new GamingProfileService(_directory, _optional, (script, elevated) =>
            {
                Assert.That(elevated, Is.False);
                var isolated = script.Replace(RunKey, "HKCU:\\" + root + @"\Run", StringComparison.Ordinal)
                    .Replace(ApprovedKey, "HKCU:\\" + root + @"\Approved", StringComparison.Ordinal);
                return PowerShellService.Instance.ExecuteScriptAsync(isolated);
            }, () => 100, _ => false, CallerSid);
            var plan = Plan([entry]).Where(item => item.Entry is not null).ToList();
            var applied = await gaming.ApplyAsync(plan);
            Assert.That(applied.Results.Single().Outcome, Is.EqualTo(GamingOutcome.StartupChanged));
            if (changed) run.SetValue(entry.Name, entry.Command + " --show-settings");

            var restored = await gaming.RestoreAsync();

            Assert.That(restored.Results.Single().Outcome, Is.EqualTo(expected));
            Assert.That(((byte[])approved.GetValue(entry.Name)!)[0] & 1, Is.EqualTo(changed ? 1 : 0));
        }
        finally
        {
            approved.Dispose();
            run.Dispose();
            Registry.CurrentUser.DeleteSubKeyTree(root);
        }
    }

    [Test]
    public async Task TamperedSnapshotEntriesAreDiscardedAndNeverReachAScript()
    {
        var when = DateTime.Now;
        JsonStore.Save(SnapshotPath, new Dictionary<string, GamingChange>
        {
            ["ChromePehDaily"] = new("ChromePehDaily", "ChromePehDaily", GamingItemKind.Task, "Evil", @"\Evil\", "", false, false, when),
            ["Nope"] = new("Nope", "Nope", GamingItemKind.Service, "WinDefend", "", "", false, false, when),
            ["Discord"] = new("Discord", "Discord", GamingItemKind.Login, "Discord", @"HKLM:\SOFTWARE\Evil", ApprovedKey, false, false, when),
            ["Steam"] = new("Steam", "Steam", GamingItemKind.Login, "Steam'; calc; '", RunKey, ApprovedKey, false, false, when)
        });
        var report = await _gaming.RestoreAsync();
        Assert.Multiple(() =>
        {
            Assert.That(report.Results.Select(result => result.Outcome), Is.All.EqualTo(GamingOutcome.Skipped));
            Assert.That(report.Results, Has.Count.EqualTo(4));
            Assert.That(_scripts, Is.Empty);
            Assert.That(_gaming.HasChanges, Is.False);
        });
    }

    [Test]
    public async Task ToolOutputInsideAnItemDoesNotBreakTheResultJson()
    {
        // Found in the VM: sc.exe printed "[SC] ChangeServiceConfig SUCCESS" and every elevated item showed as failed.
        var script = GamingProfileService.Script([
            GamingProfileService.Block("a", "Stopped", "'[SC] ChangeServiceConfig SUCCESS'; $note = 'FeatureInUse'; $done = $true"),
            GamingProfileService.Block("b", "Stopped", "throw 'boom'")]);
        var result = await PowerShellService.Instance.ExecuteScriptAsync(script);
        using var json = System.Text.Json.JsonDocument.Parse(result.Output);
        var rows = JsonRead.Items(json.RootElement).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(JsonRead.Bool(rows[0], "Ok") && JsonRead.Bool(rows[0], "Stopped"), Is.True);
            Assert.That(JsonRead.Text(rows[0], "Note"), Is.EqualTo("FeatureInUse"));
            Assert.That(JsonRead.Bool(rows[1], "Ok"), Is.False);
            Assert.That(JsonRead.Text(rows[1], "Error"), Is.EqualTo("boom"));
        });
    }

    [Test]
    public async Task GeneratedScriptsParseWithoutExecutingThem()
    {
        var startup = new[] { Login("Discord", "Update.exe", "Discord Inc."), Task_(@"\GoogleUserPEH\", "RunPlatformExperienceHelper_Daily", "platform_experience_helper.exe", "Google LLC") };
        await _gaming.ApplyAsync(Plan(startup).Where(item => item.Preset is null).ToList());
        await _gaming.RestoreAsync();
        Assert.That(_scripts, Has.Count.EqualTo(4));
        foreach (var taskScript in _scripts.Where(row => row.Script.Contains("ChromePehDaily")))
            Assert.That(taskScript.Script, Does.Contain($"$identity.Sid -eq '{CallerSid}'")
                .And.Contain("$identity.Definition -ceq '<Triggers><CalendarTrigger /></Triggers>'"));
        foreach (var (script, _) in _scripts)
        {
            var parseOnly = "$tokens = $null; $errors = $null; [System.Management.Automation.Language.Parser]::ParseInput("
                + PowerShellService.Literal(script) + ", [ref]$tokens, [ref]$errors) | Out-Null; if ($errors.Count) { $errors | Out-String | Write-Error; exit 1 }";
            var result = await PowerShellService.Instance.ExecuteScriptAsync(parseOnly);
            Assert.That(result.Success, Is.True, result.Error + "\n" + script);
        }
    }
}
