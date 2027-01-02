using NUnit.Framework;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Tests;

public class InterruptLayoutTests
{
    /// <summary>CPU numbers in core order, like GetLogicalProcessorInformationEx reports them.</summary>
    private static List<LogicalCpu> Cpus(int cores, int smt = 2, Func<int, byte>? efficiency = null) =>
        Enumerable.Range(0, cores).SelectMany(core => Enumerable.Range(0, smt)
            .Select(thread => new LogicalCpu(core * smt + thread, core, efficiency?.Invoke(core) ?? 0))).ToList();

    private static ulong Mask(int from, int count) => Enumerable.Range(from, count).Aggregate(0UL, (mask, cpu) => mask | 1UL << cpu);

    [Test]
    public void EightCoresGetOneFirstThreadPerRoleOutsideCoreZero()
    {
        var layout = InterruptLayoutPlanner.Plan(Cpus(8), []);
        Assert.That(layout.Unavailable, Is.False);
        Assert.That(layout.CpuByRole[InterruptRole.Gpu], Is.EqualTo(14));
        Assert.That(layout.CpuByRole[InterruptRole.Usb], Is.EqualTo(12));
        Assert.That(layout.CpuByRole[InterruptRole.Network], Is.EqualTo(10));
        Assert.That(layout.CpuByRole[InterruptRole.Audio], Is.EqualTo(8));
        Assert.That(layout.SharedNetworkAudio, Is.False);
    }

    [Test]
    public void SixCoresOrFewerShareNetworkAndAudio()
    {
        var layout = InterruptLayoutPlanner.Plan(Cpus(6), []);
        Assert.That(layout.SharedNetworkAudio, Is.True);
        Assert.That(layout.CpuByRole[InterruptRole.Audio], Is.EqualTo(layout.CpuByRole[InterruptRole.Network]));
        var four = InterruptLayoutPlanner.Plan(Cpus(4, smt: 1), []);
        Assert.That(four.CpuByRole.Values, Has.None.EqualTo(0));
        Assert.That(InterruptLayoutPlanner.Plan(Cpus(2), []).Unavailable, Is.True);
        Assert.That(InterruptLayoutPlanner.Plan([], []).Unavailable, Is.True);
    }

    [Test]
    public void TheSharedCoreNoteIsAlsoTrueOnHybridCpusWithMoreThanSixCores()
    {
        // Core Ultra 7 258V: 4 P-cores (CPU 0-3) and 4 LP E-cores, so 8 cores but only 3 to choose from.
        Assert.That(InterruptLayoutPlanner.Plan(Cpus(8, smt: 1, efficiency: core => (byte)(core < 4 ? 1 : 0)), []).SharedNetworkAudio, Is.True);

        var manager = new System.Resources.ResourceManager("TweakHub.Resources.Maintenance", typeof(L).Assembly);
        Assert.Multiple(() =>
        {
            foreach (var (code, _) in L.Languages)
                Assert.That(manager.GetString("LayoutNoteShared", new System.Globalization.CultureInfo(code)),
                    Does.Not.Contain("6").And.Not.Contain("شش"), code);
        });
    }

    [Test]
    public void HybridUsesOnlyPerformanceCores()
    {
        // 8 P-cores with SMT (CPU 0-15, class 1), then 16 E-cores (class 0).
        var cpus = Cpus(8, efficiency: _ => 1)
            .Concat(Enumerable.Range(16, 16).Select(cpu => new LogicalCpu(cpu, cpu - 8, 0))).ToList();
        var layout = InterruptLayoutPlanner.Plan(cpus, []);
        Assert.That(layout.HybridPerformanceOnly, Is.True);
        Assert.That(layout.CpuByRole.Values, Has.All.InRange(2, 15));
    }

    [Test]
    public void OnHybridCpusOnlyCachesWithPerformanceCoresCount()
    {
        // Four P-cores with SMT and eight compact cores with a smaller L3 of their own (Ryzen AI 300).
        var compact = InterruptLayoutPlanner.Plan(Cpus(12, efficiency: core => (byte)(core < 4 ? 1 : 0)),
            [new(Mask(0, 8), 16 << 20), new(Mask(8, 16), 8 << 20)]);
        // Six P-cores, eight E-cores and two low-power E-cores, if Windows gives the last two a cache group of their own.
        var lowPower = InterruptLayoutPlanner.Plan(Cpus(16, smt: 1, efficiency: core => (byte)(core < 6 ? 2 : core < 14 ? 1 : 0)),
            [new(Mask(0, 14), 24 << 20), new(Mask(14, 2), 2 << 20)]);
        // P-cores in both groups: the choice between them still applies.
        var both = InterruptLayoutPlanner.Plan(Cpus(16, smt: 1, efficiency: core => (byte)(core % 8 < 5 ? 1 : 0)),
            [new(Mask(0, 8), 32 << 20), new(Mask(8, 8), 32 << 20)]);
        Assert.Multiple(() =>
        {
            Assert.That(compact.CpuByRole.Values, Is.EqualTo(new[] { 6, 4, 2, 2 }));
            Assert.That(compact.CacheGroupChosen, Is.False, "nothing was chosen, so nothing is claimed");
            Assert.That(lowPower.CpuByRole.Values, Is.EqualTo(new[] { 5, 4, 3, 2 }));
            Assert.That(both.CpuByRole.Values, Is.EqualTo(new[] { 12, 11, 10, 9 }));
            Assert.That(both.CacheGroupChosen, Is.True);
        });
    }

    [Test]
    public void DualCcdPicksTheCcdWithoutVCacheOrWithoutCpuZero()
    {
        var x3d = InterruptLayoutPlanner.Plan(Cpus(16), [new(Mask(0, 16), 96 << 20), new(Mask(16, 16), 32 << 20)]);
        Assert.That(x3d.CacheGroupChosen, Is.True);
        Assert.That(x3d.CpuByRole[InterruptRole.Gpu], Is.EqualTo(30));
        Assert.That(x3d.CpuByRole.Values, Has.All.GreaterThanOrEqualTo(16));

        var swapped = InterruptLayoutPlanner.Plan(Cpus(16), [new(Mask(0, 16), 32 << 20), new(Mask(16, 16), 96 << 20)]);
        Assert.That(swapped.CpuByRole.Values, Has.All.InRange(2, 15));

        var equal = InterruptLayoutPlanner.Plan(Cpus(16), [new(Mask(0, 16), 32 << 20), new(Mask(16, 16), 32 << 20)]);
        Assert.That(equal.CpuByRole.Values, Has.All.GreaterThanOrEqualTo(16));
    }

    [Test]
    public void LowestSchedulingClassGoesFirstAndEqualOnesKeepTheOldOrder()
    {
        // Eight cores where Windows prefers cores 6 and 7 (CPU 12-15).
        var ranked = Cpus(8).Select(cpu => cpu with { SchedulingClass = (byte)(cpu.Core >= 6 ? 3 : cpu.Core == 1 ? 1 : 2) }).ToList();
        var layout = InterruptLayoutPlanner.Plan(ranked, []);
        var equal = InterruptLayoutPlanner.Plan(Cpus(8).Select(cpu => cpu with { SchedulingClass = 2 }).ToList(), []);
        // Only three cores outside core 0 are not preferred, and four are needed.
        var crowded = InterruptLayoutPlanner.Plan(Cpus(8).Select(cpu => cpu with { SchedulingClass = (byte)(cpu.Core is >= 1 and <= 4 ? 3 : 2) }).ToList(), []);
        // Lunar Lake: four P-cores, all three candidates are needed anyway.
        var laptop = InterruptLayoutPlanner.Plan(Cpus(8, smt: 1, efficiency: core => (byte)(core < 4 ? 1 : 0))
            .Select(cpu => cpu with { SchedulingClass = (byte)(cpu.Index is 1 or 2 ? 2 : 1) }).ToList(), []);
        // A favoured core outside the allowed set never matters: the CCD and P-core rules come first.
        var cached = InterruptLayoutPlanner.Plan(Cpus(16).Select(cpu => cpu with { SchedulingClass = (byte)(cpu.Index >= 16 ? 9 : 1) }).ToList(),
            [new(Mask(0, 16), 96 << 20), new(Mask(16, 16), 32 << 20)]);
        Assert.Multiple(() =>
        {
            Assert.That(layout.CpuByRole.Values, Is.EqualTo(new[] { 2, 10, 8, 6 }));
            Assert.That(layout.PreferredCoresLeftFree, Is.True);
            Assert.That(crowded.CpuByRole.Values, Has.Member(8), "One of the preferred cores is needed");
            Assert.That(crowded.PreferredCoresLeftFree, Is.False, "so the note must not say that they stay free");
            Assert.That(equal.CpuByRole.Values, Is.EqualTo(new[] { 14, 12, 10, 8 }));
            Assert.That(equal.PreferredCoresLeftFree, Is.False);
            Assert.That(laptop.CpuByRole.Values, Is.EqualTo(new[] { 3, 2, 1, 1 }));
            Assert.That(laptop.PreferredCoresLeftFree, Is.False, "Nothing is left free, so nothing is claimed");
            Assert.That(cached.CpuByRole.Values, Has.All.GreaterThanOrEqualTo(16));
        });
    }

    [Test]
    public void SchedulingClassesAreReadFromTheCpuSetsOrNotAtAll()
    {
        static byte[] Set(int cpu, byte schedulingClass, int type = 0, int size = 32)
        {
            var bytes = new byte[size];
            BitConverter.GetBytes(size).CopyTo(bytes, 0);
            BitConverter.GetBytes(type).CopyTo(bytes, 4);
            bytes[14] = (byte)cpu;
            bytes[20] = schedulingClass;
            return bytes;
        }
        var cpus = Cpus(2, smt: 1);
        byte[] Classes(params byte[][] sets) => CpuTopology.WithSchedulingClasses(cpus, sets.SelectMany(set => set).ToArray()).Select(cpu => cpu.SchedulingClass).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(Classes(Set(1, 4), Set(0, 2)), Is.EqualTo(new byte[] { 2, 4 }));
            Assert.That(Classes(Set(0, 2), Set(9, 9, type: 7, size: 40), Set(1, 4)), Is.EqualTo(new byte[] { 2, 4 }), "Unknown entries are skipped");
            Assert.That(Classes(Set(0, 2)), Is.EqualTo(new byte[] { 0, 0 }), "A partial list ranks nothing");
            Assert.That(Classes(), Is.EqualTo(new byte[] { 0, 0 }));
            Assert.That(Classes(Set(0, 2), [255, 0, 0, 0, 0, 0, 0, 0]), Is.EqualTo(new byte[] { 0, 0 }), "Bad data ranks nothing");
        });
    }

    [Test]
    public void MsiIsOfferedOnlyWhereHardwareAndDriverAllowIt()
    {
        static InterruptDevice Device(string cls = "Display", bool key = true, bool on = false, PciInterrupts? hardware = PciInterrupts.LineBased | PciInterrupts.Msi, bool driverOff = false) =>
            new(@"PCI\X", "X", cls, key, on, null, InterruptPriority.Undefined, 0, 0) { Hardware = hardware, MaxMessages = 16, MsiOffByDriver = driverOff };
        Assert.Multiple(() =>
        {
            Assert.That(Device().MsiBlock, Is.EqualTo(MsiBlock.None));
            Assert.That(Device(hardware: PciInterrupts.MsiX).MsiBlock, Is.EqualTo(MsiBlock.None));
            Assert.That(Device(hardware: null).MsiBlock, Is.EqualTo(MsiBlock.None), "Windows does not say: the driver's key decides, as before");
            Assert.That(Device(hardware: PciInterrupts.LineBased).MsiBlock, Is.EqualTo(MsiBlock.Hardware));
            Assert.That(Device(driverOff: true).MsiBlock, Is.EqualTo(MsiBlock.Driver));
            Assert.That(Device(key: false).MsiBlock, Is.EqualTo(MsiBlock.NoDriverKey));
            Assert.That(Device("SCSIAdapter").MsiBlock, Is.EqualTo(MsiBlock.Storage));
            Assert.That(Device("HDC", on: true).CanChangeMsi, Is.False, "Storage is never touched");
            Assert.That(Device(on: true, driverOff: true).CanChangeMsi, Is.True, "What is on can be turned off");
            Assert.That(Device(driverOff: true).CanChangeMsi, Is.False);
            Assert.That(Device("SCSIAdapter", on: true).AllowsMsi(false), Is.False, "A playbook must not turn it off on storage either");
            Assert.That(Device("SCSIAdapter", on: true).AllowsMsi(true), Is.True, "Nothing changes");
            Assert.That(Device(driverOff: true).AllowsMsi(true), Is.False);
            Assert.That(Device(on: true, driverOff: true).AllowsMsi(false), Is.True);
            Assert.That(Device().AllowsMsi(true), Is.True);
            Assert.That(Device().HardwareText, Does.StartWith("MSI").And.Contain("16"));
            Assert.That(Device(hardware: PciInterrupts.LineBased).HardwareText, Is.EqualTo(TweakHub.Localization.L.Get("Devices:InterruptLineBased")));
            Assert.That(Device(hardware: null).HardwareText, Is.EqualTo("–"));
            Assert.That(InterruptLayoutPlanner.MsiCandidates(new[] { Device(), Device(driverOff: true), Device(hardware: PciInterrupts.LineBased), Device(on: true) }
                .Select(device => new InterruptLayoutRow(device, InterruptRole.Gpu, 2, 4, false))), Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void AnMsiZeroIsTheDriversUnlessItsInfOnlyTurnsMsiOn()
    {
        const string key = @"HKR,""Interrupt Management\MessageSignaledInterruptProperties"",";
        Assert.Multiple(() =>
        {
            Assert.That(InterruptService.IsOffByDriver(key + "MSISupported,0x00010001,0"), Is.True);
            Assert.That(InterruptService.IsOffByDriver(key + "MSISupported,0x00010001,0x0"), Is.True);
            Assert.That(InterruptService.IsOffByDriver("[x]\r\n" + key + "\"MSISupported\", %REG_DWORD%, 1 ; on\r\n"), Is.False);
            Assert.That(InterruptService.IsOffByDriver(key + "MSISupported,0x00010001,1\r\n; " + key + "MSISupported,0x00010001,0"), Is.False, "Comments do not count");
            Assert.That(InterruptService.IsOffByDriver(key + "MSISupported,0x00010001,1\r\n" + key + "MSISupported,0x00010001,0"), Is.True, "Both: respect the 0");
            Assert.That(InterruptService.IsOffByDriver("[Version]"), Is.True);
        });
    }

    [Test]
    public void RolesComeFromTheClassAndHdAudioFromTheClassCode()
    {
        static InterruptDevice Device(string cls, bool hdAudio = false, int policy = 0, ulong mask = 0) =>
            new($@"PCI\{cls}", cls, cls, true, false, null, InterruptPriority.Undefined, policy, mask, hdAudio);
        Assert.That(InterruptLayoutPlanner.RoleOf(Device("Display")), Is.EqualTo(InterruptRole.Gpu));
        Assert.That(InterruptLayoutPlanner.RoleOf(Device("USB")), Is.EqualTo(InterruptRole.Usb));
        Assert.That(InterruptLayoutPlanner.RoleOf(Device("Net")), Is.EqualTo(InterruptRole.Network));
        Assert.That(InterruptLayoutPlanner.RoleOf(Device("System", hdAudio: true)), Is.EqualTo(InterruptRole.Audio));
        Assert.That(InterruptLayoutPlanner.RoleOf(Device("System")), Is.Null);

        var layout = InterruptLayoutPlanner.Plan(Cpus(8), []);
        var rows = InterruptLayoutPlanner.Rows(layout, [Device("Display", policy: 4, mask: 1UL << 14), Device("Net"), Device("System")]);
        Assert.That(rows, Has.Count.EqualTo(2));
        Assert.That(rows[0].AlreadySet, Is.True);
        Assert.That(rows[1].AlreadySet, Is.False);
        Assert.That(rows[1].Mask, Is.EqualTo(1UL << 10));
    }

    [Test]
    public void LayoutWritesOnlyAffinityNeverMsiOrPriority()
    {
        var device = new InterruptDevice(@"PCI\GPU", "GPU", "Display", true, true, 1, InterruptPriority.High, 0, 0);
        var changes = InterruptService.BuildChanges(device, null, null, 1UL << 14);
        Assert.That(changes.Select(change => change.ValueName), Is.EquivalentTo(new[] { "DevicePolicy", "AssignmentSetOverride" }));
    }

    [Test]
    public void NativeScanReadsThisPcsPciDevices()
    {
        var devices = InterruptService.ReadDevices();
        Assert.Multiple(() =>
        {
            Assert.That(devices, Is.Not.Empty);
            Assert.That(devices.Select(device => device.Id), Is.All.StartsWith(@"PCI\").And.All.Matches<string>(id => id == id.ToUpperInvariant()),
                "Ids keep the upper case saved backups and layouts use");
            // The layout tells GPU audio from motherboard audio by slot: every HD Audio controller and GPU needs one.
            Assert.That(devices.Where(device => device.IsHdAudio || device.Class == "Display").Select(device => device.Bus), Is.All.Not.Null);
        });
    }

    [Test]
    public void AudioCoreSkipsGpuAudioAndUnusedControllers()
    {
        static InterruptDevice Audio(string id, int address, bool inUse = true) =>
            new(id, id, "System", true, true, null, InterruptPriority.Undefined, 0, 0, true, 48, address, inUse);
        var gpu = new InterruptDevice(@"PCI\VEN_1002&DEV_73A5\1", "GPU", "Display", true, true, 1, InterruptPriority.Undefined, 0, 0,
            Bus: 48, Address: 0);
        var layout = InterruptLayoutPlanner.Plan(Cpus(8), []);
        IReadOnlyList<InterruptLayoutRow> Rows(InterruptDevice audio) => InterruptLayoutPlanner.Rows(layout, [gpu, audio]);

        // Radeon HDMI/DP audio: function 1 of the GPU slot, same vendor.
        var hdmi = Rows(Audio(@"PCI\VEN_1002&DEV_AB28\2", 1));
        Assert.That(hdmi[1].Skip, Is.EqualTo(LayoutSkip.GpuAudio));
        Assert.That(InterruptLayoutPlanner.HasAudio(hdmi), Is.False);

        // APU: onboard HD Audio shares the slot but not the vendor.
        var onboard = Rows(Audio(@"PCI\VEN_1022&DEV_15E3\3", 6));
        Assert.That(onboard[1].Skip, Is.Null);
        Assert.That(InterruptLayoutPlanner.HasAudio(onboard), Is.True);

        // Realtek disabled by a user who plays with a USB DAC.
        var unused = Rows(Audio(@"PCI\VEN_1022&DEV_1487\4", 0x10003, inUse: false));
        Assert.That(unused[1].Skip, Is.EqualTo(LayoutSkip.AudioUnused));
        Assert.That(unused[1].AlreadySet, Is.False);
    }

    [Test]
    public void UsbControllerWithTheDacAndNoInputGetsTheAudioCore()
    {
        var mouse = new Guid("4d36e96f-e325-11ce-bfc1-08002be10318");
        var keyboard = new Guid("4d36e96b-e325-11ce-bfc1-08002be10318");
        var media = new Guid("4d36e96c-e325-11ce-bfc1-08002be10318");
        Guid dac = Guid.NewGuid(), headset = Guid.NewGuid(), receiver = Guid.NewGuid();
        DeviceNode Node(string id, string parent, Guid cls = default, Guid? container = null, string name = "") => new(id, parent, cls, container, name);
        var nodes = new List<DeviceNode>
        {
            Node(@"PCI\USB1", @"PCI\ROOT"), Node(@"USB\ROOT_HUB30\1", @"PCI\USB1"),
            Node(@"USB\VID_06CB\DAC", @"USB\ROOT_HUB30\1", media, dac),
            // A headset's media keys show up as a keyboard of the same physical device: not input.
            Node(@"PCI\USB2", @"PCI\ROOT"), Node(@"USB\ROOT_HUB30\2", @"PCI\USB2"),
            Node(@"USB\VID_1111\HEADSET", @"USB\ROOT_HUB30\2", media, headset),
            Node(@"HID\VID_1111\KEYS", @"USB\VID_1111\HEADSET", keyboard, headset),
            Node(@"PCI\USB3", @"PCI\ROOT"), Node(@"USB\ROOT_HUB30\3", @"PCI\USB3"),
            Node(@"USB\VID_046D\RECEIVER", @"USB\ROOT_HUB30\3", default, receiver),
            Node(@"HID\VID_046D\MOUSE", @"USB\VID_046D\RECEIVER", mouse, receiver),
            Node(@"USB\VID_2708\EVO8", @"USB\ROOT_HUB30\3", media, Guid.NewGuid()),
            Node(@"SWD\MMDEVAPI\{0.0.0.00000000}.{dac}", @"SWD\MMDEVAPI", default, dac, "Headphones (DAC)"),
            Node(@"SWD\MMDEVAPI\{0.0.1.00000000}.{mic}", @"SWD\MMDEVAPI", default, headset, "Mic (Headset)"),
        };
        var usb = InterruptLayoutPlanner.UsbUse(nodes, ["{0.0.0.00000000}.{DAC}", "{0.0.1.00000000}.{mic}"]);
        Assert.That(usb[@"PCI\USB1"], Is.EqualTo(usb[@"PCI\USB1"] with { Mouse = false, Keyboard = false }));
        Assert.That(usb[@"PCI\USB1"].Audio, Is.EqualTo(new[] { "Headphones (DAC)" }));
        Assert.That(usb[@"PCI\USB2"].HasInput, Is.False);
        Assert.That(usb[@"PCI\USB3"].Mouse, Is.True);
        Assert.That(usb[@"PCI\USB3"].Audio, Is.Empty, "the EVO8 is not a default device here");

        static InterruptDevice Controller(string id) => new(id, "xHCI", "USB", true, true, 8, InterruptPriority.Undefined, 0, 0);
        var layout = InterruptLayoutPlanner.Plan(Cpus(8), []);
        var rows = InterruptLayoutPlanner.Rows(layout, [Controller(@"PCI\USB1"), Controller(@"PCI\USB3")], usb);
        Assert.That(rows[0].Role, Is.EqualTo(InterruptRole.Audio));
        Assert.That(rows[0].Cpu, Is.EqualTo(layout.CpuByRole[InterruptRole.Audio]));
        Assert.That(rows[0].AudioDevice, Is.EqualTo("Headphones (DAC)"));
        Assert.That(rows[1].Role, Is.EqualTo(InterruptRole.Usb));
        Assert.That(InterruptLayoutPlanner.HasAudio(rows), Is.True);

        // The same DAC next to the mouse stays on the USB core.
        var shared = InterruptLayoutPlanner.Rows(layout, [Controller(@"PCI\USB1")],
            new Dictionary<string, UsbControllerUse> { [@"PCI\USB1"] = new(true, false, false, ["Headphones (DAC)"]) });
        Assert.That(shared[0].Role, Is.EqualTo(InterruptRole.Usb));
    }

    [Test]
    public void TheUsbControllerWithTheMouseKeepsItsCoreForInput()
    {
        static InterruptDevice Controller(string id, bool working = true) =>
            new(id, "xHCI", "USB", true, true, 8, InterruptPriority.Undefined, 0, 0, Working: working);
        var layout = InterruptLayoutPlanner.Plan(Cpus(8), []);
        int usbCore = layout.CpuByRole[InterruptRole.Usb], other = layout.CpuByRole[InterruptRole.Network], audio = layout.CpuByRole[InterruptRole.Audio];
        var usb = new Dictionary<string, UsbControllerUse>
        {
            ["CAMERA"] = new(false, false, true, []), ["MOUSE"] = new(true, false, false, []),
            ["KEYBOARD"] = new(false, true, false, []), ["DAC"] = new(false, false, false, ["DAC"])
        };
        IEnumerable<int> CpusOf(params InterruptDevice[] devices) => InterruptLayoutPlanner.Rows(layout, devices, usb).Select(row => row.Cpu);
        Assert.Multiple(() =>
        {
            Assert.That(CpusOf(Controller("CAMERA"), Controller("MOUSE"), Controller("KEYBOARD"), Controller("DAC"), Controller("EMPTY")),
                Is.EqualTo(new[] { other, usbCore, usbCore, audio, other }));
            Assert.That(CpusOf(Controller("CAMERA"), Controller("EMPTY")), Is.EqualTo(new[] { usbCore, usbCore }), "no mouse found: as before");
            Assert.That(CpusOf(Controller("CAMERA"), Controller("MOUSE", working: false)), Is.EqualTo(new[] { usbCore, usbCore }), "a disabled controller has no precedence");
        });
    }

    [Test]
    public void ADacCanOnlyMoveToAWorkingControllerWithoutInput()
    {
        static InterruptDevice Controller(string id, bool working = true) =>
            new(id, "xHCI", "USB", true, true, 8, InterruptPriority.Undefined, 0, 0, Working: working);
        var layout = InterruptLayoutPlanner.Plan(Cpus(8), []);
        var usb = new Dictionary<string, UsbControllerUse> { ["SHARED"] = new(true, false, false, ["DAC"]), ["KEYBOARD"] = new(false, true, false, []) };
        bool Free(params InterruptDevice[] devices) => InterruptLayoutPlanner.HasUsbWithoutInput(InterruptLayoutPlanner.Rows(layout, devices, usb), usb);
        Assert.Multiple(() =>
        {
            Assert.That(Free(Controller("SHARED"), Controller("KEYBOARD")), Is.False);
            Assert.That(Free(Controller("SHARED"), Controller("EMPTY", working: false)), Is.False);
            Assert.That(Free(Controller("SHARED"), Controller("EMPTY")), Is.True);
        });
    }

    [Test]
    public void DisabledDevicesAndCardsWithoutALinkGetNoMask()
    {
        static InterruptDevice Nic(string id, bool working = true, bool? link = true) =>
            new(id, id, "Net", true, true, 4, InterruptPriority.Undefined, 0, 0, Working: working, NetConnected: link);
        var layout = InterruptLayoutPlanner.Plan(Cpus(8), []);
        var rows = InterruptLayoutPlanner.Rows(layout, [Nic(@"PCI\ETH2"), Nic(@"PCI\ETH1", working: false, link: null), Nic(@"PCI\WIFI", link: false),
            new InterruptDevice(@"PCI\USB", "USB", "USB", true, true, 8, InterruptPriority.Undefined, 0, 0, Working: false)]);
        Assert.That(rows.Select(row => row.Skip), Is.EqualTo(new LayoutSkip?[] { null, LayoutSkip.Disabled, LayoutSkip.NetDisconnected, LayoutSkip.Disabled }));
        Assert.That(rows.Count(row => row.Skip is null && !row.AlreadySet), Is.EqualTo(1));
    }

    [Test]
    public void MsiStoragePinsAndActiveAffinity()
    {
        static InterruptDevice Device(string cls, bool msi, int policy = 0, ulong mask = 0) =>
            new($@"PCI\{cls}", cls, cls, true, msi, 4, InterruptPriority.Undefined, policy, mask);
        var layout = InterruptLayoutPlanner.Plan(Cpus(8), []);
        var rows = InterruptLayoutPlanner.Rows(layout, [Device("Net", msi: false), Device("Display", msi: true)]);
        Assert.That(InterruptLayoutPlanner.MsiCandidates(rows).Select(row => row.Device.Class), Is.EqualTo(new[] { "Net" }));

        Assert.That(InterruptLayoutPlanner.PinnedStorage([Device("SCSIAdapter", true, 4, 1UL << 3), Device("SCSIAdapter", true, 5),
            Device("HDC", true, 4, 0b1100), Device("Net", true, 4, 1)]).Count, Is.EqualTo(1));

        // Windows reports the allocated targets; before a restart they are still the old ones (0 = no specific CPU).
        Assert.That(InterruptLayoutPlanner.IsActive(1UL << 14, [1UL << 14, 1UL << 14]), Is.True);
        Assert.That(InterruptLayoutPlanner.IsActive(1UL << 14, [0]), Is.False);
        Assert.That(InterruptLayoutPlanner.IsActive(1UL << 14, []), Is.False);
    }

    [Test]
    public void DriftCheckFindsTheDeviceOfAnInterruptKey()
    {
        Assert.That(InterruptService.InterruptKeyDevice(
            @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Enum\PCI\VEN_10DE&DEV_2684\4&1&0&0008\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties"),
            Is.EqualTo(@"PCI\VEN_10DE&DEV_2684\4&1&0&0008"));
        Assert.That(InterruptService.InterruptKeyDevice(
            @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Enum\PCI\VEN_1002&DEV_73A5&SUBSYS_05041043&REV_C0\6&e5c6fd0&0&00000019\Device Parameters\Interrupt Management\Affinity Policy"),
            Is.EqualTo(@"PCI\VEN_1002&DEV_73A5&SUBSYS_05041043&REV_C0\6&e5c6fd0&0&00000019"));
        Assert.That(InterruptService.InterruptKeyDevice(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\X"), Is.Null);
    }

    // Every value the service manages, as if TweakHub had written it.
    private static Func<string, string, RegistryValueChange?> Written(InterruptDevice device, bool? msi, InterruptPriority? priority, ulong? mask)
    {
        var writes = InterruptService.BuildChanges(device, msi, priority, mask);
        return (key, name) => writes.FirstOrDefault(change => change.KeyPath == key && change.ValueName == name);
    }

    [Test]
    public void DriftIsAnySettingThatDiffersFromTheLastWrite()
    {
        if (!CpuTopology.Supported) Assert.Ignore("Needs at most 64 logical processors.");
        var cpu = CpuTopology.AllowedMask & (~CpuTopology.AllowedMask + 1);
        InterruptDevice Now(bool msi, InterruptPriority priority, int policy, ulong mask, string type = "Net", bool capable = true) =>
            new(@"PCI\VEN_1&DEV_2\3", "Adapter", type, capable, msi, null, priority, policy, mask);
        InterruptDrift? Drift(InterruptDevice now, bool? msi = true, InterruptPriority? priority = InterruptPriority.High, ulong? mask = null) =>
            InterruptService.Drift(now, Written(now, msi, priority, mask ?? cpu));

        var kept = Now(true, InterruptPriority.High, 4, cpu);
        Assert.Multiple(() =>
        {
            Assert.That(Drift(kept), Is.Null, "still in effect");
            Assert.That(InterruptService.Drift(kept, (_, _) => null), Is.Null, "never written by TweakHub");

            var original = Drift(Now(false, InterruptPriority.Undefined, 0, 0))!;
            Assert.That((original.Msi, original.Priority, original.AffinityMask), Is.EqualTo(((bool?)true, (InterruptPriority?)InterruptPriority.High, (ulong?)cpu)), "back at the original");

            var other = Drift(Now(true, InterruptPriority.Low, 4, cpu << 1))!;
            Assert.That((other.Msi, other.Priority, other.AffinityMask), Is.EqualTo(((bool?)null, (InterruptPriority?)InterruptPriority.High, (ulong?)cpu)), "changed to another value");

            var partial = Drift(Now(false, InterruptPriority.High, 4, cpu))!;
            Assert.That((partial.Msi, partial.Priority, partial.AffinityMask), Is.EqualTo(((bool?)true, (InterruptPriority?)null, (ulong?)null)), "only MSI is gone");

            // Automatic affinity writes "no policy": the driver's own policy is fine, another fixed choice is not.
            Assert.That(Drift(Now(true, InterruptPriority.High, 0, 0), mask: 0), Is.Null);
            Assert.That(Drift(Now(true, InterruptPriority.High, 3, 0), mask: 0), Is.Null);
            Assert.That(Drift(Now(true, InterruptPriority.High, 4, cpu), mask: 0)!.AffinityMask, Is.Zero);

            // The guards of a normal apply also hold here.
            Assert.That(Drift(Now(false, InterruptPriority.High, 4, cpu, "SCSIAdapter")), Is.Null, "MSI of storage is never written");
            Assert.That(Drift(Now(false, InterruptPriority.High, 4, cpu, capable: false)), Is.Null, "the driver no longer declares MSI");
            if (CpuTopology.AllowedMask != ulong.MaxValue)
                Assert.That(Drift(Now(true, InterruptPriority.High, 0, 0), mask: ~CpuTopology.AllowedMask), Is.Null, "processors this PC no longer has");
        });
    }

    [Test]
    public void DevicesWhoseDriverSpreadsInterruptsAreLeftAlone()
    {
        var device = new InterruptDevice(@"PCI\NET\1", "Network", "Net", true, true, 8, InterruptPriority.Undefined, InterruptDevice.SpreadMessagesPolicy, 0);
        var layout = InterruptLayoutPlanner.Plan(Cpus(8), []);
        RegistryValueChange? Written(string key, string name) =>
            InterruptService.BuildChanges(device, null, null, CpuTopology.AllowedMask & (~CpuTopology.AllowedMask + 1)).FirstOrDefault(change => change.KeyPath == key && change.ValueName == name);
        Assert.Multiple(() =>
        {
            Assert.That(InterruptLayoutPlanner.Rows(layout, [device]), Is.Empty);
            Assert.That(InterruptLayoutPlanner.Rows(layout, [device with { Policy = 0 }]), Has.Count.EqualTo(1));
            Assert.That(InterruptService.Drift(device, Written), Is.Null, "the driver's choice is not reported as a change to undo");
            Assert.That(InterruptService.Drift(device with { Policy = 0 }, Written), Is.Not.Null);
        });
    }

    [Test]
    public void DriftTextNamesOnlyTheSettingsThatChanged()
    {
        var device = new InterruptDevice(@"PCI\A\1", "Adapter", "Net", true, false, null, InterruptPriority.Undefined, 0, 0);
        Assert.That(new InterruptDrift(device, true, null, null).Text, Is.EqualTo($"Adapter · {L.Get("Devices:InterruptMsi")}"));
        Assert.That(new InterruptDrift(device with { Name = "" }, null, InterruptPriority.High, 1).Text,
            Is.EqualTo($@"PCI\A\1 · {L.Get("Devices:ColumnPriority")}, {L.Get("Devices:ColumnAffinity")}"));
    }

    [Test]
    public void FrontPanelMeansAPluggedJackOnTheFrontOfTheCase()
    {
        static AudioEndpoints.KsJackDescription Jack(int geo, int gen, int connected) => new() { GeoLocation = geo, GenLocation = gen, IsConnected = connected };
        Assert.That(AudioEndpoints.IsFrontPanel(Jack(2, 0, 1)), Is.True);
        Assert.That(AudioEndpoints.IsFrontPanel(Jack(1, 0, 1)), Is.False, "rear panel");
        Assert.That(AudioEndpoints.IsFrontPanel(Jack(2, 0, 0)), Is.False, "nothing plugged in");
        Assert.That(AudioEndpoints.IsFrontPanel(Jack(2, 2, 1)), Is.False, "front of a separate box, such as a monitor");
    }

    [Test]
    public void CpuLoadComesFromTimeDeltas()
    {
        static byte[] Entry(long idle, long kernel, long user, long dpc, long interrupt, uint count)
        {
            var entry = new byte[48];
            foreach (var (value, index) in new[] { idle, kernel, user, dpc, interrupt }.Select((value, index) => (value, index)))
                BitConverter.GetBytes(value).CopyTo(entry, index * 8);
            BitConverter.GetBytes(count).CopyTo(entry, 40);
            return entry;
        }
        var load = CpuLoad.Compare(Entry(0, 0, 0, 0, 0, 0), Entry(750, 900, 100, 10, 10, 2000), 2).Single();
        Assert.That(load.BusyPercent, Is.EqualTo(25).Within(0.01));
        Assert.That(load.InterruptDpcPercent, Is.EqualTo(2).Within(0.01));
        Assert.That(load.InterruptsPerSecond, Is.EqualTo(1000));
    }

    [Test]
    public void ParsesUnifiedLevelThreeCaches()
    {
        static byte[] Record(byte level, uint bytes, ulong mask)
        {
            var record = new byte[56];
            BitConverter.GetBytes(2).CopyTo(record, 0); // RelationCache
            BitConverter.GetBytes(56).CopyTo(record, 4);
            record[8] = level;
            BitConverter.GetBytes(bytes).CopyTo(record, 12);
            BitConverter.GetBytes((ushort)1).CopyTo(record, 38);
            BitConverter.GetBytes(mask).CopyTo(record, 40);
            return record;
        }
        var buffer = Record(2, 1 << 20, 0x3).Concat(Record(3, 32u << 20, 0xffff)).Concat(Record(3, 96u << 20, 0xffff0000)).ToArray();
        var caches = CpuTopology.ParseL3(buffer);
        Assert.That(caches, Has.Count.EqualTo(2));
        Assert.That(caches[0], Is.EqualTo(new CacheGroup(0xffff, 32 << 20)));
        Assert.That(caches[1].Bytes, Is.EqualTo(96 << 20));
    }

    [Test]
    public void AnUnreadablePcSkipsTheStartupDriftWarning()
    {
        Exception[] failures =
        [
            new System.ComponentModel.Win32Exception(), new System.Net.NetworkInformation.NetworkInformationException(),
            new System.Security.SecurityException(), new UnauthorizedAccessException(), new System.IO.IOException()
        ];
        foreach (var failure in failures)
            Assert.That(InterruptService.NoneIfUnreadable(() => throw failure), Is.Empty, failure.GetType().Name);
    }
}
