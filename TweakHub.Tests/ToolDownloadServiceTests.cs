using NUnit.Framework;
using System.IO;
using TweakHub.Services;

namespace TweakHub.Tests;

public class ToolDownloadServiceTests
{
    [Test]
    public void PortableDriverToolUsesLiveShortcutAndStaysOutOfWinGetActions()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var tool = new TweakHub.Models.ExternalTool { Name = "Driver Store Explorer", WingetId = "lostindark.DriverStoreExplorer" };
            var executable = Path.Combine(directory, "Rapr.exe");
            File.WriteAllText(executable, string.Empty);
            var entries = new InstalledToolInventory.Entry[]
            {
                new(tool.WingetId, null, null, Path.Combine(directory, "old", "Rapr.exe")),
                new(tool.WingetId, null, null, executable),
                new(null, tool.Name + " unrelated", directory, null)
            };
            Assert.That(InstalledToolInventory.Find(tool, [entries[0], entries[2]]), Is.Null);
            var installation = InstalledToolInventory.Find(tool, entries);
            Assert.That(installation, Is.EqualTo(new InstalledTool(directory, executable)));
            var item = new TweakHub.Views.ExternalToolsPage.ToolItem(tool, _ => { }, false, true, installation);
            Assert.That(item.CanRunAction, Is.True);
            Assert.That(item.CanUninstall, Is.False);
            Assert.That(item.CanSelect, Is.False);
            Assert.That(item.SecondaryAction, Is.Null);
            Assert.That(new TweakHub.Views.ExternalToolsPage.ToolItem(tool, _ => { }, false, false).SecondaryAction, Is.Null);
            File.Delete(executable);
            item.UpdateInventory(true, InstalledToolInventory.Find(tool, entries));
            Assert.That(item.LocalInstallation, Is.Null);
            Assert.That(item.CanUninstall, Is.True);
            Assert.That(item.ActionText, Does.EndWith(TweakHub.Localization.L.Get("Tools:UpdatePackage")));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestCase("RHI", "{05342962-55F5-4BA3-BFD3-DBA01D2B8BCB}_is1", "RHI.exe")]
    [TestCase("MFG SUPER MOTION", "{6B2C3E1A-8D47-4F7B-9C55-2A1E7D90B3F4}_is1", "Mfg Super Motion.exe")]
    [TestCase("Magpie", "Blinue.Magpie_Microsoft.Winget.Source_8wekyb3d8bbwe", "Magpie.exe")]
    [TestCase("ReShade", "Reshade.Setup.AddonsSupport_Microsoft.Winget.Source_8wekyb3d8bbwe", "ReShade_Setup_6.9.1_Addon.exe")]
    public void InstalledUpscalingToolsCanBeOpened(string card, string id, string file)
    {
        TweakHub.Services.ShortcutService.Instance.Initialize();
        var tool = TweakHub.Services.ShortcutService.Instance.ExternalTools.Single(entry => entry.Name == card);
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var executable = Path.Combine(directory, "app", file);
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        try
        {
            File.WriteAllText(executable, string.Empty);
            var entries = new InstalledToolInventory.Entry[] { new(id, null, directory + Path.DirectorySeparatorChar, null) };

            var installation = InstalledToolInventory.Find(tool, entries);

            Assert.That(installation, Is.EqualTo(new InstalledTool(Path.GetDirectoryName(executable), executable)));
            Assert.That(InstalledToolInventory.HasLauncher(tool), Is.True);
            Assert.That(InstalledToolInventory.Find(tool, [new("unrelated", tool.Name, directory, null)]),
                string.IsNullOrEmpty(tool.WingetId) ? Is.Null : Is.Not.Null);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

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
    public void ParseInventoryChecksInstalledIdsAgainstTheirSource()
    {
        const string json = """
            {"Sources":[
              {"SourceDetails":{"Name":"winget"},"Packages":[{"PackageIdentifier":"Company.App"}]},
              {"SourceDetails":{"Name":"Other"},"Packages":[{"PackageIdentifier":"Company.Other"}]},
              {"Packages":[{"PackageIdentifier":"Company.Unknown"}]}]}
            """;
        var inventory = ToolDownloadService.ParseInventory(json);
        Assert.Multiple(() =>
        {
            Assert.That(inventory.Contains("company.app", "WINGET"), Is.True);
            Assert.That(inventory.Contains("Company.Other", "winget"), Is.False);
            Assert.That(inventory.Contains("Company.Other"), Is.True);
            Assert.That(inventory.Contains("Company.Unknown", "winget"), Is.False);
            Assert.That(inventory.Contains("Company.Unknown"), Is.True);
        });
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
        item.UpdateInventory(false, null);
        Assert.That(item.CanRunAction, Is.True);
        item.UpdateInventory(true, null);
        Assert.That(item.CanUninstall, Is.True);
        item.UpdateInventory(null, null);
        Assert.That(item.CanSelect || item.CanRunAction || item.CanUninstall, Is.False);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task StoppedOrTimedOutWaitKeepsWinGetLockedUntilWorkerExits(bool stopEarly)
    {
        using var stop = new CancellationTokenSource();
        var worker = new TaskCompletionSource<bool>();
        var waiting = ToolDownloadService.WaitForWingetAsync(_ => worker.Task,
            stopEarly ? TimeSpan.FromMinutes(1) : TimeSpan.FromMilliseconds(50), stop.Token);
        try
        {
            if (stopEarly) stop.Cancel();
            await ExpectWaitException(waiting);
            Assert.That(ToolDownloadService.IsWingetBusy, Is.True);
            await ExpectWaitException(ToolDownloadService.WaitForWingetAsync(
                _ => throw new AssertionException("another package operation started"), TimeSpan.FromSeconds(1), default));
        }
        finally { await Task.Run(() => worker.SetResult(true)); }
        Assert.That(await ToolDownloadService.WaitForWingetAsync(_ => Task.FromResult(true), TimeSpan.FromSeconds(1), default), Is.True);

        static async Task ExpectWaitException(Task operation)
        {
            try { await operation; }
            catch (WingetWaitException) { return; }
            Assert.Fail("Expected WinGet to stop waiting");
        }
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

    [TestCase(true)]
    [TestCase(false)]
    public async Task MixedBatchRunsInOrderDeselectsSuccessesAndRefreshesAfterBatch(bool inventoryAvailable)
    {
        TweakHub.Views.ExternalToolsPage.ToolItem Row(string id, bool? installed) =>
            new(new TweakHub.Models.ExternalTool { WingetId = id }, _ => { }, installed, true);
        var a = Row("A.Ok", true);
        var b = Row("B.Fail", true);
        var duplicate = Row("a.ok", true);
        var items = new[] { a, b };
        var rows = new[] { a, b, duplicate };
        var calls = new List<string>();
        var (failed, summary) = await TweakHub.Views.ExternalToolsPage.RunPackageBatchAsync(
            items, rows,
            i =>
            {
                calls.Add(i.Tool.WingetId);
                return Task.FromResult(i == a);
            },
            () =>
            {
                calls.Add("refresh");
                return Task.FromResult(inventoryAvailable);
            });
        Assert.That(failed, Is.EqualTo(new[] { "B.Fail" }));
        Assert.That(summary, Does.Contain(TweakHub.Localization.L.Format("Tools:PackageResult", 1, 2)));
        Assert.That(summary, Does.Contain("B.Fail"));
        Assert.That(a.IsSelected, Is.False);
        Assert.That(duplicate.IsSelected, Is.False);
        Assert.That(b.IsSelected, Is.True);
        Assert.That(summary.Contains(TweakHub.Localization.L.Get("Devices:DriverInventoryUnavailable")),
            Is.EqualTo(!inventoryAvailable));
        Assert.That(calls, Is.EqualTo(new[] { "A.Ok", "B.Fail", "refresh" }));
    }
}
