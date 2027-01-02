using TweakHub.Models;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class TweakCatalogueTests
{
    [Test]
    public void CatalogueContainsOnlyApprovedTweaks()
    {
        var service = TweakService.Instance;
        service.LoadTweaks();
        var tweaks = service.TweakCategories.SelectMany(category => category.Tweaks).ToList();

        Assert.That(tweaks.Select(tweak => tweak.Id), Is.EquivalentTo(new[]
        {
            "cpu_priority_separation",
            "disable_cpu_throttling",
            "disable_power_throttling",
            "disable_hibernation",
            "disable_core_parking",
            "high_performance_power_plan",
            "optimize_network_throttling",
            "optimize_network_for_gaming",
            "limit_background_updates",
            "disable_mouse_acceleration",
            "disable_fullscreen_optimizations",
            "optimize_flip_model",
            NvidiaMemoryTweak.Id,
            "disable_game_bar",
            "reduce_menu_delay",
            "disable_startup_delay",
            "enable_taskbar_end_task",
            "show_explorer_extensions",
            "hide_explorer_history",
            "disable_sysmain",
            "disable_prefetch",
            "disable_windows_ai_policies",
            "disable_wpbt",
            "prevent_device_metadata",
            "disable_device_coinstallers",
            "disable_notifications_calendar",
            "disable_advertising_id",
            "disable_tailored_experiences",
            "disable_activity_history",
            "disable_telemetry",
            "disable_consumer_content",
            "disable_bing_search",
            "browser_privacy_policies",
            "browser_no_background",
            "browser_security_policies",
            "disable_windows_search",
            "disable_fast_startup",
            "power_policy_no_auto_sleep",
            "power_policy_disable_sleep",
            "detailed_bsod",
            "disable_automatic_driver_updates",
            "manual_windows_updates",
            "disable_animations",
            "disable_transparency",
            "optimize_visual_effects",
            SecurityTweaks.MemoryIntegrityId,
            SecurityTweaks.VbsId,
            SecurityTweaks.CpuMitigationsId,
            SecurityTweaks.SmbSigningId
        }));
        Assert.That(
            tweaks.Where(tweak => new[]
            {
                "cpu_priority_separation",
                "disable_cpu_throttling",
                "disable_core_parking",
                "high_performance_power_plan",
                "optimize_network_throttling",
                "optimize_network_for_gaming",
                "disable_sysmain",
                "disable_prefetch",
                "disable_windows_ai_policies",
                "disable_wpbt",
                "prevent_device_metadata",
                "disable_device_coinstallers",
                "disable_notifications_calendar",
                "disable_activity_history",
                "disable_telemetry",
                "disable_windows_search",
                "disable_automatic_driver_updates",
                "manual_windows_updates"
            }.Contains(tweak.Id)),
            Has.All.Property("RiskLevel").GreaterThanOrEqualTo(3));
    }

    [TestCase(@"PCI\VEN_10DE&DEV_1234", @"{4d36e968-e325-11ce-bfc1-08002be10318}\0002", "nvlddmkm", true)]
    [TestCase(@"PCI\VEN_1002&DEV_1234", @"{4d36e968-e325-11ce-bfc1-08002be10318}\0002", "amdkmdag", false)]
    [TestCase(@"PCI\VEN_10DE&DEV_1234", @"{4d36e968-e325-11ce-bfc1-08002be10318}\0002", "BasicDisplay", false)]
    [TestCase(@"PCI\VEN_10DE&DEV_1234", @"{4d36e96c-e325-11ce-bfc1-08002be10318}\0002", "nvlddmkm", false)]
    public void ContiguousMemoryTargetsOnlyNvidiaDisplayDriverKeys(string deviceId, string driverKey, string service, bool expected)
    {
        var change = NvidiaMemoryTweak.ChangeFor(deviceId, driverKey, service);
        if (!expected)
        {
            Assert.That(change, Is.Null);
            return;
        }

        Assert.That(change, Is.EqualTo(new RegistryValueChange(
            @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Class\" + driverKey,
            "PreferSystemMemoryContiguous", 1, Microsoft.Win32.RegistryValueKind.DWord)));
    }

    [Test]
    public void BrowserTweaksWriteOnlyBrowserPolicyKeys()
    {
        foreach (var id in new[] { "browser_privacy_policies", "browser_no_background", "browser_security_policies" })
        {
            var changes = TweakService.GetCompositeRegistryChanges(id);
            Assert.That(changes, Is.Not.Empty, id);
            Assert.That(changes.Select(change => change.KeyPath), Has.All.StartsWith(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\"), id);
            Assert.That(changes.Select(change => (change.KeyPath, change.ValueName)), Is.Unique, id);
        }
        Assert.That(TweakService.GetCompositeRegistryChanges("browser_privacy_policies").Select(change => change.ValueName),
            Does.Contain("MetricsReportingEnabled").And.Contain("DiagnosticData").And.Contain("BraveP3AEnabled").And.Contain("DisableTelemetry"));
    }

    [Test]
    public void CompositePrivacyTweaksContainEveryRequiredRegistryValue()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TweakService.GetCompositeRegistryChanges("disable_windows_ai_policies").Select(change => change.ValueName),
                Is.EquivalentTo(new[] { "SettingsPageVisibility", "DisableAIFeatures", "TurnOffWindowsCopilot", "DisableAIDataAnalysis", "AllowRecallEnablement", "DisableClickToDo", "DisableCocreator", "DisableGenerativeFill", "DisableImageCreator" }));
            Assert.That(TweakService.GetCompositeRegistryChanges("disable_telemetry").Select(change => change.ValueName),
                Is.EquivalentTo(new[] { "AllowTelemetry", "DoNotShowFeedbackNotifications", "NumberOfSIUFInPeriod", "Start" }));
            Assert.That(TweakService.GetCompositeRegistryChanges("disable_bing_search").Select(change => change.ValueName),
                Is.EquivalentTo(new[] { "DisableSearchBoxSuggestions", "BingSearchEnabled", "IsDynamicSearchBoxEnabled" }));
            Assert.That(TweakService.GetCompositeRegistryChanges("disable_consumer_content").Select(change => change.ValueName),
                Does.Contain("DisableWindowsConsumerFeatures").And.Contain("SilentInstalledAppsEnabled"));
            Assert.That(TweakService.GetCompositeRegistryChanges("disable_device_coinstallers").Select(change => change.ValueName),
                Is.EquivalentTo(new[] { "SearchOrderConfig", "DisableCoInstallers" }));
            Assert.That(TweakService.GetCompositeRegistryChanges("disable_notifications_calendar").Select(change => change.ValueName),
                Is.EquivalentTo(new[] { "DisableNotificationCenter", "ToastEnabled" }));
            Assert.That(TweakService.GetCompositeRegistryChanges("disable_activity_history").Select(change => change.ValueName),
                Is.EquivalentTo(new[] { "EnableActivityFeed", "PublishUserActivities", "UploadUserActivities" }));
        });
    }

    [Test]
    public void RecommendedSetIsWhatWasReviewed()
    {
        var service = TweakService.Instance;
        service.LoadTweaks();

        Assert.That(TweakService.RecommendedWindowsUpdatePreset, Is.EqualTo(WindowsUpdatePreset.Security));
        Assert.That(service.TweakCategories.SelectMany(category => category.Tweaks).Where(TweakService.IsRecommended).Select(tweak => tweak.Id),
            Is.EquivalentTo(new[]
            {
                "cpu_priority_separation", "limit_background_updates", "disable_mouse_acceleration", "optimize_flip_model",
                "reduce_menu_delay", "enable_taskbar_end_task", "disable_windows_ai_policies", "prevent_device_metadata",
                "disable_advertising_id", "disable_tailored_experiences", "disable_activity_history", "disable_telemetry",
                "browser_privacy_policies", "browser_no_background", "browser_security_policies", "disable_fast_startup",
                "detailed_bsod", "disable_automatic_driver_updates", "disable_animations", "disable_transparency"
            }));
    }

    [Test]
    public void EveryTweakIsClassifiedAndDocumentedOnesHaveASource()
    {
        var service = TweakService.Instance;
        service.LoadTweaks();
        var tweaks = service.ManagedTweaks.ToList();

        Assert.Multiple(() =>
        {
            Assert.That(tweaks.Where(tweak => tweak.Evidence == TweakEvidence.Unclassified || tweak.Cost == TweakCost.Unclassified)
                .Select(tweak => tweak.Id), Is.Empty, "Set Evidence and Cost");
            Assert.That(tweaks.Where(tweak => tweak.Evidence == TweakEvidence.Documented && tweak.DocumentationUri?.Scheme != Uri.UriSchemeHttps)
                .Select(tweak => tweak.Id), Is.Empty, "Documented needs a source");
            Assert.That(tweaks.Where(tweak => TweakService.IsRecommended(tweak)
                    && (tweak.Evidence == TweakEvidence.Anecdotal || tweak.Cost == TweakCost.High)).Select(tweak => tweak.Id), Is.Empty);
        });
    }

    [Test]
    public void OnlyEvidenceAtLittleCostIsRecommended()
    {
        var recommended = from evidence in Enum.GetValues<TweakEvidence>()
                          from cost in Enum.GetValues<TweakCost>()
                          where TweakService.IsRecommended(new() { Id = "any", Evidence = evidence, Cost = cost })
                          select (evidence, cost);

        Assert.That(recommended, Is.EquivalentTo(new[]
        {
            (TweakEvidence.Documented, TweakCost.Free), (TweakEvidence.Documented, TweakCost.Small),
            (TweakEvidence.Measured, TweakCost.Free), (TweakEvidence.Measured, TweakCost.Small)
        }));
        Assert.That(TweakService.IsRecommended(new() { Id = "any", Evidence = TweakEvidence.Measured, Cost = TweakCost.Free, LowersSecurity = true }), Is.False);
    }

    // On a fresh system "Apply recommended" applies the preset first; a tweak writing one of its values would then fail.
    [Test]
    public void RecommendedTweaksNeverWriteWhatTheRecommendedPresetOwns()
    {
        var service = TweakService.Instance;
        service.LoadTweaks();
        var recommended = service.TweakCategories.SelectMany(category => category.Tweaks).Where(TweakService.IsRecommended).ToList();
        var single = TweakService.NotSetByPreset(recommended, TweakService.RecommendedWindowsUpdatePreset);

        Assert.That(recommended.Except(single).Select(tweak => tweak.Id),
            Is.EquivalentTo(new[] { "prevent_device_metadata", "disable_automatic_driver_updates" }));
        Assert.That(single.Where(tweak => WindowsUpdatePresetService.IncludesRegistryValue(tweak.RegistryPath, tweak.RegistryKey) ||
            TweakService.GetCompositeRegistryChanges(tweak.Id)
                .Any(change => WindowsUpdatePresetService.IncludesRegistryValue(change.KeyPath, change.ValueName)))
            .Select(tweak => tweak.Id), Is.Empty);
        Assert.That(TweakService.NotSetByPreset(recommended, WindowsUpdatePreset.Default), Is.EqualTo(recommended));
    }

    [TestCase("power_policy_no_auto_sleep", 6)]
    [TestCase("power_policy_disable_sleep", 3)]
    public void SleepPoliciesOnlyChangeThePluggedInSettings(string id, int count)
    {
        var changes = TweakService.GetCompositeRegistryChanges(id);
        Assert.That(changes, Has.Count.EqualTo(count));
        Assert.That(changes.Select(change => change.ValueName), Has.None.EqualTo("DCSettingIndex"));
        Assert.That(changes.Where(change => change.KeyPath.Contains(@"\Power\PowerSettings\")),
            Has.All.Matches<RegistryValueChange>(change => change.ValueName == "ACSettingIndex" && Equals(change.Value, 0)));
    }

    [TestCase(null, "SwapEffectUpgradeEnable=1;")]
    [TestCase("", "SwapEffectUpgradeEnable=1;")]
    [TestCase("VRROptimizeEnable=0;AutoHDREnable=1;", "VRROptimizeEnable=0;AutoHDREnable=1;SwapEffectUpgradeEnable=1;")]
    [TestCase("SwapEffectUpgradeEnable=0;VRROptimizeEnable=0;", "SwapEffectUpgradeEnable=1;VRROptimizeEnable=0;")]
    [TestCase("SwapEffectUpgradeEnable=1;AutoHDREnable=0;", "SwapEffectUpgradeEnable=1;AutoHDREnable=0;")]
    public void FlipModelKeepsTheOtherDirectXSettingsInPlace(string? current, string expected)
    {
        Assert.That(TweakService.WithDirectXSetting(current, "SwapEffectUpgradeEnable", "1"), Is.EqualTo(expected));
    }

    [Test]
    public void FlipModelLeavesMultiplaneOverlayToTweakCheckAndKeepsTheCurrentDirectXString()
    {
        var changes = TweakService.GetCompositeRegistryChanges("optimize_flip_model");
        Assert.Multiple(() =>
        {
            Assert.That(changes.Select(change => change.ValueName), Does.Not.Contain("OverlayTestMode"));
            Assert.That(changes.Select(change => change.ValueName), Does.Not.Contain("AutoGameModeEnabled"));
            Assert.That(changes.Single(change => change.ValueName == "GameDVR_FSEBehaviorMode").Value,
                Is.EqualTo(TweakService.OtherFullscreenValue("disable_fullscreen_optimizations")));
            Assert.That(TweakService.OtherFullscreenValue("optimize_flip_model"), Is.EqualTo(2));
            Assert.That(changes.Single(change => change.ValueName == "HwSchMode").Value, Is.EqualTo(2));
            Assert.That((string)changes.Single(change => change.ValueName == "DirectXUserGlobalSettings").Value!,
                Does.Contain("SwapEffectUpgradeEnable=1;"));
        });
    }

    [TestCase("8086", false, "*InterruptModeration")]
    [TestCase("8086", true, "MIMOPowerSaveMode")]
    [TestCase("10EC", false, "EnableGreenEthernet")]
    [TestCase("0BDA", false, "EnableGreenEthernet")]
    public void NetworkPresetHasDocumentedSettingsForIntelAndRealtek(string vendor, bool wireless, string keyword)
    {
        Assert.That(NetworkAdapterService.SettingsFor(vendor, wireless).Select(setting => setting.Keyword), Does.Contain(keyword));
    }

    [TestCase("10EC", true)]
    [TestCase("0BDA", true)]
    [TestCase("1969", false)]
    [TestCase("1D6A", false)]
    [TestCase("14E4", false)]
    [TestCase("", false)]
    public void NetworkPresetLeavesUndocumentedAdaptersAlone(string vendor, bool wireless)
    {
        Assert.That(NetworkAdapterService.SettingsFor(vendor, wireless), Is.Empty);
    }

    [TestCase(@"PCI\VEN_8086&DEV_125C", "8086")]
    [TestCase(@"PCI\VEN_10ec&DEV_8125&SUBSYS_E0001458", "10EC")]
    [TestCase(@"USB\VID_0BDA&PID_8156", "0BDA")]
    [TestCase(@"ROOT\NET\0000", "")]
    [TestCase(null, "")]
    public void NetworkAdapterVendorComesFromTheHardwareId(string? hardwareId, string expected)
    {
        Assert.That(NetworkAdapterService.VendorId(hardwareId), Is.EqualTo(expected));
    }

    [Test]
    public void NetworkPresetDefaultsToTheConnectedSupportedAdapters()
    {
        RegistryValueChange[] change = [new(@"HKEY_LOCAL_MACHINE\x", "*EEE", "0")];
        var wired = new NetworkAdapter("{1}", "Ethernet", "I226-V", "Intel", false, true, change);
        var wifi = new NetworkAdapter("{2}", "Wi-Fi", "AC 3168", "Intel", true, false, change);
        var unknown = new NetworkAdapter("{3}", "Ethernet 2", "Other", "14E4", false, true, []);
        Assert.Multiple(() =>
        {
            Assert.That(NetworkAdapterService.DefaultSelection([wired, wifi, unknown]), Is.EqualTo(new[] { wired }));
            Assert.That(NetworkAdapterService.DefaultSelection([wifi, unknown]), Is.EqualTo(new[] { wifi }));
            Assert.That(NetworkAdapterService.DefaultSelection([unknown]), Is.Empty);
        });
    }

    [Test]
    public void NetworkPresetOnlyChangesManagedKeywordsOfInstalledAdapters()
    {
        var adapters = NetworkAdapterService.GetAdapters();
        Assert.That(adapters.SelectMany(adapter => adapter.Changes), Has.All.Matches<RegistryValueChange>(change =>
            change.KeyPath.StartsWith(NetworkAdapterService.ClassKey + @"\") && NetworkAdapterService.ManagedKeywords.Contains(change.ValueName)
            && RegistryService.Instance.GetRegistryValue(change.KeyPath, change.ValueName) is string));
        Assert.That(TweakService.GetCompositeRegistryChanges("optimize_network_for_gaming"), Is.Empty);
    }

    [Test]
    public void MissingServiceIsNotDetectedAsStopped()
    {
        Assert.That(TweakService.IsServiceStopped("TweakHub-Service-That-Does-Not-Exist"), Is.False);
        Assert.That(TweakService.IsServiceStopped("EventLog"), Is.False, "A running service is not stopped");
    }

    [TestCase(null, "hide:aicomponents")]
    [TestCase("hide:windowsupdate;about", "hide:windowsupdate;about;aicomponents")]
    [TestCase("hide:AICOMPONENTS;about", "hide:AICOMPONENTS;about")]
    [TestCase("showonly:about;aicomponents;bluetooth", "showonly:about;bluetooth")]
    [TestCase("showonly:about", "showonly:about")]
    [TestCase("showonly:aicomponents", null)]
    public void AiVisibilityPreservesUnrelatedPages(string? current, string? expected) =>
        Assert.That(TweakService.WithAiSettingsPageHidden(current), Is.EqualTo(expected));
}
