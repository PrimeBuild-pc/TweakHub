using System.Windows;
using System.Windows.Controls;

namespace TweakHub.Views;

public partial class DevicesPage : Page
{
    public DevicesPage()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            // The driver settings make sense only with that maker's graphics card.
            if (await Task.Run(Services.NvidiaSettingsService.HasNvidiaGpu)) NvidiaTab.Visibility = Visibility.Visible;
            if ((await Task.Run(() => Services.SetupHardware.Current)).Amd) AmdTab.Visibility = Visibility.Visible;
            if (!DeviceList.HasScanned) await DeviceList.ScanAsync();
        };
    }

    internal void OpenStorage() => (Tabs.SelectedItem, WindowsTabs.SelectedItem) = (WindowsTab, StorageTab);
    internal void OpenLinks() => Tabs.SelectedItem = LinksTab;

    private void InputTests_Click(object sender, RoutedEventArgs e) =>
        new Dialogs.InputWorkshopWindow(Window.GetWindow(this)).ShowDialog();

    private async void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Also handles the nested groups. Each control reacts only to its own selection, not to one bubbling up.
        if (!ReferenceEquals(e.OriginalSource, sender) || ((TabControl)sender).SelectedItem is not TabItem tab) return;
        // Create each editor on first use, then keep its selection and controls between visits.
        switch (tab.Name)
        {
            case nameof(DriversTab):
                await LoadDriverTabAsync();
                break;
            case nameof(InterruptsTab):
            case nameof(AffinityTab):
                // Refresh on selection to reflect changes made in either editor.
                var interrupts = (InterruptView)(tab.Content ??= new InterruptView { AffinityOnly = tab == AffinityTab });
                await interrupts.ScanAsync();
                break;
            case nameof(UsbTab) when tab.Content is null:
                var usb = new UsbInputView();
                tab.Content = usb;
                await usb.ScanAsync();
                break;
            case nameof(UsbTopologyTab) when tab.Content is null:
                tab.Content = new UsbTopologyView();
                break;
            case nameof(LinksTab) when tab.Content is null:
                var links = new LinkCheckView();
                tab.Content = links;
                await links.ScanAsync();
                break;
            case nameof(NvidiaTab):
                // Read again on every visit: the NVIDIA Control Panel can change the same settings.
                await ((NvidiaSettingsView)(tab.Content ??= new NvidiaSettingsView())).ScanAsync();
                break;
            case nameof(AmdTab):
                await ((AmdSettingsView)(tab.Content ??= new AmdSettingsView())).ScanAsync();
                break;
            case nameof(ChecksTab) when tab.Content is null:
                var checks = new TweakCheckView();
                tab.Content = checks;
                await checks.ScanAsync(elevated: false);
                break;
            case nameof(StorageTab) when tab.Content is null:
                tab.Content = new WindowsInventoryView(WindowsInventoryKind.Storage);
                break;
            case nameof(GraphicsTab) or nameof(AppsTab) when tab.Content is null:
                var inventory = new WindowsInventoryView(tab == GraphicsTab ? WindowsInventoryKind.Graphics : WindowsInventoryKind.Apps);
                tab.Content = inventory;
                await inventory.RefreshAsync();
                break;
        }
    }

    private async void DriverTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, DriverTabs) && Tabs?.SelectedItem == DriversTab)
            await LoadDriverTabAsync();
    }

    private async Task LoadDriverTabAsync()
    {
        if (DriverTabs.SelectedItem == DriverStoreTab)
        {
            var store = (DriverStoreView)(DriverStoreTab.Content ??= new DriverStoreView());
            store.LoadBackups();
        }
        else if (DriverTabs.SelectedItem == MissingDriversTab && MissingDriversTab.Content is null)
        {
            var missing = new MissingDriversView();
            MissingDriversTab.Content = missing;
            await missing.ScanAsync();
        }
    }
}
