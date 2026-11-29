using System.IO;
using System.Windows;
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
    private bool _scanning, _pending;
    private readonly Dictionary<string, bool> _expansion = new(StringComparer.OrdinalIgnoreCase);
    private string? _selected;
    private bool _rendering;

    public UsbTopologyView()
    {
        InitializeComponent();
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await RefreshAsync(); };
        Loaded += async (_, _) =>
        {
            _window = PresentationSource.FromVisual(this) as HwndSource;
            _window?.AddHook(Message);
            await RefreshAsync();
        };
        Unloaded += (_, _) => { _window?.RemoveHook(Message); _window = null; _debounce.Stop(); };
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
                    Render();
                    Summary.Text = L.Format("Devices:UsbTopologySummary", snapshot.Controllers);
                }
                catch (Exception ex) { Summary.Text = ex.Message; }
            } while (_pending && IsLoaded);
        }
        finally { _scanning = false; }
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
        var query = Filter.Text.Trim();
        var scroll = ScrollOf(Tree);
        var offset = scroll?.VerticalOffset ?? 0;
        TreeViewItem? selected = null;
        TreeViewItem? Item(UsbTopology.Node node, bool showChildren)
        {
            bool match = showChildren || node.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase);
            var row = new TreeViewItem { Header = node.Label, Tag = node };
            foreach (var child in node.Children)
                if (Item(child, match) is { } item) row.Items.Add(item);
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
            foreach (var root in _snapshot.Roots)
                if (Item(root, false) is { } row) Tree.Items.Add(row);
            if (selected is not null) selected.IsSelected = true;
            Details.Text = selected?.Tag is UsbTopology.Node n ? n.Details : L.Get("Devices:UsbSelectionHint");
            Tree.UpdateLayout();
            scroll?.ScrollToVerticalOffset(offset);
        }
        finally { _rendering = false; }
    }

    private void Selection_Changed(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_rendering || e.NewValue is not TreeViewItem { Tag: UsbTopology.Node node }) return;
        _selected = node.Key;
        Details.Text = node.Details;
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e) => Render();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();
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
