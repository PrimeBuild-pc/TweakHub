using System.IO;
using System.Runtime.InteropServices;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class DisplayServiceTests
{
    // Transcribed from nvapi.h (#pragma pack(push,8)); enums are 4 bytes, NvU8 one.
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct ColorDataV5Data { public byte colorFormat, colorimetry, dynamicRange; public int bpc, colorSelectionPolicy, depth; }
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct ColorDataV5 { public uint version; public ushort size; public byte cmd; public ColorDataV5Data data; }

    [Test]
    public void ColorDataMatchesTheHeader()
    {
        int Data(string field) => (int)Marshal.OffsetOf<ColorDataV5>("data") + (int)Marshal.OffsetOf<ColorDataV5Data>(field);
        Assert.Multiple(() =>
        {
            Assert.That(NvidiaColorData.Length, Is.EqualTo(Marshal.SizeOf<ColorDataV5>()));
            Assert.That(NvidiaColorData.SizeField, Is.EqualTo((int)Marshal.OffsetOf<ColorDataV5>("size")));
            Assert.That(NvidiaColorData.Command, Is.EqualTo((int)Marshal.OffsetOf<ColorDataV5>("cmd")));
            Assert.That(NvidiaColorData.Format, Is.EqualTo(Data("colorFormat")));
            Assert.That(NvidiaColorData.Colorimetry, Is.EqualTo(Data("colorimetry")));
            Assert.That(NvidiaColorData.Range, Is.EqualTo(Data("dynamicRange")));
            Assert.That(NvidiaColorData.Bpc, Is.EqualTo(Data("bpc")));
            Assert.That(NvidiaColorData.Policy, Is.EqualTo(Data("colorSelectionPolicy")));
            Assert.That(NvidiaColorData.Depth, Is.EqualTo(Data("depth")));
            Assert.That(NvidiaColorData.Version, Is.EqualTo((uint)(Marshal.SizeOf<ColorDataV5>() | 5 << 16))); // MAKE_NVAPI_VERSION
        });
    }

    [Test]
    public void DevModeHasTheSizeOfDevModeW() => Assert.That(Marshal.SizeOf<WindowsDisplayModes.DevMode>(), Is.EqualTo(220));

    private sealed class Modes : IDisplayModes
    {
        public int Refresh = 60, Persisted = 60;
        public bool Refuse;
        public IReadOnlyList<ScreenMode> Screens() => [new("monitor", @"\\.\DISPLAY1", true, 2560, 1440, Refresh, 144)];
        public bool SetRefresh(string device, int refresh, bool persist)
        {
            if (Refuse) return false;
            Refresh = refresh;
            if (persist) Persisted = refresh;
            return true;
        }
    }

    private sealed class Nvidia : INvidiaColor
    {
        public OutputColor Color = new(0, 0, OutputColor.Limited, OutputColor.Bpc8, 1);
        public bool Missing, Ignores, RefusesSet;
        public int Control(string device, byte[] data)
        {
            if (Missing) return -6;
            var asked = NvidiaColorData.Parse(data);
            switch (data[NvidiaColorData.Command])
            {
                case NvidiaColorData.Get: NvidiaColorData.Build(NvidiaColorData.Get, Color).CopyTo(data, 0); return 0;
                case NvidiaColorData.Set:
                    if (RefusesSet) return -104;
                    if (!Ignores) Color = asked;
                    return 0;
                default: return asked.Bpc == OutputColor.Bpc8 ? 0 : -104; // a screen without 10 bpc
            }
        }
    }

    private string _path = null!;
    private Modes _modes = null!;
    private Nvidia _nvidia = null!;
    private DisplayService _service = null!;

    [SetUp]
    public void SetUp()
    {
        _path = Path.Combine(Path.GetTempPath(), $"display-{Guid.NewGuid():N}.json");
        _modes = new();
        _nvidia = new();
        _service = new(_modes, _nvidia, _path);
    }

    [TearDown]
    public void TearDown() => File.Delete(_path);

    private ScreenState State => _service.Read().Single();

    [Test]
    public void OnlySupportedColoursAreOffered() =>
        Assert.That(State.Choices, Is.EqualTo(new[] { OutputColor.RgbWith(OutputColor.Full, 2), OutputColor.RgbWith(OutputColor.Limited, 2) }));

    [Test]
    public void WithoutNvidiaThereIsNoColourToChange()
    {
        _nvidia.Missing = true;
        Assert.That((State.Color, State.Choices.Count), Is.EqualTo(((OutputColor?)null, 0)));
    }

    [Test]
    public void RefreshRateIsPersistedOnlyWhenKept()
    {
        var change = _service.ChangeRefresh(State.Mode, 144);
        Assert.That((_modes.Refresh, _modes.Persisted), Is.EqualTo((144, 60)));
        change.Keep();
        Assert.That((_modes.Persisted, State.Backup?.Refresh), Is.EqualTo((144, (int?)60)));
    }

    [Test]
    public void RevertingTheRefreshRateLeavesNothingBehind()
    {
        _service.ChangeRefresh(State.Mode, 144).Revert();
        Assert.That((_modes.Refresh, _modes.Persisted, State.Backup), Is.EqualTo((60, 60, (ScreenBackup?)null)));
    }

    [Test]
    public void GoingBackToTheSavedRateClearsIt()
    {
        _service.ChangeRefresh(State.Mode, 144).Keep();
        _service.ChangeRefresh(State.Mode, 60).Keep();
        Assert.That(State.Backup, Is.Null);
    }

    [Test]
    public void ARefusedRefreshRateSavesNothing()
    {
        _modes.Refuse = true;
        Assert.Throws<InvalidOperationException>(() => _service.ChangeRefresh(State.Mode, 144));
        Assert.That(State.Backup, Is.Null);
    }

    [Test]
    public void ColourCanBeKeptAndRestoredExactly()
    {
        var original = _nvidia.Color;
        _service.ChangeColor(State.Mode, OutputColor.RgbWith(OutputColor.Full, 2)).Keep();
        Assert.That(State.Backup?.Color, Is.EqualTo(original));
        _service.ChangeColor(State.Mode, original).Keep();
        Assert.That((_nvidia.Color, State.Backup), Is.EqualTo((original, (ScreenBackup?)null)));
    }

    [Test]
    public void RevertingTheColourPutsThePreviousOneBack()
    {
        var original = _nvidia.Color;
        _service.ChangeColor(State.Mode, OutputColor.RgbWith(OutputColor.Full, 2)).Revert();
        Assert.That((_nvidia.Color, State.Backup), Is.EqualTo((original, (ScreenBackup?)null)));
    }

    [Test]
    public void AColourTheDriverDoesNotKeepIsReported()
    {
        _nvidia.Ignores = true;
        Assert.Throws<InvalidOperationException>(() => _service.ChangeColor(State.Mode, OutputColor.RgbWith(OutputColor.Full, 2)));
        Assert.That(State.Backup, Is.Null);
    }

    [Test]
    public void ARefusedColourKeepsOnlyWhatAnEarlierChangeSaved()
    {
        var original = _nvidia.Color;
        var target = OutputColor.RgbWith(OutputColor.Full, 2);
        _nvidia.RefusesSet = true;
        Assert.Throws<NvidiaDrsException>(() => _service.ChangeColor(State.Mode, target));
        Assert.That(State.Backup, Is.Null);

        _nvidia.RefusesSet = false;
        _service.ChangeColor(State.Mode, target).Keep();
        _nvidia.RefusesSet = true;
        Assert.Throws<NvidiaDrsException>(() => _service.ChangeColor(State.Mode, original));
        Assert.That(State.Backup?.Color, Is.EqualTo(original));
    }

    [Test, Explicit("Reads the screens of this computer; changes nothing.")]
    public void ReadsTheScreensOfThisComputer()
    {
        foreach (var state in DisplayService.Instance.Read()) TestContext.Out.WriteLine($"{state.Mode}\n  colour: {state.Color?.ToString() ?? "not NVIDIA"}");
    }
}
