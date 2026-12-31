using System.IO;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class NvidiaAppSettingsTests
{
    private const string Config = "<Settings>\r\n  <Setting name='EnableAutomaticDriverDownload' value='0' />\r\n  <Setting name='EnableAutomaticApplyOPS' value='1' />\r\n</Settings>";
    private readonly Dictionary<string, int> _registry = [];
    private string _path = string.Empty, _account = string.Empty;
    private NvidiaAppSettingsService _service = null!;

    [SetUp]
    public void SetUp()
    {
        _registry.Clear();
        _path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".xml");
        File.WriteAllText(_path, Config);
        _account = _path + ".json";
        _service = new(_path, _account, name => _registry.TryGetValue(name, out var value) ? value : null, (name, value) => _registry[name] = value);
    }

    [TearDown]
    public void TearDown()
    {
        File.Delete(_path);
        File.Delete(_account);
    }

    [Test]
    public void ASwitchChangesOnlyItsOwnDigit()
    {
        Assert.That(_service.Read(NvidiaAppFeature.GameOptimization), Is.True);
        _service.Write(NvidiaAppFeature.GameOptimization, false);
        Assert.That(File.ReadAllText(_path), Is.EqualTo(Config.Replace("ApplyOPS' value='1'", "ApplyOPS' value='0'")));
        _service.Write(NvidiaAppFeature.GameOptimization, true);
        Assert.That(File.ReadAllText(_path), Is.EqualTo(Config));
        Assert.That(_service.Read(NvidiaAppFeature.DriverDownload), Is.False);
    }

    [Test]
    public void TheOverlayNeedsBothItsValuesAndIsHiddenWithoutThem()
    {
        Assert.That(_service.Read(NvidiaAppFeature.Overlay), Is.Null);
        _service.Write(NvidiaAppFeature.Overlay, true);
        Assert.That(_registry, Is.EquivalentTo(new Dictionary<string, int> { ["IsShadowPlayEnabled"] = 1, ["IsShadowPlayEnabledUser"] = 1 }));
        Assert.That(_service.Read(NvidiaAppFeature.Overlay), Is.True);
    }

    [Test]
    public void UsageDataSwitchesBetweenTheTwoKnownValuesOnly()
    {
        Assert.That(_service.Read(NvidiaAppFeature.UsageData), Is.Null, "No account file");
        File.WriteAllText(_account, "{\"privacySettings\":\"RequiredOnly\"}");
        Assert.That(_service.Read(NvidiaAppFeature.UsageData), Is.False);
        _service.Write(NvidiaAppFeature.UsageData, true);
        Assert.That(File.ReadAllText(_account), Is.EqualTo("{\"privacySettings\":\"RequiredFunctional\"}"));
        _service.Write(NvidiaAppFeature.UsageData, false);
        Assert.That(File.ReadAllText(_account), Is.EqualTo("{\"privacySettings\":\"RequiredOnly\"}"));

        File.WriteAllText(_account, "{\"privacySettings\":\"Everything\"}");
        Assert.That(_service.Read(NvidiaAppFeature.UsageData), Is.Null);
        Assert.Throws<IOException>(() => _service.Write(NvidiaAppFeature.UsageData, false));
        Assert.That(File.ReadAllText(_account), Does.Contain("Everything"), "An unknown choice is not overwritten");
    }

    [Test]
    public void AMissingAppOffersNothing()
    {
        File.Delete(_path);
        Assert.That(_service.Read(NvidiaAppFeature.DriverDownload), Is.Null);
    }
}
