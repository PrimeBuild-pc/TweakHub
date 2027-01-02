using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class SetupHardwareTests
{
    private static readonly Guid Display = new("4d36e968-e325-11ce-bfc1-08002be10318");
    private static readonly Guid Media = new("4d36e96c-e325-11ce-bfc1-08002be10318");

    private static DeviceNode Node(string vendor, string name, Guid? type = null) =>
        new($@"PCI\VEN_{vendor}&DEV_73A5&SUBSYS_05041043&REV_C0\6&0", null, type ?? Display, null, name);

    [Test]
    public void DetectsTheVendorsFromDisplayAdaptersOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SetupHardware.Detect([Node("1002", "AMD Radeon RX 6950 XT")], false), Is.EqualTo(new SetupHardware(false, true, true, false)));
            Assert.That(SetupHardware.Detect([Node("10de", "NVIDIA GeForce RTX 5060 Ti"), Node("1002", "AMD Radeon(TM) Graphics")], true),
                Is.EqualTo(new SetupHardware(true, true, false, true)));
            Assert.That(SetupHardware.Detect([Node("1002", "AMD High Definition Audio Device", Media)], false), Is.EqualTo(new SetupHardware(false, false, false, false)));
        });
    }

    [TestCase("AMD Radeon RX 6950 XT", true)]
    [TestCase("AMD Radeon RX 9070 XT", true)]
    [TestCase("AMD Radeon RX 7900M", true)]
    [TestCase("AMD Radeon(TM) RX 6600M", true)]
    [TestCase("AMD Radeon RX 5700 XT", false)]
    [TestCase("Radeon RX 580 Series", false)]
    [TestCase("AMD Radeon 780M Graphics", false)]
    [TestCase("NVIDIA GeForce RTX 5060 Ti", false)]
    public void KnowsTheRadeonGeneration(string name, bool expected) => Assert.That(SetupHardware.IsRadeon6000OrNewer(name), Is.EqualTo(expected));

    [Test]
    public void SuggestsByHardwareAndPreset()
    {
        string[] Names(SetupHardware pc, bool gaming) => SetupHardware.Recommend(pc, gaming).Select(item => item.Tool).ToArray();
        var nvidia = new SetupHardware(true, false, false, false);
        var amd = new SetupHardware(false, true, true, true);
        Assert.Multiple(() =>
        {
            Assert.That(Names(nvidia, false), Is.EqualTo(new[] { "NVIDIA App", "NVIDIA FrameView", "Fan Control" }));
            Assert.That(Names(nvidia, true), Does.Contain("NVIDIA Profile Inspector").And.Not.Contain("RadeonTuner"));
            Assert.That(Names(amd, false), Is.EqualTo(new[] { "AMD Graphics Drivers", "BatteryHub" }));
            Assert.That(Names(amd, true), Does.Contain("RadeonTuner").And.Contain("AMDNR").And.Contain("OptiScaler"));
            Assert.That(Names(amd with { Radeon6000 = false }, true), Does.Contain("RadeonTuner").And.Not.Contain("AMDNR").And.Not.Contain("OptiScaler"));
            Assert.That(Names(new(true, true, true, false), true), Does.Contain("NVIDIA App").And.Contain("AMD Graphics Drivers"), "several cards add up");
        });
    }

    [Test]
    public void EverySuggestionIsInTheCatalogue()
    {
        ShortcutService.Instance.LoadExternalTools();
        var names = ShortcutService.Instance.ExternalTools.Select(tool => tool.Name).ToHashSet();
        foreach (var laptop in new[] { true, false })
            Assert.That(SetupHardware.Recommend(new(true, true, true, laptop), true).Select(item => item.Tool), Is.All.Matches<string>(names.Contains));
    }

    [Test]
    public void EachSetupPresetHasOneBrowserAndTheEssentials()
    {
        ShortcutService.Instance.LoadExternalTools();
        var browsers = ShortcutService.Instance.ExternalTools.Where(tool => tool.Category == "Web Browsers").Select(tool => tool.WingetId).ToArray();
        foreach (var (key, ids) in TweakHub.Views.ExternalToolsPage.Presets.Take(TweakHub.Views.ExternalToolsPage.SetupPresetCount))
            Assert.That(ids.Count(browsers.Contains), Is.EqualTo(1), key);
    }
}
