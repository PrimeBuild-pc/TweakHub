using System.Text.Json;
using TweakHub.Localization;

namespace TweakHub.Services;

internal sealed class UsbTopology
{
    internal sealed class Node(string key, string label, string kind)
    {
        public string Key { get; } = key;
        public string Label { get; set; } = label;
        public string Kind { get; } = kind;
        public int? Port { get; init; }
        public int? ConnectionStatus { get; set; }
        public bool? UserConnectable { get; set; }
        public bool TypeC { get; set; }
        /// <summary>"Internal" for ports that are not user-connectable, else the panel the motherboard declares (Back, Front…).</summary>
        public string? Location { get; set; }
        /// <summary>Polling interval the device declares in its endpoints (not measured); kept for input devices only.</summary>
        public int? DeclaredPollingMicroseconds { get; set; }
        /// <summary>Set on the one free port the map recommends, with the reason in one sentence.</summary>
        public string? Recommendation { get; set; }
        /// <summary>Key and number of the other half (USB 2 or USB 3) of the same connector, merged into this node.</summary>
        public string? CompanionKey { get; set; }
        public int? CompanionPort { get; set; }
        public int ProblemCode { get; init; }
        public UsbCheck? Check { get; init; }
        public LinkAttach? ControllerAttachment { get; init; }
        public bool IsAudioVideo => Check?.Kind is UsbKind.Audio or UsbKind.Video;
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
            Recommendation,
            Location == "Internal" ? L.Get("Devices:UsbPortInternal")
                : Location is { } panel ? L.Format("Devices:UsbDeclaredLocation", L.Get($"Devices:UsbPanel{panel}")) : null,
            TypeC ? L.Get("Devices:UsbTypeC") : null,
            IsAudioVideo ? L.Get("Devices:UsbAudioVideo") : null,
            Check?.Speed?.MaxPowerMilliamps is { } milliamps ? L.Format("Devices:UsbMaxPower", milliamps) : null,
            DeclaredPollingMicroseconds is { } polling ? L.Format("Devices:UsbDeclaredPolling", 1_000_000 / polling, polling) : null,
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
        var panels = devices.Where(d => d.Present && d.Address > 0 && d.Id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase))
            .Select(d => (d.Id, Panel: UsbSpeedService.DeclaredPanel(d.Id))).Where(p => p.Panel is not null)
            .ToDictionary(p => p.Id, p => p.Panel!, StringComparer.OrdinalIgnoreCase);
        return Build(devices, ports, LinkService.EvaluateUsb(devices, byId, speeds), panels);
    }

    internal static UsbTopology Build(IReadOnlyList<PnpDeviceInfo> devices, IEnumerable<UsbPortState> ports,
        IEnumerable<UsbCheck> checks, IReadOnlyDictionary<string, string>? panels = null)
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
                portNodes.Add(key, row = new(hub.Key + ":" + index, "", "port") { Port = index, ConnectionStatus = status });
                hub.Children.Add(row);
            }
            return row;
        }
        var occupied = live.Values.Where(d => nodes.ContainsKey(d.Id) && d.Address > 0)
            .Select(d => (d.Parent.ToUpperInvariant(), d.Address)).ToHashSet();
        var states = ports.ToList();
        foreach (var state in states)
            if (live.TryGetValue(state.Hub, out var device) && Hub(device) && nodes.TryGetValue(state.Hub, out var node))
            {
                var row = Port(node, state.Port, state.Status == 0 && occupied.Contains((state.Hub.ToUpperInvariant(), state.Port)) ? -1 : state.Status);
                row.UserConnectable = state.UserConnectable;
                row.TypeC = state.TypeC;
            }
        var partial = new Node("?", L.Get("Devices:UnknownUsbPath"), "unknownParent");
        foreach (var (id, node) in nodes)
        {
            var d = live[id];
            if (controllers.Contains(id)) { result.Roots.Add(node); continue; }
            if (!nodes.TryGetValue(d.Parent, out var parent) || HasCycle(d, live)) { partial.Children.Add(node); continue; }
            if (Hub(live[d.Parent]) && d.Address > 0)
            {
                parent = Port(parent, d.Address, null);
                if (node.Check?.Kind == UsbKind.Input)
                    node.DeclaredPollingMicroseconds = states.FirstOrDefault(s => s.Port == d.Address && s.Hub.Equals(d.Parent, StringComparison.OrdinalIgnoreCase))?.PollingMicroseconds;
            }
            parent.Children.Add(node);
        }
        if (partial.Children.Count > 0) result.Roots.Add(partial);
        MergeCompanions(states, portNodes, nodes);
        // The firmware's panel is often wrong (an internal Bluetooth card declared "front"): not user-connectable wins.
        foreach (var port in portNodes.Values)
            port.Location = port.UserConnectable == false ? "Internal"
                : port.Children.Select(c => panels?.GetValueOrDefault(c.Key)).FirstOrDefault(p => p is not null);
        foreach (var port in portNodes.Values)
            port.Label = (port.CompanionPort is { } other ? L.Format("Devices:CompanionPorts", port.Port, other) : L.Format("Devices:LogicalPort", port.Port))
                + (port.ConnectionStatus == 0 ? " · " + L.Get("Devices:EmptyPort") : "");
        result.Recommend();
        return result;
    }

    public UsbTopology.Node? Recommended { get; private set; }

    /// <summary>
    /// One free, user-connectable root-hub port: CPU-attached controllers first, then chipset, then the controller with the
    /// fewest audio/video devices. Attachment is inferred, so the reason says so and promises no latency.
    /// </summary>
    private void Recommend()
    {
        static IEnumerable<Node> All(Node node) => node.Children.SelectMany(All).Prepend(node);
        var best = Roots.Where(root => root.Kind == "controller")
            .Select(controller => (controller, audioVideo: All(controller).Count(n => n.Kind == "device" && n.IsAudioVideo)))
            .SelectMany(c => c.controller.Children.Where(hub => hub.Kind == "rootHub").SelectMany(hub => hub.Children)
                .Where(port => port.Kind == "port" && port.ConnectionStatus == 0 && port.UserConnectable == true && port.Children.Count == 0)
                .Select(port => (port, c.controller, c.audioVideo)))
            .OrderBy(c => c.controller.ControllerAttachment switch { LinkAttach.Cpu => 0, LinkAttach.Chipset => 1, _ => 2 })
            .ThenBy(c => c.audioVideo).ThenBy(c => c.port.Port)
            .FirstOrDefault();
        if (best.port is null) return;
        Recommended = best.port;
        best.port.Recommendation = L.Format("Devices:UsbRecommendedReason",
            L.Format("Devices:UsbInferredAttachment", L.Get($"Devices:Attach{best.controller.ControllerAttachment ?? LinkAttach.Unknown}")), best.audioVideo);
    }

    /// <summary>
    /// A connector is one USB 2 and one USB 3 logical port. The USB 3 half keeps the node; the other half's devices move
    /// into it. Companions of external USB 3 hubs sit on a second hub device, which disappears once it has nothing left.
    /// </summary>
    private static void MergeCompanions(List<UsbPortState> states, Dictionary<(string, int), Node> portNodes, Dictionary<string, Node> nodes)
    {
        var parents = new Dictionary<Node, Node>();
        void Index(Node node) { foreach (var child in node.Children) { parents[child] = node; Index(child); } }
        foreach (var node in nodes.Values) Index(node);
        var byPort = states.GroupBy(s => (s.Hub.ToUpperInvariant(), s.Port)).ToDictionary(g => g.Key, g => g.First());
        foreach (var state in states.Where(s => s.CompanionPort > 0 && s.CompanionHub is not null))
        {
            var own = (state.Hub.ToUpperInvariant(), state.Port);
            var other = (state.CompanionHub!.ToUpperInvariant(), state.CompanionPort);
            if (own == other || !portNodes.TryGetValue(own, out var a) || !portNodes.TryGetValue(other, out var b)) continue;
            if (!parents.ContainsKey(a) || !parents.ContainsKey(b) || a.CompanionKey is not null || b.CompanionKey is not null) continue;
            var otherSuper = byPort.GetValueOrDefault(other)?.SuperSpeed;
            var keepOwn = state.SuperSpeed == true ? true : otherSuper == true ? false
                : string.CompareOrdinal(a.Key.ToUpperInvariant(), b.Key.ToUpperInvariant()) < 0;
            var (keep, drop) = keepOwn ? (a, b) : (b, a);
            foreach (var child in drop.Children) { keep.Children.Add(child); parents[child] = keep; }
            drop.Children.Clear();
            parents[drop].Children.Remove(drop);
            keep.CompanionKey = drop.Key;
            keep.CompanionPort = drop.Port;
            keep.UserConnectable ??= drop.UserConnectable;
            keep.TypeC |= drop.TypeC;
            keep.ConnectionStatus = keep.ConnectionStatus is 0 or null ? drop.ConnectionStatus ?? keep.ConnectionStatus : keep.ConnectionStatus;
            var hub = parents[drop];
            if (hub.Kind == "hub" && hub.Children.Count == 0 && hub.ProblemCode == 0 && parents.TryGetValue(hub, out var holder))
                holder.Children.Remove(hub);
        }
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

    public string Export() => JsonSerializer.Serialize(ExportData(), new JsonSerializerOptions { WriteIndented = true });

    internal object ExportData()
    {
        object Anonymous(Node n) => new { n.Kind, n.Port, companionPort = n.CompanionPort, userConnectable = n.UserConnectable, location = n.Location, declaredPollingMicroseconds = n.DeclaredPollingMicroseconds,
            audioVideo = n.Kind == "device" ? n.IsAudioVideo : (bool?)null, maxPowerMilliamps = n.Check?.Speed?.MaxPowerMilliamps,
            recommended = n.Recommendation is null ? (bool?)null : true,
            typeC = n.Kind == "port" ? n.TypeC : (bool?)null, connectionStatus = n.ConnectionStatus is >= 0 ? n.ConnectionStatus : null, speedClass = n.Check?.Speed?.Speed,
            superSpeedPlus = n.Check?.Speed?.SuperSpeedPlus, finding = n.Finding,
            evidence = n.Finding == "UsbSharedHub" ? "PnP parent and device roles"
                : n.Check?.Speed is not null || n.ConnectionStatus is >= 0 ? "USB hub IOCTL"
                : n.Kind is "controller" or "rootHub" or "hub" ? "PnP inventory" : null,
            role = n.Check?.Kind.ToString(),
            controllerAttachment = n.ControllerAttachment?.ToString(),
            attachmentEvidence = n.ControllerAttachment is LinkAttach.Cpu or LinkAttach.Chipset
                ? LinkService.IsChipsetUsbController(n.Key) ? "PCI controller ID" : "PnP PCI ancestor inference"
                : null,
            attachmentConfidence = n.ControllerAttachment switch
            {
                null => null, LinkAttach.Unknown => "unknown", _ => "inferred"
            },
            confidence = n.Finding == "UsbSharedHub" ? "inferred"
                : n.Kind == "unknownParent" || n.Kind == "port" && n.ConnectionStatus is not >= 0
                    || n.Kind == "device" && n.Check?.Speed is null ? "unknown" : "observed",
            children = n.Children.Select(Anonymous).ToArray() };
        return new { schema = 2, capturedUtc = Captured, controllers = Controllers, roots = Roots.Select(Anonymous).ToArray() };
    }
}
