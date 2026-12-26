using NUnit.Framework;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Tests;

[TestFixture]
public class RepairRulesTests
{
    private const long GiB = 1024L * 1024 * 1024;

    private static IncidentChannel Channel(params Incident[] events) => new("System", events, false, false);
    private static Incident Event(string category, string provider = "p", string component = "") =>
        new(DateTimeOffset.UtcNow, "System", provider, 1, category, component);
    private static DiskHealth Disk(string health = "Healthy", ulong? uncorrected = 0) =>
        new("Disk", "NVMe", health, true, null, null, null, 0, 0, uncorrected, 0);

    private static readonly RepairFacts Healthy = new()
    {
        System = Channel(), Application = Channel(), Updates = Channel(),
        Disks = [Disk()], Devices = [], Memory = new PoolCounters(300, 500, 8000, 10000, 32000),
        PendingRestart = [], SystemDrive = new(200 * GiB, 500 * GiB), Network = new(true, true, true),
        DisabledServices = [], Dumps = 0
    };

    private static RepairFinding Finding(RepairFacts facts, RepairCheck check, RepairSymptom symptom = RepairSymptom.General) =>
        RepairRules.Evaluate(symptom, facts).Single(finding => finding.Check == check);

    [Test]
    public void NothingReadIsNeverReportedAsHealthy() =>
        Assert.That(RepairRules.Evaluate(RepairSymptom.General, new RepairFacts()).Select(finding => finding.State),
            Is.All.EqualTo(FindingState.NotChecked));

    [Test]
    public void HealthyFactsShowNoIssueEverywhere() =>
        Assert.That(RepairRules.Evaluate(RepairSymptom.General, Healthy).Select(finding => finding.State),
            Is.All.EqualTo(FindingState.NoIssue));

    [Test]
    public void EverySymptomHasAtLeastOneCheckAndOneAction()
    {
        foreach (var symptom in Enum.GetValues<RepairSymptom>())
        {
            Assert.That(RepairRules.Checks(symptom), Is.Not.Empty, symptom.ToString());
            Assert.That(RepairRules.Actions(symptom, RepairRules.Evaluate(symptom, Healthy)), Is.Not.Empty, symptom.ToString());
        }
    }

    [Test]
    public void AGeneralCheckOffersNoScriptThatNothingPointsTo() =>
        Assert.That(RepairRules.Actions(RepairSymptom.General, RepairRules.Evaluate(RepairSymptom.General, Healthy))
            .Select(action => action.Kind), Is.All.EqualTo(RepairActionKind.Recording));

    [Test]
    public void AFailingDriveIsBackedUpFirstAndNeverScannedAsTheFix()
    {
        var findings = RepairRules.Evaluate(RepairSymptom.Broken, Healthy with { Disks = [Disk("Unhealthy")] });
        var actions = RepairRules.Actions(RepairSymptom.Broken, findings);
        Assert.Multiple(() =>
        {
            Assert.That(actions[0].Id, Is.EqualTo("backup"));
            Assert.That(actions.Single(action => action.Id == "dism-sfc-chkdsk").Supported, Is.False);
        });
    }

    [Test]
    public void APartialLogCannotProveThereIsNothing()
    {
        var failed = Healthy with { System = new("System", [], false, true) };
        var truncated = Healthy with { System = new("System", [], true, false) };
        Assert.Multiple(() =>
        {
            Assert.That(Finding(failed, RepairCheck.Shutdowns).State, Is.EqualTo(FindingState.NotChecked));
            Assert.That(Finding(truncated, RepairCheck.Shutdowns).Key, Is.EqualTo("LogTruncated"));
            Assert.That(Finding(failed, RepairCheck.Disks).State, Is.EqualTo(FindingState.NotChecked));
        });
    }

    [Test]
    public void OneShutdownWrittenByTwoProvidersCountsOnce()
    {
        var facts = Healthy with { System = Channel(Event("EventShutdown", "EventLog"), Event("EventShutdown", "Kernel-Power")) };
        Assert.That(Finding(facts, RepairCheck.Shutdowns).Count, Is.EqualTo(1));
    }

    [Test]
    public void EvidenceOnlyConfirmsWhatItProves()
    {
        var facts = Healthy with
        {
            System = Channel(Event("EventBugcheck"), Event("EventHardware"), Event("EventDisk")),
            Disks = [Disk()], Devices = [new("Pad", 43, "USB\\X")]
        };
        Assert.Multiple(() =>
        {
            Assert.That(Finding(facts, RepairCheck.BlueScreens).State, Is.EqualTo(FindingState.Confirmed));
            Assert.That(Finding(facts, RepairCheck.Hardware).State, Is.EqualTo(FindingState.Suspected));
            Assert.That(Finding(facts, RepairCheck.Disks).State, Is.EqualTo(FindingState.Suspected));
            Assert.That(Finding(facts, RepairCheck.Devices).State, Is.EqualTo(FindingState.Confirmed));
        });
    }

    [TestCase(@"\Device\Harddisk2\DR3", "Harddisk2")]
    [TestCase(@"\Device\RaidPort0", "")]
    [TestCase(null, "")]
    public void ADiskEventNamesItsDrive(string? device, string expected)
    {
        Assert.That(WorkshopDiagnostics.DiskNumber(device), Is.EqualTo(expected));
        // The evidence shows the drive, so an error of an unplugged USB stick is not mistaken for one of the PC's own drives.
        var facts = Healthy with { System = Channel(Event("EventDisk", "disk", expected)) };
        Assert.That(Finding(facts, RepairCheck.Disks).Evidence, Has.Some.Contains("disk").And.Some.Contains(expected));
    }

    [Test]
    public void DiskWithoutHealthIsNotCalledHealthy() =>
        Assert.That(Finding(Healthy with { Disks = [Disk("Unknown")] }, RepairCheck.Disks).State, Is.EqualTo(FindingState.NotChecked));

    [Test]
    public void LowSpaceAndNameResolution()
    {
        var facts = Healthy with { SystemDrive = new(5 * GiB, 500 * GiB), Network = new(true, false, false) };
        Assert.Multiple(() =>
        {
            Assert.That(Finding(facts, RepairCheck.FreeSpace).State, Is.EqualTo(FindingState.Confirmed));
            Assert.That(Finding(facts, RepairCheck.NetworkLink).State, Is.EqualTo(FindingState.NoIssue), "a silent gateway proves nothing");
            Assert.That(Finding(facts, RepairCheck.NetworkDns).State, Is.EqualTo(FindingState.Suspected));
        });
    }

    [Test]
    public void ScriptsAreAttemptsUnlessAFindingPointsToThem()
    {
        RepairAction Reset(RepairFacts facts) => RepairRules.Actions(RepairSymptom.Network,
            RepairRules.Evaluate(RepairSymptom.Network, facts)).Single(action => action.Id == "network-reset");
        Assert.Multiple(() =>
        {
            Assert.That(Reset(Healthy).Supported, Is.False);
            Assert.That(Reset(new RepairFacts()).Supported, Is.False);
            Assert.That(Reset(Healthy with { Network = new(true, true, false) }).Supported, Is.True);
        });
    }

    [Test]
    public void ScriptsExistAndComeAfterTheReadOnlySteps()
    {
        foreach (var symptom in Enum.GetValues<RepairSymptom>())
        {
            var actions = RepairRules.Actions(symptom, RepairRules.Evaluate(symptom, Healthy));
            var scripts = actions.SkipWhile(action => action.Kind != RepairActionKind.Script).ToArray();
            Assert.That(scripts.Select(action => action.Kind), Is.All.EqualTo(RepairActionKind.Script), symptom.ToString());
            Assert.That(scripts.Select(action => action.Id), Is.SubsetOf(BuiltInScripts.All.Keys));
        }
    }

    [Test]
    public void CheckingAgainReportsOnlyWhatMoved()
    {
        var before = RepairRules.Evaluate(RepairSymptom.Network, Healthy with { Network = new(true, true, false) });
        var after = RepairRules.Evaluate(RepairSymptom.Network, Healthy);
        Assert.That(RepairRules.Changes(before, after),
            Is.EqualTo(new[] { (RepairCheck.NetworkDns, FindingState.Suspected, FindingState.NoIssue) }));
    }

    [Test]
    public void EveryKeyThePageBuildsAtRunTimeExists()
    {
        var bad = Healthy with
        {
            System = Channel(Event("EventBugcheck"), Event("EventShutdown"), Event("EventHardware"), Event("EventDisplay"), Event("EventDisk")),
            Updates = Channel(Event("EventUpdate")), Devices = [new("Pad", 43, "USB\\X")], PendingRestart = ["x"],
            Network = new(false, null, null), DisabledServices = ["Spooler"], SystemDrive = new(1, 500 * GiB),
            Application = Channel(Event("a"), Event("a"), Event("a"))
        };
        var keys = new List<string>();
        foreach (var symptom in Enum.GetValues<RepairSymptom>())
        {
            keys.Add($"Symptom_{symptom}");
            keys.Add($"Symptom_{symptom}_Hint");
            foreach (var facts in new[] { Healthy, bad, new RepairFacts() })
            {
                var findings = RepairRules.Evaluate(symptom, facts);
                keys.AddRange(findings.Select(finding => $"Find_{finding.Key}"));
                keys.AddRange(RepairRules.Actions(symptom, findings).Where(action => action.Kind != RepairActionKind.Script)
                    .SelectMany(action => new[] { $"Act_{action.Id}", $"Act_{action.Id}_What" }));
            }
        }
        keys.AddRange(Enum.GetNames<RepairCheck>().Select(name => $"Check_{name}"));
        keys.AddRange(Enum.GetNames<FindingState>().Select(name => $"State_{name}"));
        keys.AddRange(Enum.GetNames<RepairUndo>().Select(name => $"Undo_{name}"));
        keys.AddRange(new[] { "LogTruncated", "MemoryFull", "PoolLarge", "DiskUnhealthy", "NoDisksNoCounters" }.Select(name => $"Find_{name}"));
        Assert.That(keys.Distinct().Where(key => L.Get($"Repair:{key}").Contains(key)), Is.Empty);
    }
}
