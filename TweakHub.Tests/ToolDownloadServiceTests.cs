using NUnit.Framework;
using System.IO;
using TweakHub.Services;

namespace TweakHub.Tests;

public class ToolDownloadServiceTests
{
    private sealed class TestWindow : System.Windows.Window
    {
        public bool WouldCancelClose()
        {
            var args = new System.ComponentModel.CancelEventArgs();
            OnClosing(args);
            return args.Cancel;
        }
    }

    [Test]
    public void PackageOperationBlocksNavigationAndCloseAndReleasesAfterFailure()
    {
        var content = new System.Windows.Controls.Grid();
        var owner = new TestWindow { Content = content };
        try
        {
            Assert.ThrowsAsync<IOException>(async () => await MainWindow.RunPackageOperationAsync(owner, async () =>
            {
                Assert.That(content.IsEnabled, Is.False);
                Assert.That(owner.WouldCancelClose(), Is.True);
                Assert.That(await MainWindow.RunPackageOperationAsync(owner, () => throw new AssertionException("second launch")), Is.False);
                throw new IOException("installer failure");
            }));
            Assert.That(content.IsEnabled, Is.True);
            Assert.That(owner.WouldCancelClose(), Is.False);
        }
        finally { owner.Close(); }
    }
    [TestCase("Downloading 42%", 42)]
    [TestCase("100% complete", 100)]
    [TestCase("250%", 100)]
    [TestCase("No progress", -1)]
    public void ParsesWingetProgress(string output, int expected) =>
        Assert.That(ToolDownloadService.TryParsePercent(output), Is.EqualTo(expected));

    [Test]
    public void ParseExportCollectsPackageIdsFromEverySource()
    {
        const string json = """
            {"Sources":[
              {"Packages":[{"PackageIdentifier":"CPUID.CPU-Z"},{"PackageIdentifier":"Microsoft.PowerToys"}]},
              {"Packages":[{"PackageIdentifier":"9NBLGGH4NNS1"}]},
              {"SourceDetails":{}}]}
            """;
        var ids = ToolDownloadService.ParseExport(json);
        Assert.That(ids, Is.EquivalentTo(new[] { "CPUID.CPU-Z", "Microsoft.PowerToys", "9NBLGGH4NNS1" }));
        Assert.That(ids.Contains("cpuid.cpu-z"), Is.True);
        Assert.Throws<KeyNotFoundException>(() => ToolDownloadService.ParseExport("{}"));
    }

    [Test]
    public void ToolPresetsOnlyNameCataloguedWingetTools()
    {
        ShortcutService.Instance.LoadExternalTools();
        var catalogue = ShortcutService.Instance.ExternalTools.Select(tool => tool.WingetId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (nameKey, ids) in TweakHub.Views.ExternalToolsPage.Presets)
        {
            Assert.That(ids, Is.Not.Empty, nameKey);
            Assert.That(ids.Where(id => !catalogue.Contains(id)), Is.Empty, $"{nameKey} names ids missing from the catalogue");
        }
    }

    [Test]
    public void UnavailableWingetInventoryBlocksActionsOnLoadAndAfterRefresh()
    {
        var item = new TweakHub.Views.ExternalToolsPage.ToolItem(new TweakHub.Models.ExternalTool { WingetId = "Example.App" }, _ => { }, null, true);
        Assert.That(item.CanSelect || item.CanRunAction || item.CanUninstall || item.IsSelected, Is.False);
        item.IsInstalled = false;
        Assert.That(item.CanRunAction, Is.True);
        item.IsInstalled = true;
        Assert.That(item.CanUninstall, Is.True);
        item.IsInstalled = null;
        Assert.That(item.CanSelect || item.CanRunAction || item.CanUninstall, Is.False);
    }

    [Test]
    public void SelectedPackagesUseExactDistinctIdsAndUninstallOnlyInstalledRows()
    {
        TweakHub.Views.ExternalToolsPage.ToolItem Row(string id, bool? installed, bool selected = true) =>
            new(new TweakHub.Models.ExternalTool { WingetId = id }, _ => { }, installed, selected);
        var installed = Row("Example.Installed", true);
        var absent = Row("Example.Absent", false);
        var rows = new[] { installed, Row("example.installed", true), absent,
            Row("Example.Unknown", null), Row("Example.Unselected", true, false), Row("", false) };

        Assert.That(TweakHub.Views.ExternalToolsPage.SelectedPackages(rows, false), Is.EqualTo(new[] { installed, absent }));
        Assert.That(TweakHub.Views.ExternalToolsPage.SelectedPackages(rows, true), Is.EqualTo(new[] { installed }));
    }
}
