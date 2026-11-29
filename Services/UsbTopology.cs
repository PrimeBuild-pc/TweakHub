using System.Text.Json;
using TweakHub.Localization;

namespace TweakHub.Services;

internal sealed class UsbTopology
{
    internal sealed class Node(string key, string label, string kind)
    {
        public string Key { get; } = key;
        public string Label { get; } = label;
        public string Kind { get; } = kind;
        public int? Port { get; init; }
        public int? ConnectionStatus { get; init; }
        public int ProblemCode { get; init; }
        public UsbCheck? Check { get; init; }
        public LinkAttach? ControllerAttachment { get; init; }
        public bool IsOccupied => ConnectionStatus == 1 || Children.Count > 0;
        // USB_CONNECTION_STATUS reserves 2–8 for failures, before enumeration and reset.
        public bool HasError => ConnectionStatus is >= 2 and <= 8 || ProblemCode != 0 || Children.Any(child => child.ProblemCode != 0);
        public string? Finding => Check?.Advice is "UsbSharedHub" or "UsbSlowPort" ? Check.Advice : null;
        public List<Node> Children { get; } = [];
        public string Details => string.Join(Environment.NewLine, new[] {
            Check?.Speed is null ? null : Check.LinkText,
            Check?.AdviceText ?? (Kind == "device" || ConnectionStatus is < 0 ? L.Get("Devices:LinkUsbUnknown") : null),
            ControllerAttachment is { } attach
                ? attach == LinkAttach.Unknown ? L.Get("Devices:AttachUnknown")
                    : L.Format("Devices:UsbInferredAttachment", L.Get($"Devices:Attach{attach}"))
                : null,
            ConnectionStatus is > 1 ? $"USB_CONNECTION_STATUS = {ConnectionStatus}" : null
        }.Where(s => !string.IsNullOrEmpty(s)));
    }

    public DateTimeOffset Captured { get; } = DateTimeOffset.UtcNow;
    public List<Node> Roots { get; } = [];
    public int Controllers => Roots.Count(n => n.Kind == "controller");

    private static bool RootHub(PnpDeviceInfo d) => d.Id.StartsWith(@"USB\ROOT_HUB", StringComparison.OrdinalIgnoreCase);
    private static bool Hub(PnpDeviceInfo d) => RootHub(d) || UsbService.IsHub(d);

    public static UsbTopology Read()
    {
        var devices = DeviceTree.ReadInventory();
        var byId = DeviceService.ById(devices);
        var speeds = UsbSpeedService.Read(LinkService.UsbPortDevices(devices, byId).Select(d => (d.Parent, d.Address, d.Id)));
        var ports = UsbSpeedService.ReadPortStates(devices.Where(d => d.Present && Hub(d)).Select(d => d.Id));
        return Build(devices, ports, LinkService.EvaluateUsb(devices, byId, speeds));
    }

    internal static UsbTopology Build(IReadOnlyList<PnpDeviceInfo> devices, IEnumerable<(string Hub, int Port, int Status)> ports,
        IEnumerable<UsbCheck> checks)
    {
        var result = new UsbTopology();
        var live = DeviceService.ById(devices.Where(d => d.Present).ToList());
        var controllers = live.Values.Where(d => d.Class.Equals("USB", StringComparison.OrdinalIgnoreCase) &&
            (d.Service.Equals("USBXHCI", StringComparison.OrdinalIgnoreCase) || d.Service.Equals("usbehci", StringComparison.OrdinalIgnoreCase) ||
             d.Service.Equals("usbohci", StringComparison.OrdinalIgnoreCase) || d.Service.Equals("usbuhci", StringComparison.OrdinalIgnoreCase)))
            .Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var d in live.Values.Where(RootHub))
            if (live.TryGetValue(d.Parent, out var parent) && parent.Class.Equals("USB", StringComparison.OrdinalIgnoreCase)) controllers.Add(parent.Id);

        var info = checks.ToDictionary(c => c.Device.Id, StringComparer.OrdinalIgnoreCase);
        var nodes = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in live.Values)
        {
            bool physical = d.Id.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase);
            if (physical)
            {
                var hardware = d.Id.AsSpan(4);
                var separator = hardware.IndexOf('\\');
                if (separator >= 0) hardware = hardware[..separator];
                physical = !hardware.Contains("&MI_", StringComparison.OrdinalIgnoreCase);
            }
            if (physical && live.TryGetValue(d.Parent, out var p) && !Hub(p)) physical = false;
            if (!controllers.Contains(d.Id) && !Hub(d) && !physical) continue;
            var kind = controllers.Contains(d.Id) ? "controller" : RootHub(d) ? "rootHub" : Hub(d) ? "hub" : "device";
            var check = info.GetValueOrDefault(d.Id);
            nodes.Add(d.Id, new(d.Id, check?.Name ?? (d.Name.Length == 0 ? L.Get("Maintenance:Unknown") : d.Name), kind)
            {
                Check = check,
                ProblemCode = d.Problem,
                ControllerAttachment = kind == "controller" ? LinkService.Classify(d, live).Attach : null
            });
        }

        var portNodes = new Dictionary<(string, int), Node>();
        Node Port(Node hub, int index, int? status)
        {
            var key = (hub.Key.ToUpperInvariant(), index);
            if (!portNodes.TryGetValue(key, out var row))
            {
                var label = L.Format("Devices:LogicalPort", index) + (status == 0 ? " · " + L.Get("Devices:EmptyPort") : "");
                portNodes.Add(key, row = new(hub.Key + ":" + index, label, "port") { Port = index, ConnectionStatus = status });
                hub.Children.Add(row);
            }
            return row;
        }
        var occupied = live.Values.Where(d => nodes.ContainsKey(d.Id) && d.Address > 0)
            .Select(d => (d.Parent.ToUpperInvariant(), d.Address)).ToHashSet();
        foreach (var (hub, index, status) in ports)
            if (live.TryGetValue(hub, out var device) && Hub(device) && nodes.TryGetValue(hub, out var node))
                Port(node, index, status == 0 && occupied.Contains((hub.ToUpperInvariant(), index)) ? -1 : status);
        var partial = new Node("?", L.Get("Devices:UnknownUsbPath"), "unknownParent");
        foreach (var (id, node) in nodes)
        {
            var d = live[id];
            if (controllers.Contains(id)) { result.Roots.Add(node); continue; }
            if (!nodes.TryGetValue(d.Parent, out var parent) || HasCycle(d, live)) { partial.Children.Add(node); continue; }
            if (Hub(live[d.Parent]) && d.Address > 0) parent = Port(parent, d.Address, null);
            parent.Children.Add(node);
        }
        if (partial.Children.Count > 0) result.Roots.Add(partial);
        return result;
    }

    public IEnumerable<Node> PhysicalPortCandidates()
    {
        static IEnumerable<Node> Ports(Node node)
        {
            if (node.Kind == "port") yield return node;
            foreach (var child in node.Children)
                foreach (var port in Ports(child)) yield return port;
        }

        return Roots.Where(root => root.Kind == "controller").SelectMany(Ports);
    }

    internal Node? DetectConnector(UsbTopology before)
    {
        var emptyPorts = before.PhysicalPortCandidates()
            .Where(port => port.ConnectionStatus == 0)
            .Select(port => port.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var connected = PhysicalPortCandidates()
            .Where(port => port.IsOccupied && emptyPorts.Contains(port.Key)).Take(2).ToArray();
        return connected.Length == 1 ? connected[0] : null;
    }

    private static bool HasCycle(PnpDeviceInfo d, IReadOnlyDictionary<string, PnpDeviceInfo> devices)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { d.Id };
        while (devices.TryGetValue(d.Parent, out var parent))
        {
            if (!seen.Add(parent.Id)) return true;
            d = parent;
        }
        return false;
    }

    public string Export()
    {
        object Anonymous(Node n) => new { n.Kind, n.Port, connectionStatus = n.ConnectionStatus is >= 0 ? n.ConnectionStatus : null, speedClass = n.Check?.Speed?.Speed,
            superSpeedPlus = n.Check?.Speed?.SuperSpeedPlus, finding = n.Finding,
            evidence = n.Finding == "UsbSharedHub" ? "PnP parent and device roles"
                : n.Check?.Speed is not null || n.ConnectionStatus is >= 0 ? "USB hub IOCTL"
                : n.Kind is "controller" or "rootHub" or "hub" ? "PnP inventory" : null,
            role = n.Check?.Kind.ToString(),
            controllerAttachment = n.ControllerAttachment?.ToString(),
            attachmentEvidence = n.ControllerAttachment is LinkAttach.Cpu or LinkAttach.Chipset ? "PnP PCI ancestor inference" : null,
            attachmentConfidence = n.ControllerAttachment switch
            {
                null => null, LinkAttach.Unknown => "unknown", _ => "inferred"
            },
            confidence = n.Finding == "UsbSharedHub" ? "inferred"
                : n.Kind == "unknownParent" || n.Kind == "port" && n.ConnectionStatus is not >= 0
                    || n.Kind == "device" && n.Check?.Speed is null ? "unknown" : "observed",
            children = n.Children.Select(Anonymous).ToArray() };
        return JsonSerializer.Serialize(new { schema = 1, capturedUtc = Captured, controllers = Controllers, roots = Roots.Select(Anonymous) },
            new JsonSerializerOptions { WriteIndented = true });
    }
}
