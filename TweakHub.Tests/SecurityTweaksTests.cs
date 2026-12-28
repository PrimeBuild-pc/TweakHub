using Microsoft.Win32;
using NUnit.Framework;
using TweakHub.Localization;
using TweakHub.Models;
using TweakHub.Services;
using TweakHub.Views;

namespace TweakHub.Tests;

public class SecurityTweaksTests
{
    private const string Guard = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\DeviceGuard";
    private const string Integrity = Guard + @"\Scenarios\HypervisorEnforcedCodeIntegrity";
    private const string Policy = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\DeviceGuard";
    private const string Mdm = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\PolicyManager\current\device\";
    private const string Lsa = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Lsa";

    private static List<PerformanceTweak> Catalogue()
    {
        TweakService.Instance.LoadTweaks();
        return TweakService.Instance.TweakCategories.SelectMany(category => category.Tweaks).ToList();
    }

    [Test]
    public void TheyFormTheLastGroupAndExplainWhatIsLost()
    {
        var all = Catalogue();
        var group = TweakService.Instance.TweakCategories.Last();
        Assert.Multiple(() =>
        {
            Assert.That(group.Tweaks.Select(tweak => tweak.Id), Is.EqualTo(new[]
                { SecurityTweaks.MemoryIntegrityId, SecurityTweaks.VbsId, SecurityTweaks.CpuMitigationsId, SecurityTweaks.SmbSigningId }));
            Assert.That(all.Where(tweak => tweak.LowersSecurity), Is.EquivalentTo(group.Tweaks));
            Assert.That(group.Tweaks, Has.All.Property("RiskClass").EqualTo("Danger"));
            Assert.That(group.Tweaks, Has.All.Property("RiskLevel").EqualTo(5));
            Assert.That(group.Tweaks, Has.All.Property("RequiresRestart").True);
            foreach (var tweak in group.Tweaks)
            {
                Assert.That(SecurityTweaks.Confirmation(tweak), Does.StartWith(tweak.TradeOff).And.EndWith(L.Get("Tweaks:LowerSecurityConfirm")), tweak.Id);
                Assert.That(SecurityTweaks.Confirmation(tweak).Contains(L.Get("Tweaks:LowerSecurityAntiCheat")),
                    Is.EqualTo(tweak.Id is SecurityTweaks.MemoryIntegrityId or SecurityTweaks.VbsId), tweak.Id);
            }
        });
    }

    [Test]
    public async Task NothingButTheUsersOwnConfirmationTurnsThemOn()
    {
        foreach (var tweak in Catalogue().Where(tweak => tweak.LowersSecurity))
        {
            // Bulk actions, playbooks and "reapply" all call this without the confirmation: it stops before touching the registry.
            Assert.That(await TweakService.Instance.ApplyTweakWithDetailsAsync(tweak, true), Is.EqualTo(L.Get("Tweaks:LowerSecurityOnlyByHand")), tweak.Id);
            Assert.That(await TweakService.Instance.ApplyTweakAsync(tweak, true), Is.False, tweak.Id);
            Assert.That(TweakService.IsRecommended(tweak), Is.False, tweak.Id);
            Assert.That(TweakService.IsReverted(tweak, appliedByUser: true, _ => true), Is.False, tweak.Id);
            Assert.That(RegistryTweaksPage.FilterByRisk([new TweakCategory { Tweaks = [tweak] }], "Caution"), Is.Empty, "They have their own filter");
            Assert.That(RegistryTweaksPage.FilterByRisk([new TweakCategory { Tweaks = [tweak] }], "Danger"), Has.Count.EqualTo(1));
        }
    }

    [Test]
    public void AfterARestartOnlyTheWayBackIsOfferedAgain()
    {
        var all = Catalogue();
        bool CanRetry(string id, bool enabled) =>
            RestartVerificationService.CanRetry(new() { TargetId = id, TargetEnabled = enabled }, all);
        Assert.Multiple(() =>
        {
            Assert.That(CanRetry(SecurityTweaks.CpuMitigationsId, true), Is.False);
            Assert.That(CanRetry(SecurityTweaks.CpuMitigationsId, false), Is.True);
            Assert.That(CanRetry(all.First(tweak => !tweak.LowersSecurity).Id, true), Is.True);
        });
    }

    [Test]
    public void PlaybooksCannotNameThem()
    {
        Catalogue();
        static bool CanRun(string id) => PlaybookService.Instance.Preflight(new Playbook { Name = "x", Steps =
            [new PlaybookStep { Type = PlaybookStepType.Tweak, ReferenceId = "builtin:" + id, Name = "x" }] }).CanRun;
        Assert.That(CanRun("disable_advertising_id"), Is.True);
        foreach (var tweak in Catalogue().Where(tweak => tweak.LowersSecurity)) Assert.That(CanRun(tweak.Id), Is.False, tweak.Id);
    }

    private static string Reason(string id, params (string Key, string Name, object Value)[] values) => SecurityTweaks.BlockReason(id,
        (key, name) => values.FirstOrDefault(value => value.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && value.Name == name).Value);

    [Test]
    public void UefiLocksAndPoliciesBlockTheChangeAndSayWhy()
    {
        var locked = L.Get("Tweaks:LowerSecurityUefiLock");
        var policy = L.Get("Tweaks:LowerSecurityPolicy");
        Assert.Multiple(() =>
        {
            Assert.That(Reason(SecurityTweaks.MemoryIntegrityId), Is.Empty);
            Assert.That(Reason(SecurityTweaks.MemoryIntegrityId, (Integrity, "Enabled", 1), (Guard, "Locked", 0)), Is.Empty);
            Assert.That(Reason(SecurityTweaks.MemoryIntegrityId, (Integrity, "Locked", 1)), Is.EqualTo(locked));
            Assert.That(Reason(SecurityTweaks.MemoryIntegrityId, (Policy, "HypervisorEnforcedCodeIntegrity", 1)), Is.EqualTo(locked));
            Assert.That(Reason(SecurityTweaks.MemoryIntegrityId, (Policy, "HypervisorEnforcedCodeIntegrity", 2)), Is.EqualTo(policy));
            Assert.That(Reason(SecurityTweaks.MemoryIntegrityId, (Mdm + "VirtualizationBasedTechnology", "HypervisorEnforcedCodeIntegrity", 2)), Is.EqualTo(policy));
            Assert.That(Reason(SecurityTweaks.MemoryIntegrityId, (Policy, "HypervisorEnforcedCodeIntegrity", 0)), Is.Empty);

            Assert.That(Reason(SecurityTweaks.VbsId, (Guard, "Locked", 1)), Is.EqualTo(locked));
            Assert.That(Reason(SecurityTweaks.VbsId, (Guard, "Mandatory", 1)), Is.EqualTo(locked));
            Assert.That(Reason(SecurityTweaks.VbsId, (Lsa, "LsaCfgFlags", 1)), Is.EqualTo(locked), "Credential Guard with a UEFI lock keeps VBS on");
            Assert.That(Reason(SecurityTweaks.VbsId, (Lsa, "LsaCfgFlags", 2)), Is.Empty);
            Assert.That(Reason(SecurityTweaks.VbsId, (Policy, "EnableVirtualizationBasedSecurity", 1)), Is.EqualTo(policy));
            Assert.That(Reason(SecurityTweaks.VbsId, (Mdm + "DeviceGuard", "EnableVirtualizationBasedSecurity", 1)), Is.EqualTo(policy));
            Assert.That(Reason(SecurityTweaks.VbsId, (Integrity, "Enabled", 1)), Is.EqualTo(L.Get("Tweaks:VbsMemoryIntegrityFirst")));

            Assert.That(Reason(SecurityTweaks.CpuMitigationsId, (Guard, "Locked", 1)), Is.Empty, "The lock is about VBS only");
        });
    }

    [Test]
    public void CpuMitigationsNeedBothValues() =>
        Assert.That(TweakService.GetCompositeRegistryChanges(SecurityTweaks.CpuMitigationsId).Select(change => (change.ValueName, change.Value)),
            Is.EqualTo(new (string, object?)[] { ("FeatureSettingsOverride", 3), ("FeatureSettingsOverrideMask", 3) }));

    [Test]
    public void ControlFlowGuardChangesOnlyItsOwnBits()
    {
        const string key = TweakCheckService.ImageOptions + @"\game.exe";
        var created = MitigationOptions.ToOff(key, null, MitigationOptions.ControlFlowGuard);
        var kept = MitigationOptions.ToOff(key, 0x0000_0100_0001_1000L, MitigationOptions.ControlFlowGuard);
        var grown = MitigationOptions.ToOff(key, 0x100, MitigationOptions.ControlFlowGuard);
        Assert.Multiple(() =>
        {
            Assert.That(created.Kind, Is.EqualTo(RegistryValueKind.Binary));
            Assert.That((byte[])created.Value!, Has.Length.EqualTo(24));
            Assert.That(MitigationOptions.IsOff(created.Value, MitigationOptions.ControlFlowGuard), Is.True);
            Assert.That(MitigationOptions.IsOff(created.Value, MitigationOptions.BottomUpAslr, MitigationOptions.HeapTerminate, MitigationOptions.HighEntropyAslr), Is.False);
            Assert.That(kept.Value, Is.EqualTo(0x0000_0200_0001_1000L), "Always on becomes always off; the rest stays");
            Assert.That(kept.Kind, Is.EqualTo(RegistryValueKind.QWord));
            Assert.That(((byte[])grown.Value!)[1], Is.EqualTo(1), "A short DWORD value keeps its bits");
            Assert.That(MitigationOptions.IsOff(grown.Value, MitigationOptions.ControlFlowGuard), Is.True);
        });
    }

    [Test]
    public void ProgramsThatShareANameWithWindowsAreRefused()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.Multiple(() =>
        {
            Assert.That(SecurityTweaks.CfgProgram(@"C:\Games\game.exe", System.IO.File.Exists), Is.EqualTo("game.exe"));
            Assert.That(SecurityTweaks.CfgProgram(@"C:\Games\svchost.exe", System.IO.File.Exists), Is.Null);
            Assert.That(SecurityTweaks.CfgProgram(@"C:\Games\explorer.exe", System.IO.File.Exists), Is.Null);
            Assert.That(SecurityTweaks.CfgProgram(windows + @"\Temp\x.exe", _ => false), Is.Null);
            Assert.That(SecurityTweaks.CfgProgram(@"C:\Games\game.dll", _ => false), Is.Null);
            Assert.That(SecurityTweaks.CfgProgram(@"C:\Games\.exe", _ => false), Is.Null);
        });
    }

    [Test]
    public void TweakCheckShowsTheUsersOwnChoiceInsteadOfDamage()
    {
        object? Read(KeyValuePair<string, string> value) => value.Value.StartsWith("FeatureSettings", StringComparison.Ordinal) ? 3 : null;
        TweakCheck Mitigations(Func<string, string, bool>? mine) => TweakCheckService.Evaluate(Read, null, "Normal", mine).Single(check => check.Id == "Mitigations");
        var unknown = Mitigations((_, _) => false);
        var mine = Mitigations((_, name) => name == "FeatureSettingsOverride");

        const string key = TweakCheckService.ImageOptions + @"\game.exe";
        var off = MitigationOptions.ToOff(key, null, MitigationOptions.ControlFlowGuard).Value;
        TweakCheck Cfg(Func<string, bool>? chosen) => TweakCheckService.EvaluateSelectable(
            [new ProgramOptions(key, "game.exe", off, new Dictionary<string, object>())], [], [(key, "MitigationOptions")], chosen).Single(check => check.Id == "ProgramCfg");
        Assert.Multiple(() =>
        {
            Assert.That(unknown.Status, Is.EqualTo(TweakCheckStatus.Flagged));
            Assert.That(unknown.CanRepair, Is.True);
            Assert.That(mine.Status, Is.EqualTo(TweakCheckStatus.Review));
            Assert.That(mine.CanRepair, Is.False, "Undo restores the previous value; deleting it could drop a protective one");
            Assert.That(mine.Managed, Has.Count.EqualTo(2));
            Assert.That(mine.Explanation, Does.EndWith(L.Get("Devices:CheckSetByTweakHub")));
            Assert.That(unknown.Explanation, Does.Not.Contain(L.Get("Devices:CheckSetByTweakHub")));
            Assert.That(Cfg(_ => true).Items.Single().Detail, Does.EndWith(L.Get("Devices:CheckItemSetByTweakHub")));
            Assert.That(Cfg(_ => true).Managed, Is.Empty, "Undoing repairs must not undo the user's choice");
            Assert.That(Cfg(null).Managed, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void PlaybooksNeitherCopyNorConfirmProtectionsTheUserTurnedOff()
    {
        var mine = new TweakCheck("Mitigations", TweakCheckStatus.Review, "", []) { SetByTweakHub = true };
        var fine = new TweakCheck("Mitigations", TweakCheckStatus.Ok, "", []);
        Assert.Multiple(() =>
        {
            Assert.That(PlaybookService.TweakCheckSteps([mine]), Is.Empty, "The backup belongs to the user's choice, not to a repair");
            Assert.That(PlaybookService.TweakCheckSteps([fine]).Count(), Is.EqualTo(1));
            Assert.That(PlaybookService.WithoutRepair(mine), Is.EqualTo((false, mine.Explanation)), "The protections are off, so the step is not done");
            Assert.That(PlaybookService.WithoutRepair(fine).Success, Is.True);
        });
    }

    [Test]
    public void ProtectionsTurnedOffByAnotherToolAreNotReportedAsBack()
    {
        // Without a backup there is nothing to put back, and an empty restore must not look like a success.
        foreach (var tweak in Catalogue().Where(tweak => tweak.LowersSecurity))
        {
            Assert.That(TweakService.MissingBackup(tweak, enable: false, _ => false), Is.EqualTo(L.Get("Tweaks:NoBackupAvailable")), tweak.Id);
            Assert.That(TweakService.MissingBackup(tweak, enable: false, _ => true), Is.Empty, tweak.Id);
            Assert.That(TweakService.MissingBackup(tweak, enable: true, _ => false), Is.Empty, tweak.Id);
        }
    }

    [Test]
    public void SecurityPageNamesTheUsersOwnChoice()
    {
        const string json = """{"VbsStatus":2,"MemoryIntegrityRunning":false,"MemoryIntegrityConfigured":false}""";
        string Detail(bool mine) => SecurityService.ParseSnapshot(json, integrityOffByTweakHub: mine).Checks.Single(check => check.Id == "MemoryIntegrity").Detail;
        Assert.That(Detail(true), Does.EndWith(L.Get("Security:MemoryIntegrityOffByTweakHub")));
        Assert.That(Detail(false), Does.Not.Contain(L.Get("Security:MemoryIntegrityOffByTweakHub")));
    }
}
