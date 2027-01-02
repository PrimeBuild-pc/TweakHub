using NUnit.Framework;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Tests;

public class UnusedDevicePlannerTests
{
    private const string Nic = @"PCI\VEN_8086&DEV_125C\2";
    private const string GpuFunction = @"HDAUDIO\FUNC_01&VEN_10DE\1";
    private const string RealtekFunction = @"HDAUDIO\FUNC_01&VEN_10EC\1";
    private const string GpuOut = "{0.0.0.00000000}.{gpu}";
    private const string RealtekOut = "{0.0.0.00000000}.{rt-out}";
    private const string RealtekMic = "{1.0.0.00000000}.{rt-mic}";

    private static PnpDeviceInfo D(string id, string name, string cls = "System", string parent = "", int problem = 0, bool present = true, int bus = -1, int address = -1, string service = "") =>
        new(id, name, cls, problem == 0 ? "OK" : "Error", present, problem, parent, service, "") { Rule = DeviceService.MatchRule(id, name, service), BusNumber = bus, Address = address };

    private static PnpDeviceInfo Endpoint(string id, string parent) => D(@"SWD\MMDEVAPI\" + id, "Endpoint", "AudioEndpoint", parent);

    // A graphics card with HDMI audio, a motherboard codec with speakers and a microphone, a network card, a disk and a keyboard.
    private static List<PnpDeviceInfo> Pc() =>
    [
        D(@"PCI\ROOT", "Root"),
        D(@"PCI\VEN_10DE&DEV_1\1", "GPU", "Display", @"PCI\ROOT", bus: 1, address: 0),
        D(@"PCI\VEN_10DE&DEV_2\1", "GPU audio controller", "MEDIA", @"PCI\ROOT", bus: 1, address: 1),
        D(GpuFunction, "NVIDIA High Definition Audio", "MEDIA", @"PCI\VEN_10DE&DEV_2\1"),
        Endpoint(GpuOut, GpuFunction),
        D(@"PCI\VEN_8086&DEV_3\1", "Audio controller", "MEDIA", @"PCI\ROOT", bus: 0, address: 0x1F0003),
        D(RealtekFunction, "Realtek High Definition Audio", "MEDIA", @"PCI\VEN_8086&DEV_3\1"),
        Endpoint(RealtekOut, RealtekFunction),
        Endpoint(RealtekMic, RealtekFunction),
        D(Nic, "Intel Ethernet #2", "Net", @"PCI\ROOT"),
        D(@"SCSI\DISK\1", "Disk", "DiskDrive", @"PCI\ROOT"),
        D(@"HID\KBD\1", "Keyboard", "Keyboard", @"USB\HUB\1")
    ];

    private static DeviceService.UsageContext Context(params string[] disconnected) =>
        new(true, true, new HashSet<string>(disconnected, StringComparer.OrdinalIgnoreCase), AnyNicConnected: true);

    private static AudioState Audio(AudioRoles gpu, AudioRoles realtek) => new(
    [
        new AudioDevice(GpuOut, "Monitor", false, 9, gpu),
        new AudioDevice(RealtekOut, "Speakers", false, 1, realtek),
        new AudioDevice(RealtekMic, "Mic", true, 4, realtek)
    ]);

    private static readonly AudioChoice Realtek = new(RealtekOut, RealtekMic, false);

    private static PlanItem? Find(IEnumerable<PlanItem> plan, string id) => plan.FirstOrDefault(item => item.Device.Id == id);

    [Test]
    public void ThePresetChangesDisconnectedCardsAndSpareAudio()
    {
        var audio = Audio(AudioRoles.None, AudioRoles.Console);
        var standard = UnusedDevicePlanner.Plan(Pc(), Context(Nic), DevicePreset.Standard, audio, Realtek);
        var gaming = UnusedDevicePlanner.Plan(Pc(), Context(Nic), DevicePreset.Gaming, audio, Realtek);
        Assert.Multiple(() =>
        {
            Assert.That(Find(standard, Nic)?.Decision, Is.EqualTo(PlanDecision.Review));
            Assert.That(Find(gaming, Nic), Has.Property("Decision").EqualTo(PlanDecision.Recommended).And.Property("CautionKey").EqualTo("Devices:CautionCable"));
            Assert.That(Find(standard, GpuFunction)?.Decision, Is.EqualTo(PlanDecision.Review));
            Assert.That(Find(gaming, GpuFunction)?.Decision, Is.EqualTo(PlanDecision.Recommended));
        });
    }

    [Test]
    public void ChangingThePairRecalculatesWhichAudioIsSpare()
    {
        var audio = Audio(AudioRoles.None, AudioRoles.None);
        var hdmi = UnusedDevicePlanner.Plan(Pc(), Context(), DevicePreset.Gaming, audio, new AudioChoice(GpuOut, null, false));
        var realtek = UnusedDevicePlanner.Plan(Pc(), Context(), DevicePreset.Gaming, audio, Realtek);
        Assert.Multiple(() =>
        {
            Assert.That(Find(hdmi, GpuFunction), Is.Null, "the chosen output keeps its function");
            Assert.That(Find(hdmi, RealtekFunction)?.Decision, Is.EqualTo(PlanDecision.Recommended));
            Assert.That(Find(realtek, RealtekFunction), Is.Null);
            Assert.That(Find(realtek, GpuFunction)?.Decision, Is.EqualTo(PlanDecision.Recommended));
            // A pair without playback (nothing picked among several headsets) counts as skipped: no output is offered.
            var noOutput = UnusedDevicePlanner.Plan(Pc(), Context(), DevicePreset.Gaming, audio, new AudioChoice(null, RealtekMic, false));
            Assert.That(Find(noOutput, GpuFunction), Is.Null);
            Assert.That(Find(noOutput, RealtekFunction), Is.Null);
        });
    }

    [Test]
    public void SkippedOrUnknownAudioOffersNoAudioFunction()
    {
        foreach (var plan in new[]
        {
            UnusedDevicePlanner.Plan(Pc(), Context(), DevicePreset.Gaming, Audio(AudioRoles.None, AudioRoles.Console), new AudioChoice(null, null, true)),
            UnusedDevicePlanner.Plan(Pc(), Context(), DevicePreset.Gaming, null, Realtek)
        })
            Assert.That(plan.Where(item => item.Device.Class == "MEDIA"), Is.Empty);
    }

    [Test]
    public void AFunctionHostingAnotherDefaultCannotBeSelected()
    {
        // The monitor is still the default communications device: Windows would move that role.
        var item = Find(UnusedDevicePlanner.Plan(Pc(), Context(), DevicePreset.Gaming, Audio(AudioRoles.Communications, AudioRoles.Console), Realtek), GpuFunction);
        Assert.That(item, Has.Property("Decision").EqualTo(PlanDecision.Excluded).And.Property("ReasonKey").EqualTo("Devices:PlanExcludedAudioDefault"));
    }

    [Test]
    public void AudioIsSkippedIfAChosenOrDefaultEndpointCannotBeMapped()
    {
        var pc = Pc();
        pc.RemoveAll(device => device.Id == Endpoint(RealtekMic, RealtekFunction).Id);
        var audio = Audio(AudioRoles.None, AudioRoles.Console);
        foreach (var choice in new[] { Realtek, Realtek with { MicId = null } })
            Assert.That(Find(UnusedDevicePlanner.Plan(pc, Context(), DevicePreset.Gaming, audio, choice), GpuFunction), Is.Null);
    }

    [Test]
    public void RevalidationSkipsChangedDependenciesAndDefaultAudioRoles()
    {
        var pc = Pc();
        var audio = Audio(AudioRoles.None, AudioRoles.Console);
        var original = UnusedDevicePlanner.Plan(pc, Context(Nic), DevicePreset.Gaming, audio, Realtek);
        var refreshed = UnusedDevicePlanner.Plan(pc, Context(Nic) with { BoundNics = new HashSet<string> { Nic } },
            DevicePreset.Gaming, Audio(AudioRoles.Communications, AudioRoles.Console), Realtek);
        Assert.Multiple(() =>
        {
            Assert.That(UnusedDevicePlanner.StillMatches(Find(original, Nic)!, Find(original, Nic)), Is.True);
            Assert.That(UnusedDevicePlanner.StillMatches(Find(original, Nic)!, Find(refreshed, Nic)), Is.False);
            Assert.That(UnusedDevicePlanner.StillMatches(Find(original, GpuFunction)!, Find(refreshed, GpuFunction)), Is.False);
        });
    }

    [Test]
    public void WhatStorageInputNetworkAndTheChosenAudioDependOnIsNeverOffered()
    {
        // KDNIC has a Common rule, so it would be recommended if nothing depended on it.
        var kd = D(@"ROOT\KDNIC\0000", "Microsoft Kernel Debug Network Adapter", "Net");
        Assert.That(Find(UnusedDevicePlanner.Plan([kd], Context(), DevicePreset.Gaming, null, Realtek), kd.Id)?.Decision, Is.EqualTo(PlanDecision.Recommended));
        var scenarios = new (string Case, List<PnpDeviceInfo> Devices, DeviceService.UsageContext Context, AudioState? Audio)[]
        {
            ("disk", [kd, D(@"SCSI\DISK\1", "Disk", "DiskDrive", kd.Id)], Context(), null),
            ("keyboard", [kd, D(@"HID\KBD\1", "Keyboard", "Keyboard", kd.Id)], Context(), null),
            ("network", [kd], Context() with { Nics = [new DeviceService.NicLink(kd.Id, "NIC", true, false, 1)] }, null),
            ("endpoint", [kd, Endpoint(RealtekOut, kd.Id)], Context(), Audio(AudioRoles.None, AudioRoles.Console))
        };
        foreach (var scenario in scenarios)
            Assert.That(Find(UnusedDevicePlanner.Plan(scenario.Devices, scenario.Context, DevicePreset.Gaming, scenario.Audio, Realtek), kd.Id),
                Has.Property("Decision").EqualTo(PlanDecision.Excluded).And.Property("ReasonKey").EqualTo("Devices:PlanExcludedProtected"), scenario.Case);
    }

    [Test]
    public void DevicesNotInAWorkingStateAreExcluded()
    {
        foreach (var kd in new[]
        {
            D(@"ROOT\KDNIC\0000", "Microsoft Kernel Debug Network Adapter", "Net", problem: 22),
            D(@"ROOT\KDNIC\0000", "Microsoft Kernel Debug Network Adapter", "Net", problem: 10),
            D(@"ROOT\KDNIC\0000", "Microsoft Kernel Debug Network Adapter", "Net", present: false)
        })
            Assert.That(UnusedDevicePlanner.Plan([kd], Context(), DevicePreset.Gaming, null, Realtek).Single(),
                Has.Property("Decision").EqualTo(PlanDecision.Excluded).And.Property("ReasonKey").EqualTo("Devices:PlanExcludedState"));
    }

    [Test]
    public void ABoundCardAndARemoteSessionNeedReview()
    {
        var bound = Context(Nic) with { BoundNics = new HashSet<string> { Nic } };
        Assert.That(Find(UnusedDevicePlanner.Plan(Pc(), bound, DevicePreset.Gaming, null, Realtek), Nic),
            Has.Property("Decision").EqualTo(PlanDecision.Review).And.Property("CautionKey").EqualTo("Devices:CautionNicBound"));
        var rdp = D(@"ROOT\RDPBUS\0000", "Remote Desktop Device Redirector Bus");
        Assert.That(Find(UnusedDevicePlanner.Plan([rdp], Context(), DevicePreset.Standard, null, Realtek), rdp.Id)?.Decision, Is.EqualTo(PlanDecision.Recommended));
        Assert.That(Find(UnusedDevicePlanner.Plan([rdp], Context() with { LocalSession = false }, DevicePreset.Standard, null, Realtek), rdp.Id),
            Has.Property("Decision").EqualTo(PlanDecision.Review).And.Property("CautionKey").EqualTo("Devices:CautionRemoteSession"));
    }

    private static List<PnpDeviceInfo> Headset() =>
    [
        D(@"USB\VID_046D&PID_0A87\5&1", "USB Composite Device", "USB"),
        D(@"USB\VID_046D&PID_0A87&MI_00\6&1", "Headset", "MEDIA", @"USB\VID_046D&PID_0A87\5&1"),
        Endpoint("{h-out}", @"USB\VID_046D&PID_0A87&MI_00\6&1"),
        Endpoint("{h-mic}", @"USB\VID_046D&PID_0A87&MI_00\6&1"),
        D(@"USB\VID_1&PID_2\7&1", "Second headset", "USB"),
        Endpoint("{h2-out}", @"USB\VID_1&PID_2\7&1"),
        ..Pc()
    ];

    [Test]
    public void TheSuggestionIsTheHeadsetAndItsMicrophone()
    {
        var devices = Headset();
        var one = new AudioState([new("{h-out}", "Headset", false, 5, AudioRoles.None), new(RealtekOut, "Speakers", false, 1, AudioRoles.Console),
            new("{h-mic}", "Headset mic", true, 5, AudioRoles.None), new(RealtekMic, "Mic", true, 4, AudioRoles.Console)]);
        Assert.That(UnusedDevicePlanner.Suggest(one, devices), Is.EqualTo(new AudioChoice("{h-out}", "{h-mic}", false)));
        var two = new AudioState([new("{h-out}", "Headset", false, 5, AudioRoles.None), new("{h2-out}", "Headset 2", false, 3, AudioRoles.None),
            new(RealtekOut, "Speakers", false, 1, AudioRoles.Console), new(RealtekMic, "Mic", true, 4, AudioRoles.Console)]);
        Assert.That(UnusedDevicePlanner.Suggest(two, devices).OutputId, Is.Null, "two headsets and neither is the default: the user chooses");
        var none = Audio(AudioRoles.None, AudioRoles.Console);
        Assert.That(UnusedDevicePlanner.Suggest(none, devices), Is.EqualTo(new AudioChoice(RealtekOut, RealtekMic, false)));
    }

    [Test]
    public void TheBusLabelNamesWhereTheEndpointSits()
    {
        var devices = Headset();
        Assert.Multiple(() =>
        {
            Assert.That(UnusedDevicePlanner.BusLabel("{h-out}", devices), Is.EqualTo("USB"));
            Assert.That(UnusedDevicePlanner.BusLabel(GpuOut, devices), Is.EqualTo("HDMI/DP"));
            Assert.That(UnusedDevicePlanner.BusLabel(RealtekOut, devices), Is.EqualTo(L.Get("Devices:BusIntegrated")));
        });
    }

    // Seen on an HP EliteBook (Core Ultra 200V): the audio hangs below Intel Smart Sound, not HDAUDIO.
    [TestCase(@"INTELAUDIO\FUNC_01&VEN_10EC&DEV_0245\1", "Integrated")]
    [TestCase(@"INTELAUDIO\FUNC_01&VEN_8086&DEV_2820\1", "HDMI/DP")]
    [TestCase(@"INTELAUDIO\CTLR_DEV_A828&LINKTYPE_02&DEVTYPE_00&VEN_8086&DEV_AE20\1", "Integrated")]
    [TestCase(@"INTELAUDIO\CTLR_DEV_A828&LINKTYPE_03&DEVTYPE_00&VEN_8086&DEV_AE30\1", "Bluetooth")]
    [TestCase(@"INTELAUDIO\CTLR_DEV_A828&LINKTYPE_06&DEVTYPE_06&VEN_8086&DEV_AE50\1", "USB")]
    [TestCase(@"INTELAUDIO\CTLR_DEV_A828&LINKTYPE_09&DEVTYPE_00&VEN_8086\1", "")]
    public void TheBusLabelReadsIntelSmartSound(string function, string expected)
    {
        const string dsp = @"INTELAUDIO\DSP_CTLR_DEV_A828&VEN_8086&DEV_0222\1", bus = @"PCI\VEN_8086&DEV_A828\1";
        PnpDeviceInfo[] devices = [D(bus, "Bus"), D(dsp, "OED", parent: bus), D(function, "Audio", "MEDIA", dsp), Endpoint("{sst}", function)];
        Assert.That(UnusedDevicePlanner.BusLabel("{sst}", devices), Is.EqualTo(expected == "Integrated" ? L.Get("Devices:BusIntegrated") : expected));
    }

    // Windows keeps old adapters ("Wi-Fi 2") with the PnP id of the card that is really there.
    [Test]
    public void AnAbsentCopyOfAnAdapterDoesNotMakeTheCardDisconnected()
    {
        var context = DeviceService.ParseUsageContext("""
            {"RemoteDesktopOff":true,"DialUpEntries":0,"Nics":[
              {"Id":"PCI\\WIFI","Name":"Wi-Fi","Connected":false,"Wireless":true,"Speed":0},
              {"Id":"pci\\wifi","Name":"Wi-Fi","Connected":true,"Wireless":true,"Speed":432000000},
              {"Id":"PCI\\WIFI","Name":"Wi-Fi","Connected":false,"Wireless":true,"Speed":0},
              {"Id":"PCI\\MODEM","Name":"5G","Connected":false,"Speed":0},
              {"Id":"PCI\\MODEM","Name":"5G","Connected":false,"Speed":0,"Bound":true}]}
            """);
        Assert.Multiple(() =>
        {
            Assert.That(context.DisconnectedNics, Is.EquivalentTo(new[] { @"PCI\MODEM" }));
            Assert.That(context.Nics, Has.Count.EqualTo(2));
            Assert.That(context.BoundNics, Is.EquivalentTo(new[] { @"PCI\MODEM" }), "a bridge on any copy still protects the card");
            Assert.That(context.BestNic?.Speed, Is.EqualTo(432000000));
            Assert.That(DeviceService.UnusedReason(D(@"PCI\WIFI", "Wi-Fi", "Net"), context), Is.Null);
        });
    }

    // Windows uses the modem only when nothing else is there, whatever speed it reports.
    [Test]
    public void AConnectedModemIsNotPreferredToWiFi()
    {
        var context = DeviceService.ParseUsageContext("""
            {"RemoteDesktopOff":true,"DialUpEntries":0,"Nics":[
              {"Id":"PCI\\MODEM","Name":"5G","Connected":true,"Cellular":true,"Speed":2000000000},
              {"Id":"PCI\\WIFI","Name":"Wi-Fi","Connected":true,"Wireless":true,"Speed":432000000}]}
            """);
        Assert.Multiple(() =>
        {
            Assert.That(context.BestNic?.Id, Is.EqualTo(@"PCI\WIFI"));
            Assert.That(DeviceService.UnusedReason(D(@"PCI\WIFI", "Wi-Fi", "Net"), context), Is.Null);
        });
    }

    [Test]
    public void WirelessCardsAndModemsGetTheirOwnCaution()
    {
        var context = DeviceService.ParseUsageContext("""
            {"RemoteDesktopOff":true,"DialUpEntries":0,"Nics":[
              {"Id":"PCI\\ETH","Name":"Ethernet","Connected":true,"Speed":1000000000},
              {"Id":"PCI\\WIFI","Name":"Wi-Fi","Connected":false,"Wireless":true,"Speed":0},
              {"Id":"PCI\\MODEM","Name":"5G","Connected":false,"Cellular":true,"Speed":0}]}
            """);
        PnpDeviceInfo[] devices = [D(@"PCI\WIFI", "Wi-Fi", "Net"), D(@"PCI\MODEM", "5G", "Net")];
        var plan = UnusedDevicePlanner.Plan(devices, context, DevicePreset.Gaming, null, Realtek);
        Assert.Multiple(() =>
        {
            Assert.That(Find(plan, @"PCI\WIFI"), Has.Property("Decision").EqualTo(PlanDecision.Recommended).And.Property("CautionKey").EqualTo("Devices:CautionWireless"));
            // A modem is the way online when Wi-Fi is missing: the user decides.
            Assert.That(Find(plan, @"PCI\MODEM"), Has.Property("Decision").EqualTo(PlanDecision.Review).And.Property("CautionKey").EqualTo("Devices:CautionWireless"));
        });
    }

    private static readonly (string Id, string Name)[] Requested = [("A", "Alpha"), ("B", "Beta"), ("C", "Gamma"), ("D", "Delta"), ("E", "Epsilon")];

    [Test]
    public void OperationOutputBecomesOneOutcomePerRequestedDevice()
    {
        var outcomes = DeviceService.ParseOperation("OK||A\nOK|restart|B\nSKIP|changed|C\nFAIL|bad - thing|D\n", Requested);
        Assert.That(outcomes.Select(outcome => outcome.Status), Is.EqualTo(new[]
        {
            OutcomeStatus.Changed, OutcomeStatus.RestartPending, OutcomeStatus.Skipped, OutcomeStatus.Failed, OutcomeStatus.Interrupted
        }));
        Assert.That(outcomes[2].Detail, Is.EqualTo("changed"));
        Assert.That(outcomes[3].Detail, Is.EqualTo("bad - thing"));
        Assert.That(DeviceService.ParseOperation("PENDING|absent|A\n", Requested.Take(1).ToArray()).Single(), Has.Property("Status").EqualTo(OutcomeStatus.Pending).And.Property("Detail").EqualTo("absent"));
    }

    [Test]
    public void NoWorkerOutputThrowsAndNothingToUndoIsEmpty()
    {
        Assert.That(DeviceService.ParseOperation("NONE", Requested), Is.Empty);
        Assert.Throws<InvalidOperationException>(() => DeviceService.ParseOperation("", Requested));
        Assert.Throws<InvalidOperationException>(() => DeviceService.ParseOperation("The operation was canceled by the user.", Requested));
    }

    [Test]
    public void VirtualAdaptersLegacyPortsAndAnUnpairedBluetoothRadioAreOnlyForReview()
    {
        const string HyperV = @"ROOT\VMS_MP\0000", Com = @"ACPI\PNP0501\0", Radio = @"USB\VID_8087&PID_0032\5";
        List<PnpDeviceInfo> devices =
        [
            .. Pc(),
            D(HyperV, "Hyper-V Virtual Ethernet Adapter", "Net"),
            D(@"ROOT\VMWARE\0000", "VMware Virtual Ethernet Adapter", "Net", service: "VMnetAdapter"),
            D(@"ROOT\NET\0000", "VirtualBox Host-Only Ethernet Adapter", "Net", service: "VBoxNetAdp6"),
            D(@"{5D624F94}\VWIFIMP_WFD\1", "Microsoft Wi-Fi Direct Virtual Adapter", "Net"),
            D(Com, "Communications Port (COM1)", "Ports"),
            D(@"FTDIBUS\VID_0403\1", "USB Serial Port (COM3)", "Ports"),
            D(Radio, "Bluetooth adapter", "Bluetooth", service: "BTHUSB")
        ];
        var plan = UnusedDevicePlanner.Plan(devices, Context(), DevicePreset.Gaming, null, Realtek);
        Assert.Multiple(() =>
        {
            Assert.That(plan.Select(item => item.Device.Id), Is.EquivalentTo(new[] { HyperV, @"ROOT\VMWARE\0000", @"ROOT\NET\0000", @"{5D624F94}\VWIFIMP_WFD\1", Com, Radio }));
            Assert.That(plan.Select(item => item.Decision), Is.All.EqualTo(PlanDecision.Review));
            Assert.That(plan.Select(item => item.ReasonKey).Where(DeviceService.TickedByDefault), Is.Empty);
            Assert.That(Find(plan, Radio)?.CautionKey, Is.EqualTo("Devices:CautionBluetooth"));
        });

        var bound = UnusedDevicePlanner.Plan(devices, Context() with { BoundNics = new HashSet<string> { Nic } }, DevicePreset.Gaming, null, Realtek);
        var offline = UnusedDevicePlanner.Plan(devices, Context() with { AnyNicConnected = false }, DevicePreset.Gaming, null, Realtek);
        var paired = UnusedDevicePlanner.Plan([.. devices, D(@"BTHLE\DEV_001122334455\7", "Pad", "Bluetooth", present: false)], Context(), DevicePreset.Gaming, null, Realtek);
        var serialMouse = UnusedDevicePlanner.Plan([.. devices, D(@"SERENUM\MOUSE\1", "Mouse", "Mouse", Com)], Context(), DevicePreset.Gaming, null, Realtek);
        Assert.Multiple(() =>
        {
            Assert.That(Find(bound, HyperV), Is.Null, "the host is online through it");
            Assert.That(offline.Where(item => item.Device.Class == "Net"), Is.Empty);
            Assert.That(Find(paired, Radio), Is.Null);
            Assert.That(Find(serialMouse, Com)?.Decision, Is.EqualTo(PlanDecision.Excluded));
        });
    }

    [Test]
    public void ThePlanReportCarriesNoNamesSerialsOrAddresses()
    {
        var headset = D(@"BTHENUM\DEV_001122334455\8&SERIAL", "Mario's headset", "Bluetooth", @"PCI\ROOT");
        var json = UnusedPlanReport.Build([.. Pc(), headset, Endpoint("{bt}", headset.Id)], Context(Nic), DevicePreset.Gaming,
            new([.. Audio(AudioRoles.None, AudioRoles.Console).Endpoints, new AudioDevice("{bt}", "Mario's headset", false, 5, AudioRoles.None)]),
            Realtek, "1.0", "10.0");
        Assert.Multiple(() =>
        {
            Assert.That(json, Does.Not.Contain("Mario").And.Not.Contain("001122334455").And.Not.Contain("SERIAL")
                .And.Not.Contain("Speakers").And.Not.Contain("Realtek").And.Not.Contain("{rt-out}"));
            Assert.That(json, Does.Contain("VEN_8086&DEV_125C").And.Contain("\"BTHENUM\"").And.Contain("Devices:UnusedNic"));
            Assert.That(UnusedPlanReport.HardwareId(@"USB\VID_046D&PID_0A87\SN123"), Is.EqualTo(@"USB\VID_046D&PID_0A87"));
        });
    }

    [Test]
    public void TheRestartCheckRunsOnlyAfterANewBoot()
    {
        var boot = new DateTimeOffset(2026, 12, 19, 8, 0, 0, TimeSpan.Zero);
        DeviceService.OperationRecord Record(string kind) => new()
        {
            Kind = kind, BootTimeUtc = boot,
            Items = [new("A", "Alpha", nameof(OutcomeStatus.RestartPending), ""), new("B", "Beta", nameof(OutcomeStatus.Changed), "")]
        };
        // Beta was disabled at once but came back at boot (a root device Windows recreates, as KDNIC in the VM): reported too.
        string[] Held = ["A", "B"];
        var inventory = new[] { D("A", "Alpha", "Net", problem: 22), D("B", "Beta", "Net") };
        Assert.That(DeviceService.VerifyAfterRestart(Record("disable"), inventory, boot.AddSeconds(90), Held), Is.Empty, "same boot");
        Assert.That(DeviceService.VerifyAfterRestart(Record("disable"), inventory, boot.AddHours(5), Held), Is.EqualTo(new[] { ("Alpha", true), ("Beta", false) }));
        Assert.That(DeviceService.VerifyAfterRestart(Record("disable"), [D("A", "Alpha", "Net")], boot.AddHours(5), Held), Is.EqualTo(new[] { ("Alpha", false), ("Beta", true) }));
        Assert.That(DeviceService.VerifyAfterRestart(Record("undo"), [D("A", "Alpha", "Net"), D("B", "Beta", "Net")], boot.AddHours(5), Held), Is.EqualTo(new[] { ("Alpha", true), ("Beta", true) }));
        Assert.That(DeviceService.VerifyAfterRestart(Record("undo"), inventory, boot.AddHours(5), Held), Is.EqualTo(new[] { ("Alpha", false), ("Beta", true) }));
        var done = Record("disable");
        done.Verified = true;
        Assert.That(DeviceService.VerifyAfterRestart(done, inventory, boot.AddHours(5), Held), Is.Empty);
        // "Re-enable all" before the restart took Beta out of LastOperation: it is not reported.
        Assert.That(DeviceService.VerifyAfterRestart(Record("disable"), inventory, boot.AddHours(5), ["A"]), Is.EqualTo(new[] { ("Alpha", true) }));
    }

    [Test]
    public void TheUndoAndEnableScriptsTouchBothJournals()
    {
        var enable = DeviceService.BuildToggleScript(["A"], enable: true);
        Assert.That(enable, Does.Contain("$last.DeleteValue('A', $false)").And.Contain("$journal.DeleteValue('A', $false)"));
        Assert.That(DeviceService.BuildToggleScript(["A"], enable: false), Does.Not.Contain("$last"));
        var disable = DeviceService.BuildDisableManyScript([(@"USB\it's", "Net", "parent", "service"), (@"USB\IT's", "Net", "", "")], "op");
        Assert.That(disable, Does.Contain(@"'USB\it''s' = @{ Class = 'Net'; Parent = 'parent'; Service = 'service' }")
            .And.Contain("DEVPKEY_Device_ProblemCode").And.Contain("DEVPKEY_Device_Parent").And.Contain("DEVPKEY_Device_Service")
            .And.Contain("DEVPKEY_Device_ConfigFlags"));
        Assert.That(disable.IndexOf("return \"SKIP|changed|$id\"", StringComparison.Ordinal),
            Is.LessThan(disable.IndexOf("DeleteSubKeyTree('LastOperation'", StringComparison.Ordinal)), "skipped candidates must leave the previous undo intact");
        Assert.That(disable.Split("'USB").Length, Is.EqualTo(2), "one entry per instance id");
    }
}
