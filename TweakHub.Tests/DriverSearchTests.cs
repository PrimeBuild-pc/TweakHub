using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class DriverSearchTests
{
    [Test]
    public void InventorySeparatesMissingDisabledAndAbsentEvenWithTheSameName()
    {
        PnpDeviceInfo Device(int problem, bool present = true) => new($"dev{problem}", "PCI device", "", "", present, problem, "", "", "");
        var problems = DriverSearchService.Problems([Device(45, false), Device(22), Device(10), Device(28)]);
        Assert.That(problems.Select(d => d.Problem), Is.EqualTo(new[] { 28, 10, 22, 45 }));
    }

    [Test]
    public void LauncherRequiresOneRegisteredApplication()
    {
        Assert.That(TweakHub.Views.MissingDriversView.UniqueLauncher([]), Is.Null);
        Assert.That(TweakHub.Views.MissingDriversView.UniqueLauncher(["first","second"]), Is.Null);
        Assert.That(TweakHub.Views.MissingDriversView.UniqueLauncher(["Tools.App","tools.app"]), Is.EqualTo("Tools.App"));
    }

    [Test]
    public void MatchingRequiresExactIdAndEmptyResultsPreserveTheSearchOutcome()
    {
        var good = new DriverSearchService.Candidate("A", "OEM", @"PCI\VEN_1234&DEV_5678");
        var search = new DriverSearchService.Result("Complete", [good, good with { HardwareId = good.HardwareId + "0" }], "");
        Assert.That(DriverSearchService.Match(search, [good.HardwareId.ToLowerInvariant()]).Candidates, Is.EqualTo(new[] { good }));
        Assert.That(DriverSearchService.Match(search, ["other"]).State, Is.EqualTo("None"));
        Assert.That(DriverSearchService.Match(search, []).State, Is.EqualTo("Unavailable"));
        foreach (var state in new[] { "Policy", "Unavailable" })
            Assert.That(DriverSearchService.Match(new(state, [], "error"), ["other"]).State, Is.EqualTo(state));
    }
}
