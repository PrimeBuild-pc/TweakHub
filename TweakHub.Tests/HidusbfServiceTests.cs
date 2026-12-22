using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.Win32;
using NUnit.Framework;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Tests;

public class HidusbfServiceTests
{
    [Test]
    public void AddFilterKeepsTheOtherFiltersAndTheirOrder()
    {
        string[] present = ["first", "HidUsbF"];
        Assert.Multiple(() =>
        {
            Assert.That(HidusbfService.AddFilter(null), Is.EqualTo(new[] { "hidusbf" }));
            Assert.That(HidusbfService.AddFilter(["first", "second"]), Is.EqualTo(new[] { "first", "second", "hidusbf" }));
            Assert.That(HidusbfService.AddFilter(present), Is.SameAs(present));
        });
    }

    [TestCase(1000, 1, 1)]
    [TestCase(125, 1, 8)]
    [TestCase(62, 0, 16)]
    [TestCase(1000, 2, 4)]
    [TestCase(125, 2, 7)]
    public void IntervalUsesTheUnitOfTheUsbSpeed(int rate, int speed, int interval)
    {
        Assert.That(HidusbfService.IntervalOf(rate, speed), Is.EqualTo(interval));
        Assert.That(HidusbfService.RateOf(interval, speed), Is.EqualTo(rate));
    }

    [Test]
    public void OnlyRatesThatNeedNoPatchAreOffered()
    {
        Assert.Multiple(() =>
        {
            Assert.That(HidusbfService.Rates(0).Max(), Is.EqualTo(125));
            Assert.That(HidusbfService.Rates(1).Max(), Is.EqualTo(1000));
            Assert.That(HidusbfService.Rates(3), Is.Empty);
            Assert.That(HidusbfService.Rates(null), Is.Empty);
            Assert.Throws<ArgumentOutOfRangeException>(() => HidusbfService.IntervalOf(1000, 0));
        });
    }

    [Test]
    public void StateTellsWhatCanBeDoneNext()
    {
        Assert.Multiple(() =>
        {
            Assert.That(HidusbfService.StateOf(false, false, null, 0), Is.EqualTo(HidusbfState.NotInstalled));
            Assert.That(HidusbfService.StateOf(true, false, HidusbfService.DriverHash, 1), Is.EqualTo(HidusbfState.Installed));
            Assert.That(HidusbfService.StateOf(true, false, "00", 0), Is.EqualTo(HidusbfState.Other));
            Assert.That(HidusbfService.StateOf(true, false, null, 0), Is.EqualTo(HidusbfState.Other));
            Assert.That(HidusbfService.StateOf(false, false, HidusbfService.DriverHash, 1), Is.EqualTo(HidusbfState.Broken));
            Assert.That(HidusbfService.StateOf(true, true, HidusbfService.DriverHash, 0), Is.EqualTo(HidusbfState.RestartPending));
            Assert.That(HidusbfService.StateOf(false, true, HidusbfService.DriverHash, 0), Is.EqualTo(HidusbfState.RestartPending));
            Assert.That(HidusbfService.IsFileDeletePending([@"*1\??\C:\Windows\System32\drivers\hidusbf.sys", ""]), Is.True);
            Assert.That(HidusbfService.IsFileDeletePending([@"\??\C:\Windows\Temp\other.sys", ""]), Is.False);
            Assert.That(HidusbfService.IsFileDeletePending(null), Is.False);
        });
    }

    [Test]
    public void ExtractDriverRejectsAChangedArchiveOrDriver()
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = archive.CreateEntry(HidusbfService.DriverEntry).Open())
            entry.Write([1, 2, 3]);
        var zip = stream.ToArray();
        var zipHash = Convert.ToHexString(SHA256.HashData(zip));
        var driverHash = Convert.ToHexString(SHA256.HashData([1, 2, 3]));
        Assert.Multiple(() =>
        {
            Assert.That(HidusbfService.ExtractDriver(zip, zipHash, driverHash), Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.Throws<InvalidDataException>(() => HidusbfService.ExtractDriver(zip));
            Assert.Throws<InvalidDataException>(() => HidusbfService.ExtractDriver(zip, zipHash));
        });
    }

    [Test]
    public void FailedActivationIsUndoneAndSaysWhenWindowsMustRestart()
    {
        var failure = new InvalidOperationException("activation");
        var undone = 0;
        Task Apply(bool restart) => HidusbfService.ActivateOrUndoAsync(
            () => Task.FromException(failure), () => { undone++; return Task.FromResult(restart); });

        Assert.Multiple(() =>
        {
            Assert.That(Assert.ThrowsAsync<InvalidOperationException>(() => Apply(false)), Is.SameAs(failure));
            Assert.That(Assert.ThrowsAsync<InvalidOperationException>(() => Apply(true))!.Message,
                Is.EqualTo($"activation\n{L.Get("Tools:HidusbfRestart")}"));
            Assert.That(undone, Is.EqualTo(2));
        });
    }

    /// <summary>Runs the real script on a copy of the registry layout in HKCU; the service step is replaced by a marker.</summary>
    [Test]
    public async Task RemovalKeepsOtherFiltersAndStopsBeforeTheServiceIfOneRemains()
    {
        var control = $@"Software\TweakHubTests\{Guid.NewGuid():N}";
        using var root = Registry.CurrentUser.CreateSubKey(control);
        try
        {
            string[][] filters = [["first", "hidusbf", "second"], ["HIDUSBF"], ["other"]];
            for (var i = 0; i < filters.Length; i++)
                using (var key = root.CreateSubKey($@"Enum\USB\VID_0000&PID_000{i}\1"))
                    key.SetValue("LowerFilters", filters[i], RegistryValueKind.MultiString);
            object? Filters(int i) => root.OpenSubKey($@"Enum\USB\VID_0000&PID_000{i}\1")!.GetValue("LowerFilters");
            Task<PowerShellResult> Run(params string[] ids) => PowerShellService.Instance.ExecuteScriptAsync(
                HidusbfService.BuildRemoveScript(ids, "CurrentUser", control) + "'ServiceStep'");

            var one = await Run(@"USB\VID_0000&PID_0001\1");
            Assert.That(one.Success, Is.True, one.Error);
            Assert.That(Filters(1), Is.Null);
            Assert.That(Filters(0), Is.EqualTo(filters[0]));

            using (var net = root.CreateSubKey(@"Control\Class\{0}"))
                net.SetValue("LowerFilters", new[] { "hidusbf" }, RegistryValueKind.MultiString);
            var blocked = await Run();
            Assert.That(blocked.Success, Is.False);
            Assert.That(blocked.Output, Does.Not.Contain("ServiceStep"));

            root.DeleteSubKeyTree("Control");
            var all = await Run();
            Assert.That(all.Success, Is.True, all.Error);
            Assert.That(all.Output, Does.Contain("ServiceStep"));
            Assert.That(Filters(0), Is.EqualTo(new[] { "first", "second" }));
            Assert.That(Filters(2), Is.EqualTo(filters[2]));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(control, false); }
    }
}
