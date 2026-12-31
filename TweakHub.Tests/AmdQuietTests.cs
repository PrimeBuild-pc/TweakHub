using NUnit.Framework;
using Microsoft.Win32;
using TweakHub.Services;

namespace TweakHub.Tests;

[TestFixture]
public class AmdQuietTests
{
    [Test]
    public void ValuesAreTheOnesAdrenalinWritesWhenItsSwitchesAreOff()
    {
        var values = AmdQuietService.Values.ToDictionary(change => change.ValueName);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(values["CN_Hide_Toast_Notification"].Value, Is.EqualTo("true"));
            Assert.That(values["CN_Hide_FeatureData"].Value, Is.EqualTo("true"));
            Assert.That(values["HotkeysDisabled"].Value, Is.EqualTo(1));
            Assert.That(values["KeepUpToDate"].Value, Is.Zero);
            Assert.That(values.Values.Where(change => change.Value is string).Select(change => change.Kind),
                Is.All.EqualTo(RegistryValueKind.String));
        }
    }

    [Test]
    public void AmdStreamingAudioDeviceHasItsOwnRule() =>
        Assert.That(DeviceService.MatchRule(@"ROOT\AMDSAFD&FUN_01\0000", "AMD Streaming Audio Device")?.Id, Is.EqualTo("AmdStreamingAudio"));
}
