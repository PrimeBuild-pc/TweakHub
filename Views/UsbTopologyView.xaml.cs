using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

public partial class UsbTopologyView : UserControl
{
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private HwndSource? _window;
    private UsbTopology? _snapshot;
    private UsbTopology? _beforeConnection;
    private UsbTopology.Node? _detectedPort;
    private UsbTopology.Node? _editingPort;
    private readonly string _mappingPath = Path.Combine(AppDataPath.IsPortable ? AppDataPath.BasePath : AppDataPath.MachinePath, "usb-connectors.json");
    private Dictionary<string, string> _connectorNames = [];
    private bool _scanning, _pending;
    private readonly Dictionary<string, bool> _expansion = new(StringComparer.OrdinalIgnoreCase);
    private string? _selected;
    private bool _rendering;

    public UsbTopologyView()
    {
        InitializeComponent();
        _connectorNames = JsonStore.Load<Dictionary<string, string>>(_mappingPath);
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await RefreshAsync(); };
        BuildLegend();
        Loaded += async (_, _) =>
        {
            _window = PresentationSource.FromVisual(this) as HwndSource;
            _window?.AddHook(Message);
            await RefreshAsync();
        };
        Unloaded += (_, _) =>
        {
            _window?.RemoveHook(Message);
            _window = null;
            _debounce.Stop();
            _beforeConnection = null;
            _detectedPort = null;
        };
    }

    private IntPtr Message(IntPtr hwnd, int msg, IntPtr parameter, IntPtr data, ref bool handled)
    {
        if (msg == 0x219 || msg == 0x218 && parameter.ToInt64() is 7 or 18)
        {
            _debounce.Stop();
            _debounce.Start();
        }
        return IntPtr.Zero;
    }

    private async Task RefreshAsync()
    {
        if (_scanning) { _pending = true; return; }
        _scanning = true;
        Identify.IsEnabled = false;
        MappingEditor.IsEnabled = false;
        try
        {
            do
            {
                _pending = false;
                Summary.Text = L.Get("Devices:Scanning");
                try
                {
                    var snapshot = await Task.Run(UsbTopology.Read);
                    if (!IsLoaded) return;
                    _snapshot = snapshot;
                    _detectedPort = _beforeConnection is null ? null : snapshot.DetectConnector(_beforeConnection);
                    Render();
                    ControllerCount.Text = snapshot.Controllers.ToString(System.Globalization.CultureInfo.CurrentCulture);
                    ControllerSummary.Visibility = Visibility.Visible;
                    Summary.Text = L.Get("Devices:UsbTopologySummary");
                }
                catch (Exception ex)
                {
                    _snapshot = _beforeConnection = null;
                    _detectedPort = null;
                    ControllerSummary.Visibility = Visibility.Collapsed;
                    MappingEditor.Visibility = Visibility.Collapsed;
                    Summary.Text = ex.Message;
                }
            } while (_pending && IsLoaded);
        }
        finally
        {
            _scanning = false;
            Identify.IsEnabled = _snapshot is not null;
            MappingEditor.IsEnabled = _snapshot is not null;
        }
    }

    private static ScrollViewer? ScrollOf(DependencyObject element)
    {
        if (element is ScrollViewer scroll) return scroll;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (ScrollOf(VisualTreeHelper.GetChild(element, i)) is { } child) return child;
        return null;
    }

    private void Render()
    {
        if (_snapshot is null) return;
        var tree = TreeMode.IsChecked == true;
        TreeBorder.Visibility = tree ? Visibility.Visible : Visibility.Collapsed;
        MapBorder.Visibility = tree ? Visibility.Collapsed : Visibility.Visible;
        AllPorts.IsEnabled = !tree;
        Legend.Visibility = tree ? Visibility.Collapsed : Visibility.Visible;
        HighlightRecommendedPort.IsEnabled = !tree;
        RecommendedText.Text = _snapshot.Recommended is { } port ? $"{NameOf(port) ?? port.Label} — {port.Recommendation}" : "";
        RecommendedLine.Visibility = tree || _snapshot.Recommended is null ? Visibility.Collapsed : Visibility.Visible;
        if (tree) RenderTree();
        else
        {
            RenderMap(Filter.Text.Trim());
            UpdateDetails(Find(_selected));
        }
    }

    private void View_Changed(object sender, RoutedEventArgs e) => Render();

    private void RenderTree()
    {
        var query = Filter.Text.Trim();
        var scroll = ScrollOf(Tree);
        var offset = scroll?.VerticalOffset ?? 0;
        TreeViewItem? selected = null;
        TreeViewItem? Item(UsbTopology.Node node, bool showChildren, LinkAttach? attach)
        {
            attach = node.ControllerAttachment ?? attach;
            var name = node.Kind == "port" ? NameOf(node) : null;
            var label = name is null ? node.Label : $"{name} · {node.Label}";
            bool match = showChildren || label.Contains(query, StringComparison.CurrentCultureIgnoreCase);
            var row = new TreeViewItem { Header = label, Tag = node };
            if (node.Kind == "port")
            {
                var (suffix, brush) = node.HasError ? (L.Get("Devices:UsbPortError"), "DangerBrush")
                    : node.ConnectionStatus == 0 ? ("", "IconSecondaryBrush")
                    : !node.IsOccupied ? (L.Get("Devices:AttachUnknown"), "IconSecondaryBrush")
                    : attach switch
                    {
                        LinkAttach.Cpu => (L.Format("Devices:UsbInferredAttachment", L.Get("Devices:CpuLabel")), "SuccessBrush"),
                        LinkAttach.Chipset => (L.Format("Devices:UsbInferredAttachment", L.Get("Devices:ChipsetLabel")), "InfoBrush"),
                        _ => (L.Get("Devices:AttachUnknown"), "IconSecondaryBrush")
                    };
                if (node.Recommendation is not null) (suffix, brush) = (L.Get("Devices:UsbRecommended"), "WarningBrush");
                var header = suffix.Length == 0 ? label : $"{label} · {suffix}";
                var text = new TextBlock { Text = header, TextWrapping = TextWrapping.Wrap };
                text.SetResourceReference(TextBlock.ForegroundProperty, brush);
                row.Header = text;
                AutomationProperties.SetName(row, header);
            }
            foreach (var child in node.Children)
                if (Item(child, match, attach) is { } item) row.Items.Add(item);
            if (!match && row.Items.Count == 0) return null;
            row.IsExpanded = query.Length > 0 || _expansion.GetValueOrDefault(node.Key, node.Kind is "controller" or "rootHub");
            void Expansion(object sender, RoutedEventArgs e)
            {
                if (!_rendering && query.Length == 0 && e.OriginalSource == row) _expansion[node.Key] = row.IsExpanded;
            }
            row.Expanded += Expansion;
            row.Collapsed += Expansion;
            if (node.Key == _selected) selected = row;
            return row;
        }
        _rendering = true;
        try
        {
            Tree.Items.Clear();
            foreach (var root in _snapshot!.Roots)
                if (Item(root, false, null) is { } row) Tree.Items.Add(row);
            if (selected is not null) selected.IsSelected = true;
            UpdateDetails(selected?.Tag as UsbTopology.Node);
            Tree.UpdateLayout();
            scroll?.ScrollToVerticalOffset(offset);
        }
        finally { _rendering = false; }
    }

    private void Selection_Changed(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_rendering || e.NewValue is not TreeViewItem { Tag: UsbTopology.Node node }) return;
        _selected = node.Key;
        UpdateDetails(node);
    }

    private static string ConnectorKey(string portKey) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(portKey.ToUpperInvariant())));

    // A name saved before the USB 2 and USB 3 halves were merged may sit on either half.
    private static IEnumerable<string> ConnectorKeys(UsbTopology.Node port) =>
        port.CompanionKey is null ? [ConnectorKey(port.Key)] : [ConnectorKey(port.Key), ConnectorKey(port.CompanionKey)];

    private string? NameOf(UsbTopology.Node port) =>
        ConnectorKeys(port).Select(key => _connectorNames.GetValueOrDefault(key)).FirstOrDefault(name => name is not null);

    private void UpdateDetails(UsbTopology.Node? selected)
    {
        // A connector row stands for the port and what is plugged into it.
        Details.Text = selected is null ? L.Get("Devices:UsbSelectionHint")
            : string.Join(Environment.NewLine, new[] { selected.Details }.Concat(selected.Kind == "port"
                ? selected.Children.Select(child => $"{child.Label}: {child.Details.Replace(Environment.NewLine, " · ")}") : [])
                .Where(text => text.Length > 0));
        var port = _beforeConnection is not null ? _detectedPort
            : selected is { Kind: "port" } && (selected.IsOccupied || NameOf(selected) is not null) ? selected : null;
        if (_editingPort?.Key != port?.Key) ConnectorName.Text = port is null ? "" : NameOf(port) ?? "";
        _editingPort = port;
        MappingEditor.Visibility = port is null ? Visibility.Collapsed : Visibility.Visible;
        ForgetConnector.Visibility = port is not null && NameOf(port) is not null ? Visibility.Visible : Visibility.Collapsed;
        Identify.Content = L.Get(_beforeConnection is null ? "Devices:UsbIdentify" : "Devices:UsbCancelIdentify");
        MappingStatus.Text = _beforeConnection is null
            ? L.Get("Devices:UsbMappingHint")
            : _detectedPort is null ? L.Get("Devices:UsbConnectOne")
            : L.Format("Devices:UsbConnectorDetected", _detectedPort.Label, _detectedPort.Children.FirstOrDefault()?.Label ?? "");
    }

    private void Identify_Click(object sender, RoutedEventArgs e)
    {
        _beforeConnection = _beforeConnection is null ? _snapshot : null;
        _detectedPort = null;
        UpdateDetails(Find(_selected));
    }

    private async void ConfirmConnector_Click(object sender, RoutedEventArgs e)
    {
        var name = ConnectorName.Text.Trim();
        if (name.Length == 0)
        {
            MappingStatus.Text = L.Get("Devices:UsbConnectorNameRequired");
            ConnectorName.Focus();
            return;
        }
        await SaveConnectorAsync(name);
    }

    private async void ForgetConnector_Click(object sender, RoutedEventArgs e) => await SaveConnectorAsync(null);

    private async Task SaveConnectorAsync(string? name)
    {
        if (_scanning || _editingPort is not { } port) return;
        var updated = new Dictionary<string, string>(_connectorNames);
        foreach (var key in ConnectorKeys(port)) updated.Remove(key);
        if (name is not null) updated[ConnectorKey(port.Key)] = name;
        try
        {
            JsonStore.Save(_mappingPath, updated);
            _connectorNames = updated;
            _selected = port.Key;
            _beforeConnection = null;
            _detectedPort = null;
            Render();
            MappingStatus.Text = L.Get(name is null ? "Devices:UsbConnectorForgotten" : "Devices:UsbConnectorConfirmed");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("UI:UnexpectedErrorTitle"), ex.Message);
        }
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e) => Render();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();
    private async void ReportReading_Click(object sender, RoutedEventArgs e) =>
        await ReadingReportDialog.ExportAsync((Button)sender, "USB-Topology", _snapshot?.ExportData());

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot is not { } snapshot) return;
        var dialog = new SaveFileDialog { FileName = $"TweakHub-USB-{snapshot.Captured:yyyyMMdd-HHmm}.json", Filter = "JSON (*.json)|*.json" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try { await File.WriteAllTextAsync(dialog.FileName, snapshot.Export()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Security:ExportFailedTitle"), ex.Message); }
    }
}
