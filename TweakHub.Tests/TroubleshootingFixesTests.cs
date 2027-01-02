using System.IO;
using Microsoft.Win32;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class TroubleshootingFixesTests
{
    private const string Dwm = TroubleshootingFixes.Dwm;
    private const string Graphics = TroubleshootingFixes.GraphicsDrivers;

    [Test]
    public void EachFixWritesItsOwnValueAndNeedsARestart()
    {
        var fixes = TroubleshootingFixes.Create();

        Assert.That(fixes.Select(fix => (fix.RegistryPath, fix.RegistryKey, fix.EnabledValue)), Is.EqualTo(new (string, string, object?)[]
        {
            (Dwm, "OverlayTestMode", 5),
            (Graphics, "DisableOverlays", 1),
            (Dwm, "OverlayMinFPS", 0),
            (Graphics, "TdrDelay", 10),
            (Graphics, "HwSchMode", 1)
        }));
        Assert.That(fixes.All(fix => fix.RequiresRestart && fix.Type == Models.TweakType.Registry), Is.True);
        Assert.That(fixes.SelectMany(fix => new[] { fix.Name, fix.Description, fix.TradeOff }), Has.None.Empty.And.None.Contains("Troubleshooting:"));
    }

    [Test]
    public void TheFixesAreNotOptimizations()
    {
        TweakService.Instance.LoadTweaks();
        var listed = TweakService.Instance.TweakCategories.SelectMany(category => category.Tweaks).Select(tweak => tweak.Id);
        var fixes = TweakService.Instance.TroubleshootingTweaks.Select(tweak => tweak.Id).ToList();

        Assert.That(fixes, Has.Count.EqualTo(5));
        Assert.That(listed.Intersect(fixes), Is.Empty);
        // Still found by restore all and by the check after a restart.
        Assert.That(TweakService.Instance.ManagedTweaks.Select(tweak => tweak.Id), Is.SupersetOf(fixes));
    }

    [TestCase(TroubleshootingFixes.HagsOffId, 2, true)]
    [TestCase(TroubleshootingFixes.HagsOffId, 1, false)]
    [TestCase("optimize_flip_model", 1, true)]
    [TestCase("optimize_flip_model", 2, false)]
    [TestCase("troubleshoot_tdr_delay", 2, false)]
    public void GpuSchedulingBelongsToWhoeverWroteItLast(string id, int lastWrite, bool taken) =>
        Assert.That(TroubleshootingFixes.HwSchModeTaken(id, Graphics, "HwSchMode", (_, _) => lastWrite), Is.EqualTo(taken));

    [Test]
    public void MpoTurnedOffHereIsShownAsTheUsersChoiceWithoutARepair()
    {
        TweakCheck Mpo(Func<string, string, bool>? setByTweakHub) => TweakCheckService.Evaluate(
                name => name.Key == Dwm && name.Value == "OverlayTestMode" ? 5 : null, new Dictionary<string, string>(), "Normal", setByTweakHub)
            .Single(check => check.Id == "Mpo");

        var ours = Mpo((key, name) => key == Dwm && name == "OverlayTestMode");
        var foreign = Mpo(null);

        Assert.Multiple(() =>
        {
            Assert.That((ours.Status, ours.SetByTweakHub, ours.Repair.Count), Is.EqualTo((TweakCheckStatus.Review, true, 0)));
            Assert.That((foreign.Status, foreign.SetByTweakHub, foreign.Repair.Count), Is.EqualTo((TweakCheckStatus.Flagged, false, 1)));
        });
    }

    // On keys of the test's own: the values a fix writes, over and without a previous value.
    [TestCase(null)]
    [TestCase(0)]
    [TestCase(8)]
    public async Task TurningAFixOffPutsThePreviousStateBack(int? before)
    {
        var folder = Directory.CreateTempSubdirectory("TweakHubTests-");
        var subKey = $@"Software\TweakHubTests\{Guid.NewGuid():N}";
        var key = $@"HKEY_CURRENT_USER\{subKey}";
        try
        {
            using (var created = Registry.CurrentUser.CreateSubKey(subKey))
                if (before is { } value) created.SetValue("TdrDelay", value, RegistryValueKind.DWord);
            var registry = new RegistryService(folder.FullName);
            var fix = TroubleshootingFixes.Create().Single(item => item.RegistryKey == "TdrDelay");
            fix.RegistryPath = key;

            Assert.That(await registry.ApplyTweakWithDetailsAsync(fix, true), Is.Null);
            Assert.That(Registry.GetValue(key, "TdrDelay", null), Is.EqualTo(10));
            Assert.That(await registry.ApplyTweakWithDetailsAsync(fix, false), Is.Null);
            Assert.That(Registry.GetValue(key, "TdrDelay", null), Is.EqualTo(before));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
            folder.Delete(recursive: true);
        }
    }
}
