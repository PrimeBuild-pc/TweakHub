using System.IO;
using System.Xml.Linq;
using Microsoft.Win32;
using NUnit.Framework;
using TweakHub.Models;
using TweakHub.Services;

namespace TweakHub.Tests;

public class StoreRegistryPolicyTests
{
    [Test]
    public void ManifestExcludesExactlyThePolicyUserKeys()
    {
        var manifest = XDocument.Load(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", "packaging", "msix", "AppxManifest.xml"));
        var excluded = manifest.Descendants().Where(element => element.Name.LocalName == "ExcludedKey").Select(element => element.Value);
        Assert.That(excluded, Is.EquivalentTo(StoreRegistryPolicy.UserKeys));
        Assert.That(manifest.Descendants().Where(element => element.Name.LocalName == "ExcludedDirectory").Select(element => element.Value),
            Is.EquivalentTo(new[] { @"$(KnownFolder:LocalAppData)\TweakHub" }));
    }

    [Test]
    public void EveryBuiltInUserValueWrittenByThePackageIsExcludedFromVirtualization()
    {
        TweakService.Instance.LoadTweaks();
        var tweaks = TweakService.Instance.TweakCategories.SelectMany(category => category.Tweaks).ToList();
        var paths = tweaks.Where(tweak => tweak.Type == TweakType.Registry).Select(tweak => tweak.RegistryPath)
            .Concat(tweaks.SelectMany(tweak => TweakService.GetCompositeRegistryChanges(tweak.Id)).Select(change => change.KeyPath))
            .Concat(TweakService.WindowsAiChanges().Select(change => change.KeyPath))
            .Where(path => path.StartsWith("HKCU", StringComparison.OrdinalIgnoreCase) || path.StartsWith("HKEY_CURRENT_USER", StringComparison.OrdinalIgnoreCase))
            .Where(path => !RegistryService.RequiresElevation(path))
            .Distinct().ToList();
        Assert.That(paths, Is.Not.Empty);
        Assert.That(paths.Where(path => !StoreRegistryPolicy.IsExcludedUserKey(path)), Is.Empty);
    }

    [TestCase(@"HKCU\Control Panel\Mouse", "MouseSpeed", true)]
    [TestCase(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarAl", true)]
    [TestCase(@"HKLM\SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", true)]
    [TestCase(@"HKCU\Control Panel\Desktop", "SCRNSAVE.EXE", false)]
    [TestCase(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", "Anything", false)]
    [TestCase(@"HKCU\Software\SomeOtherApp", "Setting", false)]
    [TestCase(@"HKCU\Environment", "Path", false)]
    [TestCase(@"HKCU\Software\Policies\Microsoft\Windows\Explorer", "x", false)]
    [TestCase(@"HKLM\SOFTWARE\Policies\Microsoft\Windows Defender", "DisableAntiSpyware", false)]
    [TestCase(@"HKLM\SYSTEM\CurrentControlSet\Control\Lsa", "RunAsPPL", false)]
    [TestCase(@"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager", "BootExecute", false)]
    [TestCase(@"HKLM\SOFTWARE\Google\Chrome", "x", false)]
    public void CustomContentStaysInsideTheAllowlist(string key, string value, bool allowed) =>
        Assert.That(StoreRegistryPolicy.CustomViolation(key, value) is null, Is.EqualTo(allowed));

    [Test]
    public void ChangeIsBlockedWhenTheBackupCannotBeWritten()
    {
        var id = Guid.NewGuid().ToString("N");
        var subKey = $@"Software\TweakHubTests\{id}";
        var dataPath = Path.Combine(Path.GetTempPath(), $"TweakHubTests-{id}");
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(subKey)) key!.SetValue("Value", 1, RegistryValueKind.DWord);
            // A folder where the backup file belongs: the backup save fails.
            Directory.CreateDirectory(Path.Combine(dataPath, "registry-backup.json"));
            var service = new RegistryService(dataPath);
            Assert.That(service.ApplyValueWithBackup($@"HKCU\{subKey}", "Value", 2, RegistryValueKind.DWord), Is.False);
            using var after = Registry.CurrentUser.OpenSubKey(subKey);
            Assert.That(after!.GetValue("Value"), Is.EqualTo(1));
            Assert.That(service.HasBackup($@"HKCU\{subKey}", "Value"), Is.False);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, false);
            if (Directory.Exists(dataPath)) Directory.Delete(dataPath, true);
        }
    }
}
