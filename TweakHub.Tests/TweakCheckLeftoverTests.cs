using Microsoft.Win32;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class TweakCheckLeftoverTests
{
    private const string Control = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control";
    private const string Kernel = Control + @"\Session Manager\kernel";
    private const string Memory = Control + @"\Session Manager\Memory Management";
    private const string CfgOffInBinary = "000000000002000000000000000000000000000000000000";

    private static Dictionary<string, TweakCheck> Evaluate(Dictionary<(string, string), object>? values = null, Dictionary<string, string>? bcd = null) =>
        TweakCheckService.Evaluate(name => values?.GetValueOrDefault((name.Key, name.Value)), bcd ?? [], "Normal").ToDictionary(check => check.Id);

    private static ProgramOptions Program(string name, object? mitigations = null, params (string Name, object Value)[] priorities) =>
        new($@"{TweakCheckService.ImageOptions}\{name}", name, mitigations, priorities.ToDictionary(item => item.Name, item => item.Value));

    private const string Keyboard = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\kbdclass\Parameters";
    private const string Mouse = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\mouclass\Parameters";
    private const string Csrss = TweakCheckService.ImageOptions + @"\csrss.exe\PerfOptions";
    private const string Dwm = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\Dwm";
    private const string Wer = @"SOFTWARE\Microsoft\Windows\Windows Error Reporting";
    private const string WerPolicy = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\Windows Error Reporting";

    // Read from a clean Windows 11 25H2 (Windows Sandbox), plus values a tool may write that mean the same as no value.
    [Test]
    public void CleanDefaultsAndValuesThatChangeNothingAreNotReported()
    {
        var checks = Evaluate(new()
        {
            [(Keyboard, "KeyboardDataQueueSize")] = 100,
            [(Mouse, "MouseDataQueueSize")] = 200,
            [(Control, "SvcHostSplitThresholdInKB")] = 0,
            [(Memory, "DisablePagingExecutive")] = 0,
            [(Memory, "LargeSystemCache")] = 0,
            [(Memory, "IoPageLockLimit")] = 0,
            [(Memory, "CacheUnmapBehindLengthInMB")] = 0,
            [(Kernel, "ThreadDpcEnable")] = 1,
            [(Kernel, "GlobalTimerResolutionRequests")] = 0,
            [(Dwm, "OverlayTestMode")] = 0,
            [(WerPolicy, "Disabled")] = 0
        }, new() { ["useplatformclock"] = "No", ["disabledynamictick"] = "Nein", ["useplatformtick"] = "Nē", ["tscsyncpolicy"] = "Default" });

        Assert.That(checks.Values.Where(check => check.Status != TweakCheckStatus.Ok).Select(check => check.Id), Is.Empty);
    }

    [Test]
    public void TheHarmfulFormsAreStillReported()
    {
        var checks = Evaluate(new()
        {
            [(Keyboard, "KeyboardDataQueueSize")] = 16,
            [(Mouse, "MouseDataQueueSize")] = 50,
            [(Control, "SvcHostSplitThresholdInKB")] = -1,
            [(Kernel, "ThreadDpcEnable")] = 0,
            [(Kernel, "GlobalTimerResolutionRequests")] = 1,
            [(Dwm, "OverlayTestMode")] = 5,
            [(Csrss, "PagePriority")] = 5,
            [(@"HKEY_LOCAL_MACHINE\" + Wer, "Disabled")] = 1,
            [(@"HKEY_CURRENT_USER\" + Wer, "Disabled")] = 1
        }, new() { ["useplatformclock"] = "Yes", ["tscsyncpolicy"] = "Legacy" });

        Assert.Multiple(() =>
        {
            foreach (var id in new[] { "InputQueues", "SvcHostSplit", "ThreadDpc", "GlobalTimer", "Mpo", "CsrssPriority", "ErrorReporting", "BcdTimers" })
                Assert.That(checks[id].Status, Is.EqualTo(TweakCheckStatus.Flagged), id);
            Assert.That(checks["InputQueues"].Repair, Has.Count.EqualTo(2));
            Assert.That(checks["ErrorReporting"].Repair, Has.Count.EqualTo(2));
            Assert.That(checks["ErrorReporting"].Current, Is.EqualTo("HKEY_LOCAL_MACHINE: Disabled=1, HKEY_CURRENT_USER: Disabled=1"));
            Assert.That(checks["ErrorReporting"].Managed, Has.Count.EqualTo(3));
        });
        Assert.That(Evaluate(new() { [(WerPolicy, "Disabled")] = 1 })["ErrorReporting"].Status, Is.EqualTo(TweakCheckStatus.Review),
            "A company policy is not damage");
    }

    [Test]
    public void HarmfulBootOptionsAreFlaggedAndDefaultsAreNot()
    {
        var changed = Evaluate(bcd: new()
        {
            ["x2apicpolicy"] = "Disable", ["usephysicaldestination"] = "Yes", ["configaccesspolicy"] = "DisallowMmConfig",
            ["usefirmwarepcisettings"] = "Yes", ["xsavedisable"] = "1", ["numproc"] = "4", ["nx"] = "AlwaysOff",
            ["nointegritychecks"] = "Yes", ["hypervisorlaunchtype"] = "Off"
        });
        var normal = Evaluate(bcd: new()
        {
            ["identifier"] = "{current}", ["description"] = "Windows 11", ["nx"] = "OptIn", ["hypervisorlaunchtype"] = "Auto", ["x2apicpolicy"] = "Default",
            ["usephysicaldestination"] = "No", ["usefirmwarepcisettings"] = "No", ["nointegritychecks"] = "No", ["xsavedisable"] = "0", ["testsigning"] = "Yes"
        });

        Assert.Multiple(() =>
        {
            Assert.That(changed["BcdHardware"].Status, Is.EqualTo(TweakCheckStatus.Flagged));
            Assert.That(changed["BcdHardware"].RepairScript!.Split('\n'), Has.Length.EqualTo(5).And.All.StartsWith("& bcdedit.exe /deletevalue '{current}' "));
            Assert.That(changed["BcdLimits"].Current, Is.EqualTo("numproc=4"));
            Assert.That(changed["BcdSecurity"].RepairScript, Does.Contain("/set '{current}' nx OptIn").And.Contain("/deletevalue '{current}' nointegritychecks"));
            Assert.That(changed["BcdHypervisor"].Status, Is.EqualTo(TweakCheckStatus.Review), "Turning the hypervisor off can be a choice");
            Assert.That(changed["BcdHypervisor"].RepairScript, Is.EqualTo("& bcdedit.exe /set '{current}' hypervisorlaunchtype auto"));
            foreach (var check in normal.Values.Where(check => check.ChangesBootOptions))
            {
                Assert.That(check.Status, Is.EqualTo(TweakCheckStatus.Ok), check.Id);
                Assert.That(check.CanRepair, Is.False, check.Id);
            }
        });
    }

    [TestCase("Sì", TweakCheckStatus.Flagged)]
    [TestCase("Ja", TweakCheckStatus.Flagged)]
    [TestCase("Nein", TweakCheckStatus.Ok)]
    [TestCase("No", TweakCheckStatus.Ok)]
    public void BootSwitchesAreReadInTheWindowsLanguage(string value, TweakCheckStatus expected)
    {
        var checks = Evaluate(bcd: new() { ["nointegritychecks"] = value, ["usephysicaldestination"] = value });
        Assert.That((checks["BcdSecurity"].Status, checks["BcdHardware"].Status), Is.EqualTo((expected, expected)));
    }

    [Test]
    public void AFailedRepairCommandStopsTheScript() =>
        Assert.That(TweakCheckService.StopOnFailure("a\nb"), Is.EqualTo("a\nif ($LASTEXITCODE) { exit $LASTEXITCODE }\nb\nif ($LASTEXITCODE) { exit $LASTEXITCODE }"));

    [Test]
    public void BootOptionsThatWereNotReadAreNotReportedAsDefault()
    {
        var checks = TweakCheckService.Evaluate(_ => null, null, "Normal").Where(check => check.ChangesBootOptions).ToList();
        Assert.That(checks, Has.Count.EqualTo(5));
        Assert.That(checks.Select(check => check.Status), Is.All.EqualTo(TweakCheckStatus.NeedsAdministrator));
    }

    [TestCase(72, false, null)]
    [TestCase(8264, false, null)]
    [TestCase(0x00800000, false, null)]
    [TestCase(1, true, null)]
    [TestCase(3, true, null)]
    [TestCase(0x2000000, true, null)]
    [TestCase(75, true, 72)]
    public void OnlyMitigationValuesThatTurnProtectionsOffAreFlagged(int value, bool flagged, int? kept)
    {
        var check = Evaluate(new() { [(Memory, "FeatureSettingsOverride")] = value, [(Memory, "FeatureSettingsOverrideMask")] = 3 })["Mitigations"];

        Assert.That(check.Status, Is.EqualTo(flagged ? TweakCheckStatus.Flagged : TweakCheckStatus.Ok));
        if (!flagged) Assert.That(check.Repair, Is.Empty, "Microsoft's values that enable protections must survive");
        else if (kept is null) Assert.That(check.Repair.Select(change => change.Value), Is.EqualTo(new object?[] { null, null }));
        else Assert.That(check.Repair.Single().Value, Is.EqualTo(kept), "Only the bits that turn protections off are cleared");
    }

    [Test]
    public void RegistryLeftoversAreFlaggedWithTheirDefault()
    {
        var checks = Evaluate(new()
        {
            [(Kernel, "DisableExceptionChainValidation")] = 1,
            [(Kernel, "MitigationOptions")] = Convert.FromHexString("000022000002000000000000000000000000000000000000"),
            [(Kernel, "DpcWatchdogPeriod")] = 0,
            [(Control + @"\GraphicsDrivers", "TdrLevel")] = 0,
            [(Control + @"\GraphicsDrivers", "TdrDelay")] = 60,
            [(Control + @"\Power", "PlatformAoAcOverride")] = 0,
            [(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\stornvme\Parameters\Device", "IoQueueDepth")] = 1024
        });

        Assert.Multiple(() =>
        {
            foreach (var id in new[] { "SystemMitigations", "DpcSettings", "GpuTimeout", "NvmeDriver" })
            {
                Assert.That(checks[id].Status, Is.EqualTo(TweakCheckStatus.Flagged), id);
                Assert.That(checks[id].Repair.Select(change => change.Value), Is.All.Null, id);
                Assert.That(checks[id].Repair.Select(change => (change.KeyPath, change.ValueName)),
                    Is.SubsetOf(checks[id].Managed.Select(change => (change.KeyPath, change.ValueName))), $"{id} can be undone");
            }
            Assert.That(checks["SystemMitigations"].Repair, Has.Count.EqualTo(2));
            Assert.That(checks["GpuTimeout"].Repair.Single().ValueName, Is.EqualTo("TdrLevel"), "A longer delay is a normal request of rendering programs");
            Assert.That(checks["ModernStandby"].Status, Is.EqualTo(TweakCheckStatus.Review));
        });
        Assert.That(Evaluate(new() { [(Control + @"\GraphicsDrivers", "TdrLevel")] = 3 })["GpuTimeout"].Status, Is.EqualTo(TweakCheckStatus.Ok));
    }

    [Test]
    public void ClearingAProtectionKeepsTheOtherBitsAndTheRegistryType()
    {
        const string key = "key";
        var binary = MitigationOptions.ToDefault(key, Convert.FromHexString("110000000002000000"), MitigationOptions.ControlFlowGuard);
        var number = MitigationOptions.ToDefault(key, 0x20000000100L, MitigationOptions.ControlFlowGuard);

        Assert.Multiple(() =>
        {
            Assert.That(binary.Kind, Is.EqualTo(RegistryValueKind.Binary));
            Assert.That(Convert.ToHexString((byte[])binary.Value!), Is.EqualTo("110000000000000000"));
            Assert.That((number.Kind, number.Value), Is.EqualTo((RegistryValueKind.QWord, (object)0x100L)));
            Assert.That(MitigationOptions.ToDefault(key, 0x20000000000L, MitigationOptions.ControlFlowGuard).Value, Is.Null, "Nothing left: the value goes away");
            Assert.That(MitigationOptions.IsOff(0x10000000000L, MitigationOptions.ControlFlowGuard), Is.False, "Forced on is not off");
            Assert.That(MitigationOptions.IsOff(256, MitigationOptions.ControlFlowGuard), Is.False, "A 32-bit value has no CFG bits");
            Assert.That(MitigationOptions.IsOff(null, MitigationOptions.ControlFlowGuard), Is.False);
        });
    }

    [Test]
    public void ProgramsAndPoliciesAreListedForReviewWithNothingSelected()
    {
        var checks = TweakCheckService.EvaluateSelectable(
            [
                Program("game.exe", null, ("CpuPriorityClass", 3), ("IoPriority", 3)),
                Program("csrss.exe", null, ("CpuPriorityClass", 4)),
                Program("python.exe", Convert.FromHexString(CfgOffInBinary)),
                Program("winword.exe", 256L)
            ],
            [
                ($@"{TweakCheckService.QosPolicies}\Game", "Game", "game.exe", "46", "-1"),
                ($@"{TweakCheckService.QosPolicies}\Limit", "Limit", "", "-1", "1024"),
                ($@"{TweakCheckService.QosPolicies}\Neutral", "Neutral", "a.exe", "-1", "-1")
            ],
            [
                ($@"{TweakCheckService.ImageOptions}\old.exe\PerfOptions", "CpuPriorityClass"),
                ($@"{TweakCheckService.ImageOptions}\csrss.exe\PerfOptions", "CpuPriorityClass"),
                (Kernel, "ThreadDpcEnable")
            ]).ToDictionary(check => check.Id);

        Assert.Multiple(() =>
        {
            Assert.That(checks.Values.Select(check => check.Status), Is.All.EqualTo(TweakCheckStatus.Review));
            Assert.That(checks.Values.SelectMany(check => check.Items).Any(item => item.IsSelected), Is.False);
            Assert.That(checks.Values.All(check => check.CanRepair && check.Repair.Count == 0), Is.True);
            Assert.That(checks["ProgramPriority"].Items.Select(item => item.Name), Is.EqualTo(new[] { "game.exe" }), "csrss has its own check");
            Assert.That(checks["ProgramPriority"].Items.Single().Repair.Select(change => change.KeyPath), Is.All.EndsWith(@"\game.exe\PerfOptions"));
            Assert.That(checks["ProgramPriority"].Managed.Single().KeyPath, Does.Contain("old.exe"), "A repaired entry can be undone after it left the list");
            Assert.That(checks["ProgramCfg"].Items.Select(item => item.Name), Is.EqualTo(new[] { "python.exe" }));
            Assert.That(checks["QosPolicies"].Items.Select(item => (item.Name, item.Repair.Single().ValueName, item.Repair.Single().Value)),
                Is.EqualTo(new[] { ("Game", "DSCP Value", (object?)"-1"), ("Limit", "Throttle Rate", "-1") }));
            Assert.That(checks["QosPolicies"].Preview, Does.Contain("reg add").And.Contain("REG_SZ"));
        });
    }

    [Test]
    public async Task RepairWithoutASelectionChangesNothing()
    {
        var check = TweakCheckService.EvaluateSelectable([Program("game.exe", null, ("CpuPriorityClass", 3))], [], [])[0];
        var result = await TweakCheckService.Instance.RepairAsync(check);
        Assert.That(result.Success, Is.False);
    }

    [Test]
    public void PreviewNamesTheRealRegistryType()
    {
        Assert.That(new RegistryValueChange("HKLM\\K", "V", new byte[] { 0, 2 }, RegistryValueKind.Binary).ToRegCommand(), Does.EndWith("/t REG_BINARY /d 0002 /f"));
        Assert.That(new RegistryValueChange("HKLM\\K", "V", 256L, RegistryValueKind.QWord).ToRegCommand(), Does.EndWith("/t REG_QWORD /d 256 /f"));
    }
}
