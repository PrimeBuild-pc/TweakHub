using System.Text.Json;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class UsbTopologyTests
{
    private const string Controller = @"PCI\VEN_8086&DEV_7AE0\test";
    private const string Root = @"USB\ROOT_HUB30\test";
    private const string Hub = @"USB\VID_0001&PID_0001\usb2";
    private const string Storage = @"USB\VID_0002&PID_0001\private-instance";
    private const string Camera = @"USB\VID_0003&PID_0001\camera";

    private static PnpDeviceInfo Device(string id, string parent, string service, int port, string name = "Test USB",
        string cls = "USB", bool present = true, int problem = 0) =>
        new(id, name, cls, "OK", present, problem, parent, service, "") { Address = port };

    // The 12900K export has one root with two same-service hubs and two same-name composites.
    [Test]
    public void GroupsThe12900KShapeByParentAndPortAndExcludesInterfacesAndGhosts()
    {
        const string secondController = @"PCI\VEN_8086&DEV_7AE0\second";
        const string secondRoot = @"USB\ROOT_HUB30\second";
        const string otherHub = @"USB\VID_0001&PID_0001\usb3";
        const string composite = @"USB\VID_0004&PID_0001\first";
        const string otherComposite = @"USB\VID_0004&PID_0001\second";
        var nodes = new[]
        {
            Device(Controller, "", "USBXHCI", -1), Device(secondController, "", "USBXHCI", -1),
            Device(Root, Controller, "USBHUB3", 0), Device(secondRoot, secondController, "USBHUB3", 0),
            Device(Hub, Root, "USBHUB3", 6), Device(otherHub, Root, "USBHUB3", 25),
            Device(composite, Root, "usbccgp", 2, "USB Composite Device"),
            Device(otherComposite, Root, "usbccgp", 4, "USB Composite Device"),
            Device(@"USB\VID_0004&PID_0001&MI_00\interface", composite, "HidUsb", -1),
            Device(@"USB\VID_0004&PID_0001\ghost", Root, "usbccgp", 7, present: false, problem: 45),
            Device(@"USB\VID_0005&PID_0001\bluetooth", Root, "BTHUSB", 13, cls: "Bluetooth"),
            Device(Storage, Root, "USBSTOR", 22),
        };
        var topology = UsbTopology.Build(nodes, [(Root, 7, 0), (Root, 4, 0), (secondRoot, 2, 0)], []);
        var ports = topology.Roots.Single(r => r.Key == Controller).Children.Single().Children.ToDictionary(n => n.Port!.Value);

        Assert.Multiple(() =>
        {
            Assert.That(topology.Controllers, Is.EqualTo(2));
            Assert.That(ports.Where(p => p.Value.Children.Count > 0).Select(p => p.Key), Is.EquivalentTo(new[] { 2, 4, 6, 13, 22, 25 }));
            Assert.That(ports[6].Children.Single().Key, Is.EqualTo(Hub));
            Assert.That(ports[25].Children.Single().Key, Is.EqualTo(otherHub));
            Assert.That(ports[2].Children.Single().Children, Is.Empty);
            Assert.That(ports[4].Children.Single().Label, Is.EqualTo(ports[2].Children.Single().Label));
            Assert.That(ports[4].ConnectionStatus, Is.EqualTo(-1));
            Assert.That(ports[7].ConnectionStatus, Is.Zero);
            Assert.That(topology.Roots.Single(r => r.Key == secondController).Children.Single().Children.Single().Children, Is.Empty);
        });
    }

    [Test]
    public void IdentifiesTheZ690ChipsetControllerWithoutAPciParentAndKeepsBothHubLevels()
    {
        const string direct = @"USB\VID_0004&PID_0001\mouse";
        const string nestedHub = @"USB\VID_0005&PID_0001\hub";
        var devices = new[]
        {
            Device(Controller, @"ACPI\PNP0A08\0", "USBXHCI", -1),
            Device(@"ACPI\PNP0A08\0", "", "pci", -1, cls: "System"),
            Device(Root, Controller, "USBHUB3", 0),
            Device(direct, Root, "HidUsb", 19, cls: "Mouse"),
            Device(Hub, Root, "USBHUB3", 25),
            Device(nestedHub, Hub, "USBHUB3", 4),
            Device(Storage, nestedHub, "HidUsb", 1),
        };
        var checks = LinkService.EvaluateUsb(devices, DeviceService.ById(devices),
            new Dictionary<(string, int), UsbPortSpeed>());
        var topology = UsbTopology.Build(devices, [new UsbPortState(Root, 10, 0) { UserConnectable = true }], checks);
        var rootHub = topology.Roots.Single().Children.Single();
        var downstream = rootHub.Children.Single(p => p.Port == 25).Children.Single().Children.Single().Children.Single();

        Assert.Multiple(() =>
        {
            Assert.That(topology.Roots.Single().ControllerAttachment, Is.EqualTo(LinkAttach.Chipset));
            Assert.That(checks.Select(c => c.Attach), Is.All.EqualTo(LinkAttach.Chipset));
            Assert.That(rootHub.Children.Single(p => p.Port == 19).Children.Single().Check?.Hubs, Is.Zero);
            Assert.That(downstream.Key, Is.EqualTo(nestedHub));
            Assert.That(downstream.Children.Single().Children.Single().Check?.Hubs, Is.EqualTo(2));
            Assert.That(topology.Recommended?.Port, Is.EqualTo(10));
            Assert.That(topology.Export(), Does.Contain("PCI controller ID").And.Not.Contain("VEN_"));
        });
    }

    [Test]
    public void KeepsControllerWithoutARootHubAndMarksItsAttachmentAsInferred()
    {
        const string bridge = @"PCI\VEN_8086&DEV_7AB4\bridge";
        const string controller = @"PCI\VEN_1B21&DEV_2142\test";
        var nodes = new[] { Device(controller, bridge, "USBXHCI", -1), Device(bridge, "", "pci", -1, cls: "System") };
        var topology = UsbTopology.Build(nodes, [], []);

        Assert.That(topology.Roots.Single().ControllerAttachment, Is.EqualTo(LinkAttach.Chipset));
        Assert.That(topology.Roots.Single().Children, Is.Empty);
        Assert.That(topology.Export(), Does.Contain("PnP PCI ancestor inference").And.Not.Contain("VEN_"));
        Assert.That(UsbTopology.Build([nodes[0]], [], []).Roots.Single().ControllerAttachment, Is.EqualTo(LinkAttach.Unknown));
        Assert.That(UsbTopology.Build([], [], []).Roots, Is.Empty);
    }

    [Test]
    public void KeepsPartialPathsAndExportsObservationsWithoutIdentifiers()
    {
        var orphan = Device(Camera, "missing-parent", "usbvideo", -1, "Private camera", "Camera");
        var nodes = new[] { Device(Controller, "", "USBXHCI", -1), Device(Root, Controller, "USBHUB3", 0),
            Device(Storage, Root, "USBSTOR", 1, "Private storage"), orphan };
        var check = new UsbCheck(nodes[2], "Private descriptor", UsbKind.Storage, nodes[0], LinkAttach.Unknown,
            new UsbPortSpeed(2, true, false), 0, LinkStatus.Bad, "UsbSlowPort", []);
        var topology = UsbTopology.Build(nodes, [(Root, 1, 1), (Root, 2, -1)], [check]);
        var export = topology.Export();
        using var document = JsonDocument.Parse(export);
        var roots = document.RootElement.GetProperty("roots");
        var ports = roots[0].GetProperty("children")[0].GetProperty("children");
        var storage = ports[0].GetProperty("children")[0];

        Assert.Multiple(() =>
        {
            Assert.That(topology.Roots.Single(r => r.Kind == "unknownParent").Children.Single().Key, Is.EqualTo(Camera));
            Assert.That(storage.GetProperty("speedClass").GetInt32(), Is.EqualTo(2));
            Assert.That(storage.GetProperty("finding").GetString(), Is.EqualTo("UsbSlowPort"));
            Assert.That(storage.GetProperty("evidence").GetString(), Is.EqualTo("USB hub IOCTL"));
            Assert.That(ports[1].GetProperty("confidence").GetString(), Is.EqualTo("unknown"));
            Assert.That(ports[1].GetProperty("connectionStatus").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(document.RootElement.GetProperty("capturedUtc").GetDateTimeOffset(), Is.EqualTo(topology.Captured));
            Assert.That(export, Does.Not.Contain("private").IgnoreCase);
            Assert.That(export, Does.Not.Contain("VEN_").And.Not.Contain("VID_"));
        });
    }

    [Test]
    public void IdentifiesOnlyOneNewlyOccupiedLogicalPort()
    {
        var controller = Device(Controller, "", "USBXHCI", -1);
        var root = Device(Root, Controller, "USBHUB3", 0);
        var before = UsbTopology.Build([controller, root], [(Root, 1, 0), (Root, 2, 0)], []);
        var after = UsbTopology.Build([controller, root, Device(Storage, Root, "USBSTOR", 1)],
            [(Root, 1, 1), (Root, 2, 0)], []);
        var ambiguous = UsbTopology.Build([controller, root], [(Root, 1, 1), (Root, 2, 1)], []);
        var failed = UsbTopology.Build([controller, root], [(Root, 1, 2), (Root, 2, 0)], []);
        var inProgress = UsbTopology.Build([controller, root], [(Root, 1, 9), (Root, 2, 10)], []);

        Assert.Multiple(() =>
        {
            Assert.That(after.DetectConnector(before)?.Port, Is.EqualTo(1));
            Assert.That(after.DetectConnector(after), Is.Null);
            Assert.That(ambiguous.DetectConnector(before), Is.Null);
            Assert.That(failed.DetectConnector(before), Is.Null);
            Assert.That(failed.PhysicalPortCandidates().First().HasError, Is.True);
            Assert.That(inProgress.PhysicalPortCandidates().Any(port => port.HasError), Is.False);
        });
    }

    [Test]
    public void RecomputesSharedUplinkFindingAfterMovingStorageToTheRoot()
    {
        var nodes = new[] { Device(Controller, "", "USBXHCI", -1), Device(Root, Controller, "USBHUB3", 0),
            Device(Hub, Root, "USBHUB3", 6), Device(Storage, Hub, "USBSTOR", 1),
            Device(Camera, Hub, "usbvideo", 2, cls: "Camera") };
        UsbTopology Scan() => UsbTopology.Build(nodes, [], LinkService.EvaluateUsb(nodes, DeviceService.ById(nodes),
            new Dictionary<(string, int), UsbPortSpeed>()));
        var shared = Scan().Export();
        nodes[3] = nodes[3] with { Parent = Root, Address = 7 };
        var separated = Scan().Export();

        Assert.That(shared, Does.Contain("UsbSharedHub").And.Contain("PnP parent and device roles").And.Contain("inferred"));
        Assert.That(separated, Does.Not.Contain("UsbSharedHub"));
    }

    private static byte[] ConnectorBuffer(int flags, int companion, string link)
    {
        var name = System.Text.Encoding.Unicode.GetBytes(link + "\0");
        var data = new byte[16 + name.Length];
        BitConverter.GetBytes(3).CopyTo(data, 0);
        BitConverter.GetBytes(data.Length).CopyTo(data, 4);
        BitConverter.GetBytes(flags).CopyTo(data, 8);
        BitConverter.GetBytes((ushort)companion).CopyTo(data, 14);
        name.CopyTo(data, 16);
        return data;
    }

    [Test]
    public void ParsesConnectorPropertiesAndRejectsTruncatedBuffers()
    {
        var data = ConnectorBuffer(9, 17, @"USB#ROOT_HUB30#4&1a2b&0&0#{f18a0e88-c30c-11d0-8815-00a0c906bed8}");
        var parsed = UsbSpeedService.ConnectorProperties(data, data.Length);
        var internalPort = UsbSpeedService.ConnectorProperties(ConnectorBuffer(0, 0, ""), 18);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.EqualTo((true, true, 17, @"USB\ROOT_HUB30\4&1a2b&0&0")));
            Assert.That(internalPort, Is.EqualTo((false, false, 0, (string?)null)));
            Assert.That(UsbSpeedService.ConnectorProperties(data, 15), Is.Null);
            Assert.That(UsbSpeedService.ConnectorProperties(data, data.Length + 1), Is.Null);
            // A name cut in the middle of a character, or an ActualLength larger than what came back, still parses safely.
            Assert.That(UsbSpeedService.ConnectorProperties(data, 33)?.CompanionPort, Is.EqualTo(17));
            Assert.That(UsbSpeedService.ConnectorProperties(ConnectorBuffer(1, 2, "garbage"), 32)?.CompanionHub, Is.Null);
            Assert.That(UsbSpeedService.HubInstanceId(@"\\?\USB#VID_0001&PID_0002#5&1#{f18a0e88-c30c-11d0-8815-00a0c906bed8}"),
                Is.EqualTo(@"USB\VID_0001&PID_0002\5&1"));
        });
    }

    [Test]
    public void MergesUsb2AndUsb3HalvesIntoOneConnector()
    {
        const string mouse = @"USB\VID_0006&PID_0001\mouse";
        var nodes = new[] { Device(Controller, "", "USBXHCI", -1), Device(Root, Controller, "USBHUB3", 0), Device(mouse, Root, "HidUsb", 1) };
        UsbPortState[] states =
        [
            new(Root, 1, 1) { CompanionHub = Root, CompanionPort = 17, SuperSpeed = false, UserConnectable = true },
            new(Root, 17, 0) { CompanionHub = Root, CompanionPort = 1, SuperSpeed = true, UserConnectable = true },
            new(Root, 2, 0) { CompanionHub = Root, CompanionPort = 18, SuperSpeed = false, UserConnectable = true },
            new(Root, 18, 0) { CompanionHub = Root, CompanionPort = 2, SuperSpeed = true, UserConnectable = true },
            new(Root, 3, 0) { UserConnectable = false },
        ];
        var empty = UsbTopology.Build(nodes[..2], states.Select(s => s with { Status = 0 }), []);
        var topology = UsbTopology.Build(nodes, states, []);
        var ports = topology.PhysicalPortCandidates().ToList();
        var used = ports.Single(p => p.Port == 17);

        Assert.Multiple(() =>
        {
            Assert.That(ports.Select(p => p.Port), Is.EquivalentTo(new[] { 17, 18, 3 }));
            Assert.That(used.CompanionPort, Is.EqualTo(1));
            Assert.That(used.CompanionKey, Is.EqualTo(Root + ":1"));
            Assert.That(used.Children.Single().Key, Is.EqualTo(mouse));
            Assert.That(used.ConnectionStatus, Is.EqualTo(1));
            Assert.That(ports.Single(p => p.Port == 3).UserConnectable, Is.False);
            Assert.That(topology.DetectConnector(empty), Is.SameAs(used));
            Assert.That(topology.Export(), Does.Contain("\"companionPort\": 1").And.Contain("\"schema\": 2"));
        });
    }

    [Test]
    public void MergesExternalHubHalvesThatSitOnTwoHubDevices()
    {
        const string hub3 = @"USB\VID_0001&PID_0003\superspeed";
        const string keyboard = @"USB\VID_0007&PID_0001\keyboard";
        var nodes = new[] { Device(Controller, "", "USBXHCI", -1), Device(Root, Controller, "USBHUB3", 0),
            Device(Hub, Root, "USBHUB3", 1), Device(hub3, Root, "USBHUB3", 17), Device(keyboard, Hub, "HidUsb", 2) };
        UsbPortState[] states =
        [
            new(Root, 1, 1) { CompanionHub = Root, CompanionPort = 17 }, new(Root, 17, 1) { CompanionHub = Root, CompanionPort = 1, SuperSpeed = true },
            new(Hub, 1, 0) { CompanionHub = hub3, CompanionPort = 1 }, new(Hub, 2, 1) { CompanionHub = hub3, CompanionPort = 2 },
            new(hub3, 1, 0) { CompanionHub = Hub, CompanionPort = 1, SuperSpeed = true }, new(hub3, 2, 0) { CompanionHub = Hub, CompanionPort = 2, SuperSpeed = true },
        ];
        var root = UsbTopology.Build(nodes, states, []).Roots.Single().Children.Single();
        var connector = root.Children.Single();

        Assert.Multiple(() =>
        {
            Assert.That(connector.Port, Is.EqualTo(17));
            Assert.That(connector.Children.Select(c => c.Key), Is.EqualTo(new[] { hub3 }));
            var hubPort = connector.Children.Single().Children.Single(p => p.Port == 2);
            Assert.That(hubPort.Children.Single().Key, Is.EqualTo(keyboard));
            Assert.That(hubPort.ConnectionStatus, Is.EqualTo(1));
        });
    }

    [Test]
    public void ReadsDeclaredPanelAndLetsInternalPortsWin()
    {
        static byte[] Pld(int panel, bool visible) { var pld = new byte[20]; pld[8] = (byte)((visible ? 1 : 0) | panel << 3); return pld; }
        const string bluetooth = @"USB\VID_0005&PID_0001\bluetooth";
        var nodes = new[] { Device(Controller, "", "USBXHCI", -1), Device(Root, Controller, "USBHUB3", 0),
            Device(Storage, Root, "USBSTOR", 1), Device(bluetooth, Root, "BTHUSB", 4, cls: "Bluetooth") };
        var topology = UsbTopology.Build(nodes, [new(Root, 1, 1) { UserConnectable = true }, new(Root, 4, 1) { UserConnectable = false }], [],
            new Dictionary<string, string> { [Storage] = "Back", [bluetooth] = "Front" });
        var ports = topology.PhysicalPortCandidates().ToDictionary(p => p.Port!.Value);

        Assert.Multiple(() =>
        {
            Assert.That(UsbSpeedService.Panel(Pld(5, true), 20), Is.EqualTo("Back"));
            Assert.That(UsbSpeedService.Panel(Pld(4, true), 16), Is.EqualTo("Front"));
            Assert.That(UsbSpeedService.Panel(Pld(6, true), 20), Is.Null);
            Assert.That(UsbSpeedService.Panel(Pld(5, false), 20), Is.Null);
            Assert.That(UsbSpeedService.Panel(Pld(5, true), 15), Is.Null);
            Assert.That(UsbSpeedService.Panel(Pld(5, true), 21), Is.Null);
            Assert.That(ports[1].Location, Is.EqualTo("Back"));
            Assert.That(ports[4].Location, Is.EqualTo("Internal"));
            Assert.That(topology.Export(), Does.Contain("\"location\": \"Back\""));
        });
    }

    private static byte[] ConnectionInfo(int speed, params (int Address, int Attributes, int Interval)[] pipes)
    {
        var info = new byte[512];
        info[23] = (byte)speed;
        BitConverter.GetBytes(pipes.Length).CopyTo(info, 27);
        for (var i = 0; i < pipes.Length; i++)
        {
            var at = 35 + i * 11;
            (info[at], info[at + 1], info[at + 2], info[at + 3], info[at + 6]) = (7, 5, (byte)pipes[i].Address, (byte)pipes[i].Attributes, (byte)pipes[i].Interval);
        }
        return info;
    }

    [Test]
    public void ReadsTheShortestDeclaredInterruptInInterval()
    {
        var highSpeedMouse = ConnectionInfo(2, (0x01, 3, 1), (0x82, 2, 0), (0x83, 3, 4), (0x81, 3, 1));
        Assert.Multiple(() =>
        {
            Assert.That(UsbSpeedService.PollingMicroseconds(highSpeedMouse, 512), Is.EqualTo(125));
            Assert.That(UsbSpeedService.PollingMicroseconds(ConnectionInfo(1, (0x81, 3, 1)), 512), Is.EqualTo(1000));
            Assert.That(UsbSpeedService.PollingMicroseconds(ConnectionInfo(3, (0x81, 3, 4)), 512), Is.EqualTo(1000));
            // OUT, bulk, bInterval 0 and an out-of-range high-speed bInterval declare nothing.
            Assert.That(UsbSpeedService.PollingMicroseconds(ConnectionInfo(2, (0x01, 3, 1), (0x81, 2, 1), (0x82, 3, 0), (0x83, 3, 17)), 512), Is.Null);
            Assert.That(UsbSpeedService.PollingMicroseconds(highSpeedMouse, 34), Is.Null);
            // Truncated: only the first pipe (an OUT endpoint) fits in what came back.
            Assert.That(UsbSpeedService.PollingMicroseconds(highSpeedMouse, 35 + 11 + 5), Is.Null);
            Assert.That(UsbSpeedService.PollingMicroseconds(highSpeedMouse, 513), Is.Null);
        });
    }

    [Test]
    public void ShowsDeclaredPollingOnlyForInputDevices()
    {
        const string mouse = @"USB\VID_0006&PID_0001\mouse";
        var nodes = new[] { Device(Controller, "", "USBXHCI", -1), Device(Root, Controller, "USBHUB3", 0),
            Device(mouse, Root, "HidUsb", 1), Device(Storage, Root, "USBSTOR", 2) };
        UsbCheck Check(int index, UsbKind kind) => new(nodes[index], "Test", kind, nodes[0], LinkAttach.Cpu, null, 0, LinkStatus.Ok, "", []);
        var topology = UsbTopology.Build(nodes, [new(Root, 1, 1) { PollingMicroseconds = 125 }, new(Root, 2, 1) { PollingMicroseconds = 125 }],
            [Check(2, UsbKind.Input), Check(3, UsbKind.Storage)]);
        var ports = topology.PhysicalPortCandidates().ToDictionary(p => p.Port!.Value);

        Assert.That(ports[1].Children.Single().DeclaredPollingMicroseconds, Is.EqualTo(125));
        Assert.That(ports[1].Children.Single().Details, Does.Contain("8000"));
        Assert.That(ports[2].Children.Single().DeclaredPollingMicroseconds, Is.Null);
    }

    [Test]
    public void ReadsMaxPowerFromTheConfigurationDescriptor()
    {
        static byte[] Response(byte length, byte type, byte maxPower) { var r = new byte[21]; (r[12], r[13], r[20]) = (length, type, maxPower); return r; }
        Assert.Multiple(() =>
        {
            Assert.That(UsbSpeedService.MaxPowerMilliamps(Response(9, 2, 150), 21, false), Is.EqualTo(300));
            Assert.That(UsbSpeedService.MaxPowerMilliamps(Response(9, 2, 112), 21, true), Is.EqualTo(896));
            Assert.That(UsbSpeedService.MaxPowerMilliamps(Response(9, 3, 150), 21, false), Is.Null);
            Assert.That(UsbSpeedService.MaxPowerMilliamps(Response(8, 2, 150), 21, false), Is.Null);
            Assert.That(UsbSpeedService.MaxPowerMilliamps(Response(9, 2, 150), 20, false), Is.Null);
            Assert.That(UsbSpeedService.MaxPowerMilliamps(Response(9, 2, 150), 22, false), Is.Null);
            Assert.That(UsbSpeedService.MaxPowerMilliamps([], 0, false), Is.Null);
        });
    }

    [Test]
    public void RecommendsOneFreeCpuPortAwayFromAudioVideo()
    {
        const string cpuController = @"PCI\VEN_1022&DEV_15B6\cpu";
        const string cpuRoot = @"USB\ROOT_HUB30\cpu";
        const string bridge = @"PCI\VEN_8086&DEV_7AB4\bridge";
        var nodes = new List<PnpDeviceInfo> { Device(bridge, "", "pci", -1, cls: "System"), Device(Controller, bridge, "USBXHCI", -1),
            Device(Root, Controller, "USBHUB3", 0), Device(@"PCI\VEN_1022&DEV_14DB\cpu-port", "", "pci", -1, cls: "System"),
            Device(cpuController, @"PCI\VEN_1022&DEV_14DB\cpu-port", "USBXHCI", -1), Device(cpuRoot, cpuController, "USBHUB3", 0) };
        UsbPortState Free(string hub, int port, bool connectable = true) => new(hub, port, 0) { UserConnectable = connectable };
        UsbTopology Scan(params UsbPortState[] states) => UsbTopology.Build(nodes, states, []);

        var chipsetOnly = Scan(Free(Root, 1), Free(Root, 2, false));
        var withCpu = Scan(Free(Root, 1), Free(cpuRoot, 3, false), Free(cpuRoot, 2));
        var none = Scan(Free(Root, 1, false), new(cpuRoot, 1, -1) { UserConnectable = true });

        Assert.Multiple(() =>
        {
            Assert.That(chipsetOnly.Recommended?.Key, Is.EqualTo(Root + ":1"));
            Assert.That(withCpu.Recommended?.Key, Is.EqualTo(cpuRoot + ":2"));
            Assert.That(withCpu.PhysicalPortCandidates().Count(p => p.Recommendation is not null), Is.EqualTo(1));
            Assert.That(withCpu.Recommended!.Details, Does.Contain("inferred"));
            Assert.That(none.Recommended, Is.Null);
        });
    }

    [Test]
    public void PrefersTheControllerWithFewerAudioVideoDevices()
    {
        const string second = @"PCI\VEN_8086&DEV_7AE0\second";
        const string secondRoot = @"USB\ROOT_HUB30\second";
        var nodes = new[] { Device(Controller, "", "USBXHCI", -1), Device(Root, Controller, "USBHUB3", 0), Device(Camera, Root, "usbvideo", 1, cls: "Camera"),
            Device(second, "", "USBXHCI", -1), Device(secondRoot, second, "USBHUB3", 0) };
        var camera = new UsbCheck(nodes[2], "Camera", UsbKind.Video, nodes[0], LinkAttach.Unknown, null, 0, LinkStatus.Ok, "", []);
        var topology = UsbTopology.Build(nodes, [new(Root, 1, 1), new(Root, 2, 0) { UserConnectable = true }, new(secondRoot, 4, 0) { UserConnectable = true }], [camera]);

        Assert.That(topology.Recommended?.Key, Is.EqualTo(secondRoot + ":4"));
        Assert.That(topology.Recommended!.Details, Does.Contain("0 audio/video"));
    }
}
