using System.IO;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using NUnit.Framework;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Tests;

public class BrowserSettingsServiceTests
{
    // Flags whose expiry_milestone is -1 in chrome/browser/flag-metadata.json (checked 2026-12-07); others expire within months.
    private static readonly string[] NeverExpiringFlags = ["enable-parallel-downloading", "strict-origin-isolation"];

    [Test]
    public void CatalogIsConsistent()
    {
        var catalog = BrowserSettingsService.Catalog;
        Assert.Multiple(() =>
        {
            Assert.That(catalog.Select(setting => setting.Id), Is.Unique);
            Assert.That(catalog.Select(setting => setting.Category).Distinct(), Is.SubsetOf(BrowserSettingsService.Categories));
            Assert.That(catalog.SelectMany(setting => setting.Presets).Distinct(), Is.SubsetOf(BrowserSettingsService.PresetIds));
            Assert.That(catalog.Select(setting => setting.Risk), Is.All.InRange(1, 3));
            foreach (var preset in BrowserSettingsService.PresetIds)
                Assert.That(BrowserSettingsService.Preset(preset), Is.Not.Empty, preset);
            foreach (var setting in catalog)
            {
                Assert.That(setting.IsFlag ^ setting.Policies.Length > 0, Is.True, $"{setting.Id}: either policies or one flag");
                Assert.That(BrowserSettingsService.Browsers(setting), Is.Not.Empty.And.SubsetOf(BrowserSettingsService.BrowserNames.Keys), setting.Id);
                if (setting.IsFlag)
                {
                    Assert.That(NeverExpiringFlags, Does.Contain(setting.Flag), setting.Id);
                    Assert.That(setting.FlagBrowsers, Is.SubsetOf(BrowserSettingsService.FlagHosts.Keys), setting.Id);
                }
                Assert.That(L.Get($"Security:BrowserSetting_{setting.Id}"), Does.Not.Contain("BrowserSetting_"), setting.Id);
                Assert.That(L.Get($"Security:BrowserSetting_{setting.Id}_Desc"), Does.Not.Contain("BrowserSetting_"), setting.Id);
            }
        });
    }

    [Test]
    public void NoTwoSettingsWriteTheSameValue()
    {
        var locations = BrowserSettingsService.Catalog.SelectMany(setting => BrowserSettingsService.Changes(setting))
            .Select(change => (change.KeyPath + "\\" + change.ValueName).ToUpperInvariant());
        Assert.That(locations, Is.Unique);
    }

    [Test]
    public void PoliciesExcludedOnUnmanagedPcsAreNotOffered()
    {
        var changes = BrowserSettingsService.Catalog.SelectMany(setting => BrowserSettingsService.Changes(setting)).ToList();
        // Blocked by Chrome, Vivaldi and Chromium on an unmanaged PC; Edge SmartScreen needs a domain (see docs/plans/browser-hardening.md).
        Assert.That(changes.Where(change => change.ValueName == "MetricsReportingEnabled").Select(change => change.KeyPath),
            Is.EqualTo(new[] { BrowserSettingsService.PolicyKeys["brave"] }));
        Assert.That(changes.Select(change => change.ValueName), Has.None.StartsWith("SmartScreen").And.None.StartsWith("PrivacySandbox"));
    }

    [Test]
    public void ChangesUseTheRightKeyTypeAndSubkey()
    {
        var doh = BrowserSettingsService.Changes(BrowserSettingsService.Catalog.Single(setting => setting.Id == "dns_over_https"));
        Assert.That(doh.Single(change => change.KeyPath == BrowserSettingsService.PolicyKeys["edge"]),
            Is.EqualTo(new RegistryValueChange(BrowserSettingsService.PolicyKeys["edge"], "DnsOverHttpsMode", "automatic", RegistryValueKind.String)));

        var firefox = BrowserSettingsService.Changes(BrowserSettingsService.Catalog.Single(setting => setting.Id == "firefox_tracking_protection"));
        Assert.That(firefox[0], Is.EqualTo(new RegistryValueChange(
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Mozilla\Firefox\EnableTrackingProtection", "Value", 1)));
    }

    [Test]
    public void StateNeedsTheExactValue()
    {
        var change = new RegistryValueChange("HKEY_LOCAL_MACHINE\\x", "y", 1);
        Assert.Multiple(() =>
        {
            Assert.That(BrowserSettingsService.IsSet(change, 1), Is.True);
            Assert.That(BrowserSettingsService.IsSet(change, 0), Is.False);
            Assert.That(BrowserSettingsService.IsSet(change, "1"), Is.False);
            Assert.That(BrowserSettingsService.IsSet(change, null), Is.False);
            Assert.That(BrowserSettingsService.Summarize([]), Is.EqualTo(BrowserSettingState.Unavailable));
            Assert.That(BrowserSettingsService.Summarize([true, false]), Is.EqualTo(BrowserSettingState.Partial));
            Assert.That(BrowserSettingsService.Summarize([true, true]), Is.EqualTo(BrowserSettingState.Applied));
            Assert.That(BrowserSettingsService.Summarize([false]), Is.EqualTo(BrowserSettingState.NotApplied));
        });
    }

    [Test]
    public void FlagIsAddedAndRestoredWithoutTouchingOtherEntries()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"TweakHubFlags-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var localState = Path.Combine(dir, "Local State");
        var backup = Path.Combine(dir, "browser-flags.json");
        try
        {
            File.WriteAllText(localState, """{"browser":{"enabled_labs_experiments":["smooth-scrolling@2","enable-parallel-downloading@2"],"other":5},"big":12345678901234567890}""");

            BrowserSettingsService.SetFlag(localState, "chrome", "enable-parallel-downloading", enable: true, backup);
            Assert.That(BrowserSettingsService.ReadFlags(localState), Is.EquivalentTo(new[] { "smooth-scrolling@2", "enable-parallel-downloading@1" }));
            // A second apply keeps the first original.
            BrowserSettingsService.SetFlag(localState, "chrome", "enable-parallel-downloading", enable: true, backup);

            BrowserSettingsService.RestoreFlag(localState, "chrome", "enable-parallel-downloading", backup);
            Assert.That(BrowserSettingsService.ReadFlags(localState), Is.EquivalentTo(new[] { "smooth-scrolling@2", "enable-parallel-downloading@2" }));
            Assert.That(File.Exists(backup), Is.False);
            var root = JsonNode.Parse(File.ReadAllText(localState))!;
            Assert.That(root["browser"]!["other"]!.GetValue<int>(), Is.EqualTo(5));
            Assert.That(root["big"]!.ToJsonString(), Is.EqualTo("12345678901234567890"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public void FlagRestoreRemovesWhatWasNotThereAndIgnoresFlagsNotSetByTweakHub()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"TweakHubFlags-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var localState = Path.Combine(dir, "Local State");
        var backup = Path.Combine(dir, "browser-flags.json");
        try
        {
            File.WriteAllText(localState, """{"browser":{}}""");
            BrowserSettingsService.SetFlag(localState, "edge", "strict-origin-isolation", enable: true, backup);
            Assert.That(BrowserSettingsService.ReadFlags(localState), Is.EqualTo(new[] { "strict-origin-isolation@1" }));
            BrowserSettingsService.RestoreFlag(localState, "edge", "strict-origin-isolation", backup);
            Assert.That(BrowserSettingsService.ReadFlags(localState), Is.Empty);

            File.WriteAllText(localState, """{"browser":{"enabled_labs_experiments":["strict-origin-isolation@1"]}}""");
            BrowserSettingsService.RestoreFlag(localState, "edge", "strict-origin-isolation", backup);
            Assert.That(BrowserSettingsService.ReadFlags(localState), Is.EqualTo(new[] { "strict-origin-isolation@1" }));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public void FlagSetOutsideTweakHubIsTurnedOffWithBackupAndRestored()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"TweakHubFlags-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var localState = Path.Combine(dir, "Local State");
        var backup = Path.Combine(dir, "browser-flags.json");
        try
        {
            File.WriteAllText(localState, """{"browser":{"enabled_labs_experiments":["strict-origin-isolation@1"]}}""");
            BrowserSettingsService.SetFlag(localState, "edge", "strict-origin-isolation", enable: false, backup);
            Assert.That(BrowserSettingsService.ReadFlags(localState), Is.Empty);
            BrowserSettingsService.SetFlag(localState, "edge", "strict-origin-isolation", enable: true, backup);
            BrowserSettingsService.SetFlag(localState, "edge", "strict-origin-isolation", enable: false, backup);
            BrowserSettingsService.RestoreFlag(localState, "edge", "strict-origin-isolation", backup);
            Assert.That(BrowserSettingsService.ReadFlags(localState), Is.EqualTo(new[] { "strict-origin-isolation@1" }));
            Assert.That(File.Exists(backup), Is.False);

            // Off leaves an explicit "disabled" choice alone.
            File.WriteAllText(localState, """{"browser":{"enabled_labs_experiments":["strict-origin-isolation@2"]}}""");
            BrowserSettingsService.SetFlag(localState, "edge", "strict-origin-isolation", enable: false, backup);
            Assert.That(BrowserSettingsService.ReadFlags(localState), Is.EqualTo(new[] { "strict-origin-isolation@2" }));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public void InstalledExtensionsAreReadFromEveryProfileWithLocalizedNames()
    {
        var userData = Path.Combine(Path.GetTempPath(), $"TweakHubExt-{Guid.NewGuid():N}");
        void Add(string profile, string id, string manifest, string? messages = null)
        {
            var version = Path.Combine(userData, profile, "Extensions", id, "1.0_0");
            Directory.CreateDirectory(version);
            File.WriteAllText(Path.Combine(version, "manifest.json"), manifest);
            if (messages is null) return;
            Directory.CreateDirectory(Path.Combine(version, "_locales", "en"));
            File.WriteAllText(Path.Combine(version, "_locales", "en", "messages.json"), messages);
        }
        try
        {
            Add("Default", new string('a', 32), """{ "name": "Plain", /* comment */ "version": "1" }""");
            Add("Profile 1", new string('b', 32), """{"name":"__MSG_appName__","default_locale":"en"}""", """{"APPNAME":{"message":"Localized"}}""");
            Add("Profile 1", new string('a', 32), """{"name":"Plain"}""");
            Add("Default", "Temp", """{"name":"skip"}""");
            Add("Default", new string('c', 32), "not json");

            var found = BrowserHardeningService.InstalledExtensions(userData);
            Assert.That(found.Select(item => item.Name), Is.EqualTo(new[] { "Localized", "Plain" }));
            Assert.That(BrowserHardeningService.InstalledExtensions(Path.Combine(userData, "missing")), Is.Empty);
        }
        finally { Directory.Delete(userData, true); }
    }

    [Test]
    public void SelectionKeepsCatalogOrderAndDropsUnknownIds() =>
        Assert.That(BrowserSettingsService.Normalize(["dns_over_https", "nope", "third_party_cookies", "dns_over_https"]),
            Is.EqualTo(new[] { "third_party_cookies", "dns_over_https" }));
}
