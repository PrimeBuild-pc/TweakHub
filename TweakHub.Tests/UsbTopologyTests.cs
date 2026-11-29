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
    public void KeepsControllerWithoutARootHubAndMarksItsAttachmentAsInferred()
    {
        const string bridge = @"PCI\VEN_8086&DEV_7AB4\bridge";
        var nodes = new[] { Device(Controller, bridge, "USBXHCI", -1), Device(bridge, "", "pci", -1, cls: "System") };
        var topology = UsbTopology.Build(nodes, [], []);

        Assert.That(topology.Roots.Single().ControllerAttachment, Is.EqualTo(LinkAttach.Chipset));
        Assert.That(topology.Roots.Single().Children, Is.Empty);
        Assert.That(topology.Export(), Does.Contain("PnP PCI ancestor inference").And.Not.Contain("VEN_"));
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
}
