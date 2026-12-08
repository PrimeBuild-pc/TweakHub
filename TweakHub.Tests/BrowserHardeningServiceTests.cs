using Microsoft.Win32;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class BrowserHardeningServiceTests
{
    [Test]
    public void DetectFindsBrowsersInAnyInstallRoot()
    {
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\PF86\Microsoft\Edge\Application\msedge.exe",
            @"C:\Local\Vivaldi\Application\vivaldi.exe",
            @"C:\Local\Chromium\Application\chrome.exe"
        };
        var browsers = BrowserHardeningService.Detect(present.Contains, @"C:\PF", @"C:\PF86", @"C:\Local", "");

        Assert.That(browsers.Select(browser => browser.Name), Is.EqualTo(new[] { "Microsoft Edge", "Vivaldi", "Chromium" }));
        Assert.That(browsers.Single(browser => browser.Name == "Vivaldi").PolicyKey, Is.EqualTo(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Vivaldi"));
        // ungoogled-chromium cannot reach the Web Store updater, so no force install is offered there.
        Assert.That(browsers.Single(browser => browser.Name == "Chromium").UsesWebStore, Is.False);
        Assert.That(browsers.Single(browser => browser.Name == "Microsoft Edge").UsesWebStore, Is.True);
    }

    [Test]
    public void ForcelistEntryUsesEachBrowsersOwnStore()
    {
        var brave = new ChromiumBrowser("Brave", @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\BraveSoftware\Brave", "brave.exe", ExtensionStore.ChromeWebStore);
        var edge = new ChromiumBrowser("Microsoft Edge", @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Edge", "msedge.exe", ExtensionStore.EdgeAddons);
        var extension = BrowserHardeningService.Extensions[0];

        Assert.That(BrowserHardeningService.ForcelistKey(brave),
            Is.EqualTo(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\BraveSoftware\Brave\ExtensionInstallForcelist"));
        Assert.That(BrowserHardeningService.Entry(brave, extension),
            Is.EqualTo(extension.Id + ";https://clients2.google.com/service/update2/crx"));
        // Edge on an unmanaged PC rejects Chrome Web Store ids ("Invalid extension ID"), so it gets its own store's id and updater.
        Assert.That(BrowserHardeningService.Entry(edge, extension),
            Is.EqualTo(extension.EdgeId + ";https://edge.microsoft.com/extensionwebstorebase/v1/crx"));
        Assert.That(BrowserHardeningService.StoreUrl(edge, extension), Does.StartWith("https://microsoftedge.microsoft.com/addons/detail/" + extension.EdgeId));
        Assert.That(BrowserHardeningService.StoreUrl(brave, extension), Is.EqualTo("https://chromewebstore.google.com/detail/" + extension.Id));
    }

    [Test]
    public void SlotsFindExistingEntriesAndSkipUsedNumbers()
    {
        var values = new Dictionary<string, string?>
        {
            ["1"] = "aaaabbbbccccddddeeeeffffgggghhhh;https://example.invalid/crx",
            ["2"] = " PKEHGIJCMPDHFBDBBNKIJODMDJHBJLGP ",
            ["4"] = null
        };

        Assert.That(BrowserHardeningService.FindSlot(values, "pkehgijcmpdhfbdbbnkijodmdjhbjlgp"), Is.EqualTo("2"));
        Assert.That(BrowserHardeningService.FindSlot(values, "ddkjiahejlhfcafbddmgiahcphecmpfh"), Is.Null);
        Assert.That(BrowserHardeningService.NextSlot(values), Is.EqualTo("3"));
        Assert.That(BrowserHardeningService.NextSlot(new Dictionary<string, string?>()), Is.EqualTo("1"));
    }

    [Test]
    public void ExtensionsAreValidWebStoreIds()
    {
        var ids = BrowserHardeningService.Extensions.SelectMany(extension => new[] { extension.Id, extension.EdgeId }).ToList();
        Assert.That(ids, Is.Unique);
        Assert.That(ids, Has.All.Match("^[a-p]{32}$"));
        Assert.That(BrowserHardeningService.Extensions.Select(extension => extension.HomeUrl), Has.All.StartsWith("https://"));
    }

    [Test]
    public void BrowserPoliciesCoverEveryChromiumBrowser()
    {
        var privacy = TweakService.GetCompositeRegistryChanges("browser_privacy_policies");
        foreach (var key in new[] { @"Google\Chrome", @"BraveSoftware\Brave", "Vivaldi", "Chromium" })
            Assert.That(privacy, Has.Some.Matches<RegistryValueChange>(change =>
                change.KeyPath.EndsWith(key) && change.ValueName == "BlockThirdPartyCookies" && Equals(change.Value, 1)), key);
        // Values browsers report as unknown, deprecated or blocked on an unmanaged PC do nothing and are left out.
        var all = new[] { "browser_privacy_policies", "browser_no_background", "browser_security_policies" }
            .SelectMany(TweakService.GetCompositeRegistryChanges).ToList();
        Assert.That(all.Select(change => change.ValueName), Has.None.StartsWith("PrivacySandbox")
            .And.None.EqualTo("SafeBrowsingExtendedReportingEnabled").And.None.StartsWith("SmartScreen"));
        Assert.That(all.Where(change => change.ValueName == "MetricsReportingEnabled").Select(change => change.KeyPath),
            Has.None.EndsWith("Vivaldi").And.None.EndsWith("Chromium"));

        var security = TweakService.GetCompositeRegistryChanges("browser_security_policies");
        Assert.That(security.Where(change => change.ValueName == "DnsOverHttpsMode"),
            Has.All.Matches<RegistryValueChange>(change => change.Kind == RegistryValueKind.String && Equals(change.Value, "automatic")));
        Assert.That(security.Select(change => change.KeyPath), Has.None.EndsWith("Firefox"));
    }

    [Test]
    public void BuiltInPresetsAndStorePages()
    {
        Assert.That(BrowserHardeningService.Extensions.SelectMany(extension => extension.Presets).Distinct(),
            Is.SubsetOf(BrowserSettingsService.PresetIds));
        Assert.That(BrowserHardeningService.StorePage("abc", "https://edge.microsoft.com/extensionwebstorebase/v1/crx"),
            Does.StartWith("https://microsoftedge.microsoft.com/"));
        Assert.That(BrowserHardeningService.StorePage("abc", null), Does.StartWith("https://chromewebstore.google.com/"));
    }

    [Test]
    public void InstallChangesFillsFreeSlotsAndSkipsListedExtensions()
    {
        var browser = new ChromiumBrowser("Chrome", @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Google\Chrome", "chrome.exe", ExtensionStore.ChromeWebStore);
        var wanted = BrowserHardeningService.Extensions.Take(3).ToList();
        var listed = new Dictionary<string, string?> { ["1"] = wanted[0].Id };

        var changes = BrowserHardeningService.InstallChanges(browser, listed, wanted);

        Assert.That(changes.Select(change => change.ValueName), Is.EqualTo(new[] { "2", "3" }));
        Assert.That(BrowserHardeningService.InstallChanges(browser with { Store = ExtensionStore.None }, listed, wanted), Is.Empty);
    }
}
