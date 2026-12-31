using System.IO;
using Microsoft.Win32;
using NUnit.Framework;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Tests;

public class AmdSettingsTests
{
    /// <summary>A driver in memory. Like the real one, it turns features off that exclude the one turned on.</summary>
    private sealed class FakeDriver : IAmdDriver, IAmdSession
    {
        public Dictionary<AmdOption, int[]> States { get; } = new()
        {
            [AmdOption.AntiLag] = [0], [AmdOption.Chill] = [1], [AmdOption.Boost] = [0], [AmdOption.Sharpening] = [0],
            [AmdOption.EnhancedSync] = [0], [AmdOption.Vsync] = [1], [AmdOption.FrameLimit] = [0, 90], [AmdOption.Tessellation] = [0, 64],
            [AmdOption.SuperResolution] = [0], [AmdOption.ShaderCache] = [1], [AmdOption.Ulps] = [1, 1] // no Fluid Motion Frames
        };
        public bool Present = true, IgnoreWrites, SoftwareRunning = true;
        public Exception? Error;
        public int Sessions;

        public IAmdSession? Open()
        {
            if (!Present) return null;
            Sessions++;
            return this;
        }

        public void Dispose() => Sessions--;
        public string GpuName => "AMD Radeon RX 6950 XT";
        public string GpuId { get; set; } = @"PCI\VEN_1002&DEV_73A5\card";
        public (int Min, int Max)? FrameLimitRange => (30, 300);
        public int[]? Read(AmdOption option) => States.TryGetValue(option, out var state) ? [.. state] : null;

        public void Write(AmdOption option, int[] state)
        {
            if (Error is not null) throw Error;
            if (IgnoreWrites) return;
            States[option] = [.. state];
            if (option == AmdOption.AntiLag && state[0] == 1) States[AmdOption.Chill] = [0];
            if (option == AmdOption.Chill && state[0] == 1) States[AmdOption.AntiLag] = [0];
        }
    }

    private string _folder = null!;
    private FakeDriver _driver = null!;
    private AmdSettingsService _service = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("TweakHub-amd-test-").FullName;
        _driver = new();
        _service = NewService();
    }

    [TearDown]
    public void TearDown()
    {
        Assert.That(_driver.Sessions, Is.Zero, "Every session is closed, also after an error");
        Directory.Delete(_folder, true);
    }

    private AmdSettingsService NewService() => new(_driver, Path.Combine(_folder, "amd.json"), () => 144, TimeSpan.Zero, () => _driver.SoftwareRunning);
    private IDriverSettingState State(AmdOption option) => _service.Scan().States.Single(state => state.Id == (uint)option);
    private static uint[] Ids(params AmdOption[] options) => options.Select(option => (uint)option).ToArray();

    [Test]
    public void RestoreBringsBackEveryStateExactly()
    {
        var before = _driver.States.ToDictionary(pair => pair.Key, pair => pair.Value);
        var all = _service.Scan().States.Where(state => state.CanApply).Select(state => state.Id).ToArray();
        Assert.That(all, Is.EquivalentTo(Ids(AmdOption.AntiLag, AmdOption.Chill, AmdOption.FrameLimit, AmdOption.ShaderCache)));
        Assert.That(_service.Apply(all), Is.Null);
        Assert.That(_driver.States[AmdOption.FrameLimit], Is.EqualTo(new[] { 1, 141 }));
        Assert.That(_service.ApplyAlternative((uint)AmdOption.Tessellation), Is.Null);
        Assert.That(_driver.States[AmdOption.Tessellation], Is.EqualTo(new[] { 2, 16 }));
        Assert.That(_service.ApplyAlternative((uint)AmdOption.Ulps), Is.Null);
        Assert.That(_driver.States[AmdOption.Ulps], Is.EqualTo(new[] { 0, 0 }));

        _service = NewService(); // as after a restart of the app
        Assert.That(_service.Restore(_service.Scan().States.Where(state => state.CanRestore).Select(state => state.Id).ToArray()), Is.Null);
        foreach (var (option, state) in before) Assert.That(_driver.States[option], Is.EqualTo(state), option.ToString());
        Assert.That(_service.Scan().States.Any(state => state.CanRestore), Is.False);
    }

    [Test]
    public void WhatTheDriverTurnedOffByItselfComesBackUnlessTheUserChangedIt()
    {
        Assert.That(_service.Apply(Ids(AmdOption.AntiLag)), Is.Null);
        Assert.That(_driver.States[AmdOption.Chill], Is.EqualTo(new[] { 0 }));
        Assert.That(_service.Restore(Ids(AmdOption.AntiLag)), Is.Null);
        Assert.That(_driver.States[AmdOption.Chill], Is.EqualTo(new[] { 1 }));
        Assert.That(_driver.States[AmdOption.AntiLag], Is.EqualTo(new[] { 0 }));
    }

    [Test]
    public void SwitchingBetweenOurValuesKeepsTheOriginal()
    {
        _driver.States[AmdOption.FrameLimit] = [1, 90];
        Assert.That(_service.Apply(Ids(AmdOption.FrameLimit)), Is.Null);
        Assert.That(_service.ApplyAlternative((uint)AmdOption.FrameLimit), Is.Null);
        Assert.That(_driver.States[AmdOption.FrameLimit], Is.EqualTo(new[] { 1, 60 }));
        Assert.That(_service.Restore(Ids(AmdOption.FrameLimit)), Is.Null);
        Assert.That(_driver.States[AmdOption.FrameLimit], Is.EqualTo(new[] { 1, 90 }));
    }

    [Test]
    public void FailuresAreReportedAndLeaveNothingToRestore()
    {
        _driver.Error = new AdlxException("SetEnabled", 3);
        Assert.That(_service.Apply(Ids(AmdOption.AntiLag)), Does.Contain("SetEnabled: 3"));
        _driver.Error = new UnauthorizedAccessException();
        Assert.That(_service.Apply(Ids(AmdOption.ShaderCache)), Is.EqualTo(L.Get("Devices:AmdNeedsAdministrator")));
        Assert.That(_service.Scan().States.Any(state => state.CanRestore), Is.False);

        _driver.Error = null;
        _driver.IgnoreWrites = true;
        Assert.That(_service.Apply(Ids(AmdOption.AntiLag)), Does.Contain(L.Get("Devices:NvidiaVerifyFailed")));
    }

    [Test]
    public void MissingCardOrOptionChangesNothing()
    {
        Assert.That(State(AmdOption.FluidMotion).Supported, Is.False);
        Assert.That(_service.Apply(Ids(AmdOption.AntiLag, AmdOption.FluidMotion)), Is.EqualTo(L.Get("Devices:AmdUnsupported")));
        Assert.That(_driver.States[AmdOption.AntiLag], Is.EqualTo(new[] { 0 }));
        _driver.Present = false;
        Assert.That(_service.Scan().Problem, Is.EqualTo(L.Get("Devices:AmdUnavailable")));
    }

    [Test]
    public void WithoutAmdSoftwareThePageSaysWhatIsMissing()
    {
        _driver.SoftwareRunning = false;
        var needed = L.Get("Devices:AmdNeedsSoftware");
        Assert.That(State(AmdOption.FluidMotion).CurrentText, Is.EqualTo(needed));
        _driver.Error = new AdlxException("SetEnabled", 3);
        Assert.That(_service.ApplyAlternative((uint)AmdOption.SuperResolution), Does.Contain(needed));
        Assert.That(_service.Apply(Ids(AmdOption.AntiLag)), Does.Contain("SetEnabled: 3"));
        Assert.That(_service.Scan().States.Any(state => state.CanRestore), Is.False);
    }

    [Test]
    public void ABackupBelongsToOneCard()
    {
        Assert.That(_service.Apply(Ids(AmdOption.AntiLag)), Is.Null);
        _driver.GpuId = @"PCI\VEN_1002&DEV_7550\other";
        Assert.That(State(AmdOption.AntiLag).CanRestore, Is.False);
    }

    [Test]
    public void TheFrameLimitFitsTheScreenAndTheDriver()
    {
        AmdSetting Limit(int hertz, (int, int)? range) => AmdSettingsService.SettingsFor(hertz, range).Single(setting => setting.Option == AmdOption.FrameLimit);
        Assert.Multiple(() =>
        {
            Assert.That((Limit(165, (30, 300)).Target, Limit(165, (30, 300)).Alternative), Is.EqualTo((162, 60)));
            Assert.That(Limit(500, (30, 300)).Target, Is.EqualTo(300));
            Assert.That((Limit(60, null).Target, Limit(60, null).Alternative), Is.EqualTo((60, (int?)null)));
        });
    }

    [Test]
    public void EveryValueHasAText()
    {
        foreach (var state in _service.Scan().States)
        {
            Assert.That(state.Name + state.Explanation + state.CurrentText + state.TargetText + state.AlternativeText + state.ApplyChange, Does.Not.Contain("Devices:"), state.Name);
        }
        Assert.That(State(AmdOption.Tessellation).CurrentText, Does.Contain(L.Get("Devices:AmdOptimized")));
    }

    // The names, kinds and bytes an RX 6950 XT with driver 32.0.21045 has.
    [Test]
    public void RegistryValuesKeepTheirFormat()
    {
        var path = $@"Software\TweakHub-amd-test-{Guid.NewGuid():N}";
        using var adapter = Registry.CurrentUser.CreateSubKey(path);
        try
        {
            using var umd = adapter.CreateSubKey("UMD");
            adapter.SetValue("EnableUlps", 1, RegistryValueKind.DWord);
            adapter.SetValue("EnableUlps_NA", "1", RegistryValueKind.String);
            umd.SetValue("ShaderCache", new byte[] { 0x31, 0 }, RegistryValueKind.Binary);
            Assert.That(AmdDriver.ReadRegistry(adapter, AmdOption.Ulps), Is.EqualTo(new[] { 1, 1 }));
            Assert.That(AmdDriver.ReadRegistry(adapter, AmdOption.ShaderCache), Is.EqualTo(new[] { 1 }));

            AmdDriver.WriteRegistry(adapter, AmdOption.Ulps, [0, 0]);
            AmdDriver.WriteRegistry(adapter, AmdOption.ShaderCache, [2]);
            Assert.That(adapter.GetValue("EnableUlps"), Is.EqualTo(0));
            Assert.That(adapter.GetValue("EnableUlps_NA"), Is.EqualTo("0"));
            Assert.That(umd.GetValue("ShaderCache"), Is.EqualTo(new byte[] { 0x32, 0 }));

            umd.SetValue("ShaderCache", "1", RegistryValueKind.String);
            AmdDriver.WriteRegistry(adapter, AmdOption.ShaderCache, [2]);
            Assert.That(umd.GetValue("ShaderCache"), Is.EqualTo("2"));
            AmdDriver.WriteRegistry(adapter, AmdOption.ShaderCache, [-1]);
            Assert.That(AmdDriver.ReadRegistry(adapter, AmdOption.ShaderCache), Is.EqualTo(new[] { -1 }));
            umd.SetValue("ShaderCache", new byte[] { 0x36, 0, 0x34, 0 }, RegistryValueKind.Binary);
            Assert.That(AmdDriver.ReadRegistry(adapter, AmdOption.ShaderCache), Is.Null, "An unknown format is left alone");
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(path); }
    }

    [Test]
    public void TheSlimmerButtonNamesTheCatalogueEntry()
    {
        ShortcutService.Instance.Initialize();
        Assert.That(ShortcutService.Instance.ExternalTools.Any(tool => tool.Name == TweakHub.Views.AmdSettingsView.SlimmerName), Is.True);
    }
}
