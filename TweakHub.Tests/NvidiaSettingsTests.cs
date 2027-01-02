using System.IO;
using NUnit.Framework;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Tests;

public class NvidiaSettingsTests
{
    /// <summary>A driver that keeps its settings in memory: changes count only after Save, like the real one.</summary>
    private sealed class FakeDriver : INvidiaDrs
    {
        public Dictionary<uint, uint> User { get; } = [];
        public Dictionary<uint, uint> Predefined { get; } = new() { [NvidiaSettingsService.PowerMode] = 0 };
        public HashSet<uint> Unknown { get; } = [];
        public bool Present = true, IgnoreSaves;
        public int? SaveError;
        public uint? Unreadable;
        public int Saves, OpenSessions;
        public Action? OnWrite;
        public bool OpenFails;
        public string Gpu = "NVIDIA GeForce RTX 5060 Ti";

        public INvidiaDrsSession? Open() => OpenFails ? throw new NvidiaDrsException("NvAPI_DRS_LoadSettings", -1)
            : Present ? new Session(this) : null;

        private sealed class Session : INvidiaDrsSession
        {
            private readonly FakeDriver _driver;
            private readonly Dictionary<uint, uint> _user;
            public Session(FakeDriver driver) { _driver = driver; _user = new(driver.User); driver.OpenSessions++; }
            public string GpuName => _driver.Gpu;
            public bool Supports(uint id) => !_driver.Unknown.Contains(id);
            public DrsValue Read(uint id) => id == _driver.Unreadable ? throw new NvidiaDrsException("NvAPI_DRS_GetSetting", -1) : _user.TryGetValue(id, out var value) ? new(value, true)
                : _driver.Predefined.TryGetValue(id, out var own) ? new(own, false) : new(null, false);
            public void Write(uint id, uint value) { _driver.OnWrite?.Invoke(); _user[id] = value; }
            public void Delete(uint id) => _user.Remove(id);
            public void Save()
            {
                if (_driver.SaveError is { } error) throw new NvidiaDrsException("NvAPI_DRS_SaveSettings", error);
                _driver.Saves++;
                if (_driver.IgnoreSaves) return;
                _driver.User.Clear();
                foreach (var (id, value) in _user) _driver.User[id] = value;
            }
            public void Dispose() => _driver.OpenSessions--;
        }
    }

    private const uint Power = NvidiaSettingsService.PowerMode, Cache = NvidiaSettingsService.ShaderCacheSize, Frames = NvidiaSettingsService.PreRenderedFrames;
    private string _folder = null!;
    private FakeDriver _driver = null!;
    private NvidiaSettingsService _service = null!;
    private string BackupPath => Path.Combine(_folder, "nvidia.json");

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("TweakHub-nvidia-test-").FullName;
        _driver = new FakeDriver();
        _service = NewService();
    }

    private NvidiaSettingsService NewService(int refreshRate = 144) => new(_driver, BackupPath, () => refreshRate);

    [TearDown]
    public void TearDown()
    {
        Assert.That(_driver.OpenSessions, Is.Zero, "Every session is closed, also after an error");
        Directory.Delete(_folder, true);
    }

    private NvidiaSettingState State(uint id) => _service.Read()!.Single(state => state.Setting.Id == id);

    [Test]
    public void RestoreBringsBackTheUsersValueOrTheDriversOwn()
    {
        _driver.User[Frames] = 3;
        uint[] ids = [Power, Cache, Frames];
        Assert.That(_service.Apply(ids), Is.Null);
        Assert.That(_driver.User, Is.EquivalentTo(new Dictionary<uint, uint> { [Power] = 5, [Cache] = uint.MaxValue, [Frames] = 1 }));

        // A new service, as after a restart of the app.
        _service = NewService();
        Assert.That(State(Power).CanRestore, Is.True);
        Assert.That(State(Frames).PreviousText, Is.EqualTo("3"));
        Assert.That(_service.Restore(ids), Is.Null);
        Assert.That(_driver.User, Is.EquivalentTo(new Dictionary<uint, uint> { [Frames] = 3 }), "Predefined and missing settings are not left behind as user values");
        Assert.That(_service.Read()!.Any(state => state.CanRestore), Is.False);
    }

    [Test]
    public void AUserValueEqualToTheDriversOwnIsStillTheUsers()
    {
        _driver.User[Power] = 0;
        Assert.That(_service.Apply([Power]), Is.Null);
        Assert.That(_service.Restore([Power]), Is.Null);
        Assert.That(_driver.User[Power], Is.Zero);
    }

    [Test]
    public void WhatIsAlreadySetIsNotTouchedAndLeavesNoBackup()
    {
        _driver.User[Power] = 5;
        Assert.That(State(Power).CanApply, Is.False);
        Assert.That(_service.Apply([Power]), Is.Null);
        Assert.That(_driver.Saves, Is.Zero);
        Assert.That(File.Exists(BackupPath), Is.False);
    }

    [Test]
    public void TheAlternativeValueCanBeAppliedAndUndone()
    {
        _service.Apply([Power]);
        Assert.That(_service.ApplyAlternative(Power), Is.Null);
        Assert.That(_driver.User[Power], Is.EqualTo(1));
        Assert.That(State(Power).CanUseAlternative, Is.False, "Already on the alternative");
        Assert.That(_service.Restore([Power]), Is.Null);
        Assert.That(_driver.User, Is.Empty, "Back to the driver's own value, not to the suggestion applied first");
    }

    [Test]
    public void SwitchingBetweenOurTwoValuesKeepsTheOriginalOne()
    {
        _service.Apply([Power]);
        _service.ApplyAlternative(Power);
        _service.Apply([Power]);
        Assert.That(_service.Restore([Power]), Is.Null);
        Assert.That(_driver.User, Is.Empty, "The driver decided before, not the alternative");
    }

    [Test]
    public void TheDlssPresetIsAppliedWithItsOverrideSwitchedOn()
    {
        const uint preset = NvidiaSettingsService.DlssPreset, overrideOn = NvidiaSettingsService.DlssOverride;
        // The preset alone does nothing, so it does not count as set.
        _driver.User[preset] = NvidiaSettingsService.DlssPresetLatest;
        Assert.That(State(preset).CanApply, Is.True);
        Assert.That(_service.Apply([preset]), Is.Null);
        Assert.That(_driver.User[overrideOn], Is.EqualTo(1));
        Assert.That(_service.ApplyAlternative(preset), Is.Null);
        Assert.That(_service.Restore([preset]), Is.Null);
        Assert.That(_driver.User, Is.EquivalentTo(new Dictionary<uint, uint> { [preset] = NvidiaSettingsService.DlssPresetLatest }));
    }

    [TestCase("NVIDIA GeForce RTX 2060", true)]
    [TestCase("NVIDIA GeForce RTX 3080 Ti Laptop GPU", true)]
    [TestCase("NVIDIA RTX A4000", true)]
    [TestCase("Quadro RTX 5000", true)]
    [TestCase("NVIDIA GeForce RTX 4090", false)]
    [TestCase("NVIDIA GeForce RTX 5060 Ti", false)]
    [TestCase("NVIDIA RTX 2000 Ada Generation", false)]
    [TestCase("", false)]
    public void TheSuggestedDlssPresetDependsOnTheCard(string gpu, bool older)
    {
        _driver.Gpu = gpu;
        var setting = State(NvidiaSettingsService.DlssPreset).Setting;
        Assert.That(setting.Target, Is.EqualTo(older ? 11u : NvidiaSettingsService.DlssPresetLatest));
        Assert.That(setting.Alternative, Is.EqualTo(older ? NvidiaSettingsService.DlssPresetLatest : 11u));
    }

    [TestCase(NvidiaSettingsService.RayPreset, NvidiaSettingsService.RayOverride)]
    [TestCase(NvidiaSettingsService.FramePreset, NvidiaSettingsService.FrameOverride)]
    public void APresetIsAppliedWithItsOwnOverride(uint preset, uint overrideOn)
    {
        Assert.That(_service.Apply([preset]), Is.Null);
        Assert.That(_driver.User, Is.EquivalentTo(new Dictionary<uint, uint>
            { [preset] = NvidiaSettingsService.DlssPresetLatest, [overrideOn] = 1 }));
        Assert.That(_service.Restore([preset]), Is.Null);
        Assert.That(_driver.User, Is.Empty);
    }

    [Test]
    public void TheGsyncModeIsWrittenToBothItsSettings()
    {
        const uint mode = NvidiaSettingsService.GsyncMode, request = NvidiaSettingsService.GsyncRequest;
        _driver.User[mode] = 1;
        _driver.User[request] = 0;
        Assert.That(State(mode).CanApply, Is.True, "Both have to agree");
        Assert.That(_service.Apply([mode]), Is.Null);
        Assert.That((_driver.User[mode], _driver.User[request]), Is.EqualTo((1u, 1u)));
        Assert.That(_service.ApplyAlternative(mode), Is.Null);
        Assert.That((_driver.User[mode], _driver.User[request]), Is.EqualTo((2u, 2u)));
        Assert.That(State(mode).CanUseAlternative, Is.False);
        Assert.That(_service.Restore([mode]), Is.Null);
        Assert.That((_driver.User[mode], _driver.User[request]), Is.EqualTo((1u, 0u)), "Each gets its own value back");
    }

    [Test]
    public void GsyncTurnedOffInNvidiasToolsIsTurnedOnAgainAndPutBack()
    {
        const uint mode = NvidiaSettingsService.GsyncMode, request = NvidiaSettingsService.GsyncRequest;
        const uint feature = NvidiaSettingsService.GsyncFeature, app = NvidiaSettingsService.GsyncAppOverride;
        // What NVIDIA App 11 stores for "G-SYNC: Off".
        var off = new Dictionary<uint, uint> { [mode] = 0, [request] = 0, [feature] = 0, [app] = 4 };
        foreach (var (id, value) in off) _driver.User[id] = value;

        Assert.That(_service.Apply([mode]), Is.Null);
        Assert.That(_driver.User, Is.EquivalentTo(new Dictionary<uint, uint> { [mode] = 1, [request] = 1, [feature] = 1, [app] = 0 }));
        Assert.That(State(mode).IsAtTarget, Is.True);
        Assert.That(State(mode).PreviousText, Is.EqualTo(L.Get("Devices:NvidiaOff")));
        Assert.That(_service.ApplyAlternative(mode), Is.Null);
        Assert.That(_service.Restore([mode]), Is.Null);
        Assert.That(_driver.User, Is.EquivalentTo(off));
    }

    [Test]
    public void AModeThatAnotherSettingBlocksShowsAsOffAndCanBeApplied()
    {
        _driver.User[NvidiaSettingsService.GsyncMode] = 1;
        _driver.User[NvidiaSettingsService.GsyncRequest] = 1;
        _driver.User[NvidiaSettingsService.GsyncFeature] = 0;
        var state = State(NvidiaSettingsService.GsyncMode);
        Assert.That(state.CanApply, Is.True);
        Assert.That(state.CurrentText, Is.EqualTo(L.Format("Devices:NvidiaNow", L.Get("Devices:NvidiaOff"))));
        Assert.That(_service.Apply([NvidiaSettingsService.GsyncMode]), Is.Null);
        Assert.That(_service.Restore([NvidiaSettingsService.GsyncMode]), Is.Null);
        Assert.That(_driver.User[NvidiaSettingsService.GsyncFeature], Is.Zero);
        Assert.That(_driver.User.ContainsKey(NvidiaSettingsService.GsyncAppOverride), Is.False, "It was not stored before");
    }

    [Test]
    public void EveryPresetValueNvidiaWritesHasAName()
    {
        var state = State(NvidiaSettingsService.FramePreset);
        Assert.That(state.ValueText(NvidiaSettingsService.DlssPresetDefault), Is.EqualTo(L.Get("Devices:NvidiaPresetDefault")));
        Assert.That(state.CurrentText, Is.EqualTo(L.Format("Devices:NvidiaNow", L.Get("Devices:NvidiaDriverDecides"))), "Said once, not twice");
    }

    [TestCase(NvidiaSettingsService.TextureQuality, 0u, 0x14u)]
    [TestCase(NvidiaSettingsService.DlssMode, 2u, 0u)]
    [TestCase(NvidiaSettingsService.FrameRateLimit, 141u, 60u)]
    [TestCase(NvidiaSettingsService.VSync, NvidiaSettingsService.VSyncOff, NvidiaSettingsService.VSyncOn)]
    [TestCase(NvidiaSettingsService.ThreadedOptimization, 1u, 2u)]
    [TestCase(NvidiaSettingsService.ResizableBar, 0u, 1u)]
    public void ASingleValueSettingWritesOnlyItselfAndIsRestored(uint id, uint target, uint alternative)
    {
        Assert.That(_service.Apply([id]), Is.Null);
        Assert.That(_driver.User, Is.EquivalentTo(new Dictionary<uint, uint> { [id] = target }));
        Assert.That(_service.ApplyAlternative(id), Is.Null);
        Assert.That(_driver.User, Is.EquivalentTo(new Dictionary<uint, uint> { [id] = alternative }));
        Assert.That(_service.Restore([id]), Is.Null);
        Assert.That(_driver.User, Is.Empty);
    }

    [TestCase(0, 60u, null)]
    [TestCase(60, 60u, null)]
    [TestCase(165, 162u, 60u)]
    [TestCase(2000, 1023u, 60u)]
    public void TheSuggestedFrameLimitDependsOnTheScreen(int refreshRate, uint target, uint? alternative)
    {
        _service = NewService(refreshRate);
        var setting = State(NvidiaSettingsService.FrameRateLimit).Setting;
        Assert.That((setting.Target, setting.Alternative), Is.EqualTo((target, alternative)));
    }

    [Test]
    public void UnpublishedSettingsDoNotNeedTheDriverToNameThem()
    {
        _driver.Unknown.Add(NvidiaSettingsService.ResizableBar);
        Assert.That(State(NvidiaSettingsService.ResizableBar).CanApply, Is.True);
    }

    [Test]
    public void ARefusedWriteLeavesNothingToRestore()
    {
        _service.Apply([Power]);
        _driver.OnWrite = () => throw new NvidiaDrsException("NvAPI_DRS_SetSetting", -104);
        Assert.That(_service.Apply([Cache, Frames]), Does.Contain("NvAPI_DRS_SetSetting: -104"));
        Assert.That(State(Cache).CanRestore, Is.False);
        Assert.That(State(Frames).CanRestore, Is.False);
        Assert.That(State(Power).CanRestore, Is.True, "An earlier change stays restorable");
    }

    [Test]
    public void AValueChangedElsewhereAfterwardsBecomesTheOneToRestore()
    {
        _service.Apply([Power]);
        _driver.User[Power] = 3;
        _service.Apply([Power]);
        _service.Restore([Power]);
        Assert.That(_driver.User[Power], Is.EqualTo(3));
    }

    [Test]
    public void TheBackupIsOnDiskBeforeTheDriverChanges()
    {
        var saved = false;
        _driver.OnWrite = () => saved = File.Exists(BackupPath);
        _service.Apply([Power]);
        Assert.That(saved, Is.True);
    }

    [Test]
    public void FailuresAreReportedAndKeepTheBackup()
    {
        _driver.SaveError = NvidiaDrsException.InvalidUserPrivilege;
        Assert.That(_service.Apply([Power]), Is.EqualTo(L.Get("Devices:NvidiaNeedsAdministrator")));
        _driver.SaveError = -1;
        Assert.That(_service.Apply([Power]), Does.Contain("NvAPI_DRS_SaveSettings: -1"));
        _driver.SaveError = null;
        _driver.IgnoreSaves = true;
        Assert.That(_service.Apply([Power]), Is.EqualTo(L.Get("Devices:NvidiaVerifyFailed")));
        _driver.IgnoreSaves = false;
        Assert.That(_service.Apply([Power]), Is.Null);
        _driver.IgnoreSaves = true;
        Assert.That(_service.Restore([Power]), Is.EqualTo(L.Get("Devices:NvidiaVerifyFailed")));
        Assert.That(State(Power).CanRestore, Is.True);
    }

    [Test]
    public void ADriverThatRefusesToBeReadLeavesTweakCheckWithoutNvidiaRows()
    {
        _driver.OpenFails = true;

        var (states, problem) = _service.Scan();

        Assert.That(states, Is.Empty);
        Assert.That(problem, Is.Not.Null);
        Assert.That(TweakCheckService.EvaluateChoices(null, null, states.Cast<NvidiaSettingState>().ToList()), Is.Empty);
    }

    [Test]
    public void NoDriverAndUnknownSettingsAreSimplyNotAvailable()
    {
        _driver.Unknown.Add(Cache);
        Assert.That(State(Cache).CanApply, Is.False);
        Assert.That(State(Cache).CurrentText, Is.EqualTo(L.Get("Devices:NvidiaUnsupported")));
        Assert.That(_service.Apply([Cache]), Is.EqualTo(L.Get("Devices:NvidiaUnsupported")), "Nothing was applied, so it is not a success");
        Assert.That(_service.Apply([Power, Cache]), Is.EqualTo(L.Get("Devices:NvidiaUnsupported")));
        Assert.That(_driver.Saves, Is.Zero);

        _driver.Unreadable = Frames;
        Assert.That(State(Frames).Supported, Is.False);
        Assert.That(State(Power).Supported, Is.True, "The others stay usable");

        _driver.Present = false;
        Assert.That(_service.Read(), Is.Null);
        Assert.That(_service.Apply([Power]), Is.EqualTo(L.Get("Devices:NvidiaUnavailable")));
    }

    [Test]
    public void ARestoreThatCannotRunIsNotReportedAsDone()
    {
        Assert.That(_service.Restore([Power]), Is.EqualTo(L.Get("Tweaks:NoBackupAvailable")));
        _service.Apply([Power]);
        // For example after a driver update that no longer knows the setting.
        _driver.Unknown.Add(Power);
        Assert.That(_service.Restore([Power]), Is.EqualTo(L.Get("Devices:NvidiaUnsupported")));
        _driver.Unknown.Clear();
        Assert.That(State(Power).CanRestore, Is.True, "The saved value stays for later");
    }

    [Test]
    public void TheRealDriverIsReadOnlyHereAndMayBeMissing()
    {
        // On a PC without NVIDIA this proves that a missing nvapi64.dll is handled; with one, that the read works.
        using var session = new NvidiaDrs().Open();
        if (session is null) Assert.Pass("No NVIDIA driver");
        foreach (var setting in NvidiaSettingsService.Settings.Where(setting => session!.Supports(setting.Id))) session!.Read(setting.Id);
    }

    [Test]
    public void TheSettingLayoutMatchesThePublicHeader()
    {
        var buffer = NvidiaDrs.Layout.ForWrite(0x1057EB71, 7);
        Assert.Multiple(() =>
        {
            Assert.That(buffer, Has.Length.EqualTo(12320));
            Assert.That(BitConverter.ToUInt32(buffer, 0), Is.EqualTo(0x13020));
            Assert.That(BitConverter.ToUInt32(buffer, 4100), Is.EqualTo(0x1057EB71));
            Assert.That(BitConverter.ToUInt32(buffer, 8220), Is.EqualTo(7));
            Assert.That(NvidiaDrs.Layout.Parse(buffer), Is.EqualTo(new DrsValue(7, true)));
        });
        buffer[4112] = 1; // isCurrentPredefined
        Assert.That(NvidiaDrs.Layout.Parse(buffer)!.Value.IsUser, Is.False);
        buffer[4112] = 0;
        buffer[4108] = 3; // NVDRS_DEFAULT_PROFILE_LOCATION
        Assert.That(NvidiaDrs.Layout.Parse(buffer)!.Value.IsUser, Is.False);
        buffer[4104] = 3; // NVDRS_WSTRING_TYPE
        Assert.That(NvidiaDrs.Layout.Parse(buffer), Is.Null);
    }

    [Test]
    public void EverySettingAndValueHasItsText()
    {
        foreach (var setting in NvidiaSettingsService.Settings)
        {
            var state = new NvidiaSettingState(setting, true, new(5, true), null);
            foreach (var text in new[] { state.Name, state.Explanation, state.CurrentText, state.TargetText, state.ValueText(setting.Target) }) Assert.That(text, Is.Not.Empty.And.Not.Contains("Nvidia"));
        }
        var texture = new NvidiaSettingState(NvidiaSettingsService.Settings[3], true, default, null);
        Assert.That(new uint?[] { 0xfffffff6, 0, 0xa, 0x14, null, 77 }.Select(value => texture.ValueText(value)), Is.Unique);
    }
}
