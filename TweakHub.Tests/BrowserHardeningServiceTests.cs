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
    public void ForcelistEntryUsesTheWebStoreUpdater()
    {
        var browser = new ChromiumBrowser("Brave", @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\BraveSoftware\Brave", "brave.exe", true);
        var extension = BrowserHardeningService.Extensions[0];

        Assert.That(BrowserHardeningService.ForcelistKey(browser),
            Is.EqualTo(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\BraveSoftware\Brave\ExtensionInstallForcelist"));
        Assert.That(BrowserHardeningService.Entry(extension),
            Is.EqualTo(extension.Id + ";https://clients2.google.com/service/update2/crx"));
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
        Assert.That(BrowserHardeningService.Extensions.Select(extension => extension.Id), Is.Unique);
        Assert.That(BrowserHardeningService.Extensions.Select(extension => extension.Id), Has.All.Match("^[a-p]{32}$"));
        Assert.That(BrowserHardeningService.Extensions.Select(extension => extension.HomeUrl), Has.All.StartsWith("https://"));
    }

    [Test]
    public void BrowserPoliciesCoverEveryChromiumBrowser()
    {
        var privacy = TweakService.GetCompositeRegistryChanges("browser_privacy_policies");
        foreach (var key in new[] { @"Google\Chrome", @"BraveSoftware\Brave", "Vivaldi", "Chromium" })
            Assert.That(privacy, Has.Some.Matches<RegistryValueChange>(change =>
                change.KeyPath.EndsWith(key) && change.ValueName == "MetricsReportingEnabled" && Equals(change.Value, 0)), key);

        var security = TweakService.GetCompositeRegistryChanges("browser_security_policies");
        Assert.That(security.Where(change => change.ValueName == "DnsOverHttpsMode"),
            Has.All.Matches<RegistryValueChange>(change => change.Kind == RegistryValueKind.String && Equals(change.Value, "automatic")));
        Assert.That(security.Select(change => change.KeyPath), Has.None.EndsWith("Firefox"));
    }
}
