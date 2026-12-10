using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Views;

/// <summary>
/// Static map: attachment (CPU, chipset) → controller → connectors, hubs indented under their row. Every colour is
/// repeated in the row's text, and every row is a button that selects the node for the details panel.
/// </summary>
public partial class UsbTopologyView
{
    private readonly List<(FrameworkElement From, FrameworkElement To, string Brush, bool Nested)> _links = [];
    private readonly Dictionary<string, Button> _mapButtons = new(StringComparer.OrdinalIgnoreCase);

    private static string AttachBrush(LinkAttach? attach) => attach switch
    {
        LinkAttach.Cpu => "SuccessBrush", LinkAttach.Chipset => "InfoBrush", _ => "IconSecondaryBrush"
    };

    private static string AttachName(LinkAttach? attach) => attach switch
    {
        LinkAttach.Cpu => L.Get("Devices:CpuLabel"), LinkAttach.Chipset => L.Get("Devices:ChipsetLabel"), _ => L.Get("Devices:AttachUnknown")
    };

    private static string AttachText(LinkAttach? attach) =>
        attach is LinkAttach.Cpu or LinkAttach.Chipset ? L.Format("Devices:UsbInferredShort", AttachName(attach)) : L.Get("Devices:AttachUnknown");

    private void BuildLegend()
    {
        Legend.Children.Clear();
        foreach (var (text, brush) in new[] { (L.Get("Devices:CpuLabel"), "SuccessBrush"), (L.Get("Devices:ChipsetLabel"), "InfoBrush"),
            (L.Get("Devices:UsbBehindHub"), "DangerBrush"), (L.Get("Devices:AttachUnknown"), "IconSecondaryBrush"),
            ("★ " + L.Get("Devices:UsbRecommended"), "WarningBrush") })
            Legend.Children.Add(SecurityCharts.LegendItem(text, brush));
    }

    private void RenderMap(string query)
    {
        var focused = Keyboard.FocusedElement is Button { Tag: UsbTopology.Node focus } button && _mapButtons.ContainsValue(button) ? focus.Key : null;
        _links.Clear();
        _mapButtons.Clear();
        MapSources.Children.Clear();
        MapControllers.Children.Clear();
        var sources = new Dictionary<LinkAttach, FrameworkElement>();
        foreach (var root in _snapshot!.Roots)
        {
            var attach = root.ControllerAttachment;
            var controllerMatch = query.Length == 0 || root.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase);
            var controller = MapButton(root, root.Label,
                root.Kind == "controller" ? AttachText(attach) : "", AttachBrush(attach));
            controller.MaxWidth = 280;
            controller.VerticalAlignment = VerticalAlignment.Center;
            var rows = new StackPanel { Margin = new Thickness(0, 0, 0, 0) };
            AddRows(rows, root, 0, controller, attach, false, controllerMatch, query);
            if (!controllerMatch && rows.Children.Count == 0) continue;

            var block = new Grid { Margin = new Thickness(0, 0, 0, 18) };
            block.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "Controller" });
            block.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            block.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            block.Children.Add(controller);
            Grid.SetColumn(rows, 2);
            block.Children.Add(rows);
            MapControllers.Children.Add(block);

            if (root.Kind != "controller") continue;
            var key = attach ?? LinkAttach.Unknown;
            if (!sources.TryGetValue(key, out var source))
            {
                sources[key] = source = Source(AttachName(attach), AttachBrush(attach));
                // The processor comes first, whatever order Windows lists the controllers in.
                MapSources.Children.Insert(key == LinkAttach.Cpu ? 0 : MapSources.Children.Count, source);
            }
            _links.Add((source, controller, AttachBrush(attach), false));
        }
        if (focused is not null && _mapButtons.TryGetValue(focused, out var again)) again.Focus();
        HighlightRecommended();
        Dispatcher.BeginInvoke(DrawLinks, DispatcherPriority.Loaded);
    }

    private static Border Source(string text, string brush)
    {
        var box = new Border { Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 24), CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(2), Child = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold } };
        box.SetResourceReference(Border.BorderBrushProperty, brush);
        box.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        AutomationProperties.SetName(box, text);
        return box;
    }

    /// <summary>
    /// Adds one row per connector (or per device, when the parent is unknown) and recurses into hubs.
    /// Returns the rows of this level only, so the caller links its hub row to them.
    /// </summary>
    private List<FrameworkElement> AddRows(StackPanel rows, UsbTopology.Node parent, int depth, FrameworkElement? from, LinkAttach? attach,
        bool behindHub, bool showAll, string query)
    {
        var added = new List<FrameworkElement>();
        foreach (var child in parent.Children)
        {
            if (child.Kind == "rootHub") { added.AddRange(AddRows(rows, child, depth, from, attach, behindHub, showAll, query)); continue; }
            if (child.Kind != "port" && child.Kind != "device" && child.Kind != "hub") continue;
            var devices = child.Kind == "port" ? child.Children : [child];
            var name = child.Kind == "port" ? NameOf(child) : null;
            var title = (child.Recommendation is null ? "" : "★ ") + string.Join(" · ", new[] { name, child.Kind == "port" ? child.Label : null }
                .Concat(devices.Select(d => d.Label)).Where(s => !string.IsNullOrEmpty(s)));
            var empty = child.Kind == "port" && !child.IsOccupied && !child.HasError;
            var (tags, brush) = Describe(child, devices, name, attach, behindHub, empty);

            var nested = new StackPanel();
            var below = devices.Where(d => d.Children.Count > 0)
                .SelectMany(hub => AddRows(nested, hub, depth + 1, null, attach, true, showAll || Matches(title, query), query)).ToList();
            var visible = (showAll || Matches(title, query)) && (!empty || AllPorts.IsChecked == true || child.Recommendation is not null);
            if (!visible && nested.Children.Count == 0) continue;

            var row = MapButton(child, title, tags, brush);
            row.Margin = new Thickness(depth * 28, 0, 0, 6);
            row.HorizontalAlignment = HorizontalAlignment.Left;
            rows.Children.Add(row);
            added.Add(row);
            if (from is not null) _links.Add((from, row, child.Recommendation is not null ? "WarningBrush" : empty ? "IconSecondaryBrush" : behindHub ? "DangerBrush" : AttachBrush(attach), depth > 0));
            foreach (UIElement item in nested.Children.Cast<UIElement>().ToList())
            {
                nested.Children.Remove(item);
                rows.Children.Add(item);
            }
            foreach (var element in below) _links.Add((row, element, "DangerBrush", true));
        }
        return added;
    }

    private static bool Matches(string text, string query) => query.Length == 0 || text.Contains(query, StringComparison.CurrentCultureIgnoreCase);

    private static (string Tags, string Brush) Describe(UsbTopology.Node row, IEnumerable<UsbTopology.Node> devices, string? name,
        LinkAttach? attach, bool behindHub, bool empty)
    {
        var tags = new List<string?>
        {
            row.HasError ? L.Get("Devices:UsbPortError") : null,
            row.Recommendation is not null ? "★ " + L.Get("Devices:UsbRecommended") : null,
            empty && row.Recommendation is null ? null : behindHub ? L.Get("Devices:UsbBehindHub") : AttachText(attach),
            // A name the user gave the connector beats what the firmware declares.
            name is not null ? null : row.Location == "Internal" ? L.Get("Devices:UsbInternalShort")
                : row.Location is { } panel ? L.Format("Devices:UsbLocationShort", L.Get($"Devices:UsbPanel{panel}")) : null,
            row.TypeC ? "USB-C" : null
        };
        foreach (var device in devices)
        {
            tags.Add(device.Check?.Speed is null ? null : device.Check.LinkText);
            tags.Add(device.DeclaredPollingMicroseconds is { } polling ? L.Format("Devices:UsbPollingShort", 1_000_000 / polling) : null);
            tags.Add(device.IsAudioVideo ? L.Get("Devices:UsbAudioVideoShort") : null);
            tags.Add(device.Check?.Speed?.MaxPowerMilliamps is { } milliamps ? L.Format("Devices:UsbMaxPowerShort", milliamps) : null);
        }
        var brush = row.HasError ? "DangerBrush" : row.Recommendation is not null ? "WarningBrush" : empty ? "IconSecondaryBrush"
            : behindHub ? "DangerBrush" : AttachBrush(attach);
        return (string.Join(" · ", tags.Where(t => !string.IsNullOrEmpty(t))), brush);
    }

    private Button MapButton(UsbTopology.Node node, string title, string tags, string brush)
    {
        var strip = new Border { Width = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 10, 0) };
        strip.SetResourceReference(Border.BackgroundProperty, brush);
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (tags.Length > 0)
        {
            var detail = new TextBlock { Text = tags, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            detail.SetResourceReference(TextBlock.ForegroundProperty, "SystemControlForegroundBaseMediumBrush");
            text.Children.Add(detail);
        }
        var content = new DockPanel();
        DockPanel.SetDock(strip, Dock.Left);
        content.Children.Add(strip);
        content.Children.Add(text);
        var button = new Button { Content = content, Tag = node, Padding = new Thickness(8, 6, 12, 6), HorizontalContentAlignment = HorizontalAlignment.Left,
            BorderThickness = new Thickness(node.Key == _selected ? 2 : 1) };
        button.SetResourceReference(Control.BorderBrushProperty, node.Key == _selected ? "AccentBrush" : "SystemControlBorderBaseLowBrush");
        AutomationProperties.SetName(button, tags.Length == 0 ? title : $"{title}. {tags}");
        button.Click += (_, _) => SelectOnMap(node);
        _mapButtons[node.Key] = button;
        return button;
    }

    private void SelectOnMap(UsbTopology.Node node)
    {
        if (_selected is not null && _mapButtons.TryGetValue(_selected, out var previous))
        {
            previous.BorderThickness = new Thickness(1);
            previous.SetResourceReference(Control.BorderBrushProperty, "SystemControlBorderBaseLowBrush");
        }
        _selected = node.Key;
        if (_mapButtons.TryGetValue(node.Key, out var current))
        {
            current.BorderThickness = new Thickness(2);
            current.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
        }
        UpdateDetails(node);
    }

    private readonly HashSet<FrameworkElement> _highlighted = [];

    /// <summary>With the option on, everything but the recommended port and its path back to the CPU or chipset fades.</summary>
    private void HighlightRecommended()
    {
        _highlighted.Clear();
        if (HighlightRecommendedPort.IsChecked != true || _snapshot?.Recommended is not { } port || !_mapButtons.TryGetValue(port.Key, out var target)) return;
        _highlighted.Add(target);
        bool grew;
        do
        {
            grew = false;
            foreach (var (from, to, _, _) in _links)
                if (_highlighted.Contains(to) && _highlighted.Add(from)) grew = true;
        } while (grew);
        foreach (var element in _mapButtons.Values.Concat(MapSources.Children.OfType<FrameworkElement>()))
            element.Opacity = _highlighted.Contains(element) ? 1 : 0.35;
        target.BringIntoView();
    }

    private void Recommended_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot?.Recommended is not { } port) return;
        SelectOnMap(port);
        if (_mapButtons.TryGetValue(port.Key, out var button)) { button.BringIntoView(); button.Focus(); }
    }

    private void MapContent_SizeChanged(object sender, SizeChangedEventArgs e) => DrawLinks();

    private void DrawLinks()
    {
        MapLines.Children.Clear();
        if (!MapContent.IsVisible) return;
        foreach (var (from, to, brush, nested) in _links)
        {
            if (!from.IsVisible || !to.IsVisible) continue;
            Point start, end = to.TranslatePoint(new Point(0, to.ActualHeight / 2), MapLines);
            PathFigure figure;
            if (nested)
            {
                // From under the hub row's left edge, down and right into the child row.
                start = from.TranslatePoint(new Point(14, from.ActualHeight), MapLines);
                figure = new PathFigure { StartPoint = start, Segments = { new BezierSegment(new Point(start.X, end.Y), new Point(start.X, end.Y), end, true) } };
            }
            else
            {
                start = from.TranslatePoint(new Point(from.ActualWidth, from.ActualHeight / 2), MapLines);
                var bend = (end.X - start.X) / 2;
                figure = new PathFigure { StartPoint = start,
                    Segments = { new BezierSegment(new Point(start.X + bend, start.Y), new Point(end.X - bend, end.Y), end, true) } };
            }
            var dimmed = _highlighted.Count > 0 && !(_highlighted.Contains(from) && _highlighted.Contains(to));
            var path = new Path { Data = new PathGeometry { Figures = { figure } }, StrokeThickness = 1.5, Opacity = dimmed ? 0.15 : 0.8 };
            path.SetResourceReference(Shape.StrokeProperty, brush);
            MapLines.Children.Add(path);
        }
    }

    private UsbTopology.Node? Find(string? key)
    {
        static UsbTopology.Node? Search(IEnumerable<UsbTopology.Node> nodes, string key) =>
            nodes.Select(n => n.Key.Equals(key, StringComparison.OrdinalIgnoreCase) ? n : Search(n.Children, key)).FirstOrDefault(n => n is not null);
        return key is null || _snapshot is null ? null : Search(_snapshot.Roots, key);
    }
}
