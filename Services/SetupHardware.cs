using System.Text.RegularExpressions;

namespace TweakHub.Services;

/// <summary>What First setup needs to know about this PC, and the tools it suggests for it.</summary>
internal sealed record SetupHardware(bool Nvidia, bool Amd, bool Radeon6000, bool Laptop)
{
    private static readonly Guid DisplayClass = new("4d36e968-e325-11ce-bfc1-08002be10318");
    private static readonly Lazy<SetupHardware> Detected = new(() => Detect(DeviceTree.Read(), PowerPlanService.IsLaptop));

    /// <summary>Read once: reading the device tree is slow and graphics cards do not change while the app runs.</summary>
    public static SetupHardware Current => Detected.Value;

    internal static SetupHardware Detect(IEnumerable<DeviceNode> devices, bool laptop)
    {
        // Only display adapters: a card's HDMI audio carries the same vendor id.
        var cards = devices.Where(device => device.ClassGuid == DisplayClass).ToList();
        bool Vendor(string id) => cards.Any(card => card.Id.StartsWith($@"PCI\VEN_{id}&", StringComparison.OrdinalIgnoreCase));
        return new(Vendor("10DE"), Vendor("1002"), cards.Any(card => IsRadeon6000OrNewer(card.Name)), laptop);
    }

    // RX 5700 and RX 580 are older, "Radeon 780M" is integrated.
    internal static bool IsRadeon6000OrNewer(string name) => Regex.IsMatch(name, @"\bRadeon(\(TM\))? RX [6-9]\d{3}", RegexOptions.IgnoreCase);

    /// <summary>Catalogue names with the reason to show, the most useful first. Several cards add up.</summary>
    internal static IReadOnlyList<(string Tool, string ReasonKey)> Recommend(SetupHardware pc, bool gaming)
    {
        var tools = new List<(string, string)>();
        void Add(bool when, string reason, params string[] names)
        {
            if (when) tools.AddRange(names.Select(name => (name, reason)));
        }
        Add(pc.Nvidia, "Tools:ReasonNvidia", "NVIDIA App", "NVIDIA FrameView");
        Add(pc.Amd, "Tools:ReasonAmd", "AMD Graphics Drivers");
        Add(pc.Nvidia && gaming, "Tools:ReasonNvidia", "NVIDIA Profile Inspector");
        Add(pc.Amd && gaming, "Tools:ReasonAmd", "RadeonTuner");
        Add(pc.Radeon6000 && gaming, "Tools:ReasonRadeon6000", "AMDNR", "OptiScaler");
        Add(gaming, "Tools:PresetGaming", "Visual C++ Redistributable Runtimes All-in-One");
        Add(pc.Laptop, "Tools:ReasonLaptop", "BatteryHub");
        Add(!pc.Laptop, "Tools:ReasonDesktop", "Fan Control");
        return tools;
    }
}
