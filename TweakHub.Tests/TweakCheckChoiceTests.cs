using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class TweakCheckChoiceTests
{
    private static NvidiaSettingState Nvidia(uint id, uint? value) =>
        new(NvidiaSettingsService.Settings.Single(setting => setting.Id == id), true, new DrsValue(value, value is not null), null);

    private static Dictionary<string, TweakCheckStatus> Evaluate((Guid, string, uint?)? plan, bool? vmp, params NvidiaSettingState[] nvidia) =>
        TweakCheckService.EvaluateChoices(plan, vmp, nvidia).ToDictionary(check => check.Id, check => check.Status);

    [Test]
    public void PerformanceChoicesAreListedForReview()
    {
        var checks = TweakCheckService.EvaluateChoices((Guid.NewGuid(), "Copy of Ultimate", 1), true,
            [Nvidia(NvidiaSettingsService.PowerMode, 1), Nvidia(NvidiaSettingsService.GameFilters, null)]);

        Assert.That(checks.Select(check => check.Status), Has.All.EqualTo(TweakCheckStatus.Review));
        Assert.That(checks.Select(check => check.Id), Is.EqualTo(new[] { "PowerPlan", "VirtualMachinePlatform", "NvidiaPowerMode", "NvidiaAnsel" }));
        // Each one is changed, and undone, on the page that owns it.
        Assert.That(checks.Select(check => check.CanRepair), Has.All.False);
        Assert.That(checks.Select(check => check.Title), Has.None.StartsWith("Devices:"));
    }

    [Test]
    public void RecommendedValuesAreOk() => Assert.That(Evaluate((PowerPlanService.Balanced, "Balanced", 2), false,
        Nvidia(NvidiaSettingsService.PowerMode, 5), Nvidia(NvidiaSettingsService.GameFilters, 0)).Values, Has.All.EqualTo(TweakCheckStatus.Ok));

    [Test]
    public void BuiltInHighPerformancePlanIsRecognisedById() => Assert.That(
        Evaluate((new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"), "High performance", null), null)["PowerPlan"],
        Is.EqualTo(TweakCheckStatus.Review));

    [Test]
    public void UnreadStatesAreLeftOut() => Assert.That(TweakCheckService.EvaluateChoices(null, null, null), Is.Empty);
}
