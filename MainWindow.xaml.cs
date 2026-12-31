using System.Windows;
using ModernWpf.Controls;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views;

namespace TweakHub;

public partial class MainWindow : Window
{
    private bool _startupChecksStarted;
    // Sections keep their state between visits.
    private readonly Dictionary<string, System.Windows.Controls.Page> _pages = new();

    public MainWindow()
    {
        InitializeComponent();
        if (!PowerPlanService.IsLaptop) Navigation.MenuItems.Remove(BatteryItem);
        // 1400x900 is taller than a 1366x768 laptop screen: centred, the title bar would open above the screen edge.
        // shortcut: fits the primary monitor's work area, where CenterScreen usually opens it.
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Loaded += MainWindow_Loaded;
        // Cached pages need no journal: drop it so visited pages are not held twice.
        MainFrame.Navigated += (_, _) => { while (MainFrame.CanGoBack) MainFrame.RemoveBackEntry(); };
        // With a custom chrome a maximized window overhangs the screen by its frame: pad it back in.
        // shortcut: frame metrics come from the primary monitor (verified on two same-DPI monitors); compute per monitor if a mixed-DPI setup overhangs.
        StateChanged += (_, _) => RootGrid.Margin = WindowState == WindowState.Maximized
            ? new Thickness(SystemParameters.WindowNonClientFrameThickness.Left, SystemParameters.WindowNonClientFrameThickness.Left,
                SystemParameters.WindowNonClientFrameThickness.Right, SystemParameters.WindowNonClientFrameThickness.Bottom)
            : new Thickness(0);
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        // ModernWpf captions its built-in settings item in its own language, not the one chosen in TweakHub.
        if (Navigation.SettingsItem is NavigationViewItem settings)
        {
            settings.Content = settings.ToolTip = L.Get("MainWindowAbout");
            System.Windows.Automation.AutomationProperties.SetName(settings, L.Get("MainWindowAbout"));
        }

        // Only collapse: opening the pane while the window is narrow would pop the overlay pane open.
        if (UserDataService.Instance.LoadAppearance().NavigationPaneCollapsed) Navigation.IsPaneOpen = false;
        _registryBadgeAdorner = new IconBadgeAdorner(RegistryTweaksItem);
        System.Windows.Documents.AdornerLayer.GetAdornerLayer(RegistryTweaksItem)?.Add(_registryBadgeAdorner);
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(NavigationView.IsPaneOpenProperty, typeof(NavigationView))
            .AddValueChanged(Navigation, (_, _) => OnPaneToggled());
        OnPaneToggled();
        SelectSection(App.StartupPlaybookId is null ? RegistryTweaksItem : AutomatedScriptsItem);
    }

    private IconBadgeAdorner? _registryBadgeAdorner;

    private void OnPaneToggled()
    {
        var open = Navigation.IsPaneOpen;
        // The collapsed pane clips item content, so the badge moves onto the icon's corner.
        var grid = (System.Windows.Controls.Grid)RegistryTweaksItem.Content;
        if (open && _registryBadgeAdorner?.Badge is not null)
        {
            _registryBadgeAdorner.Badge = null;
            RegistryTweaksBadge.Margin = new Thickness(10, 0, 0, 0);
            grid.Children.Add(RegistryTweaksBadge);
        }
        else if (!open && _registryBadgeAdorner is { Badge: null })
        {
            grid.Children.Remove(RegistryTweaksBadge);
            RegistryTweaksBadge.Margin = new Thickness(0);
            _registryBadgeAdorner.Badge = RegistryTweaksBadge;
        }

        // ModernWpf relabels its toggle in the system language after the change, so label it once that is done.
        Dispatcher.BeginInvoke(() =>
        {
            if (Navigation.Template?.FindName("TogglePaneButton", Navigation) is not FrameworkElement toggle) return;
            var label = L.Get(Navigation.IsPaneOpen ? "MainWindowCollapseMenu" : "MainWindowExpandMenu");
            toggle.ToolTip = label;
            System.Windows.Automation.AutomationProperties.SetName(toggle, label);
        }, System.Windows.Threading.DispatcherPriority.Background);

        // Only the docked (Expanded) pane is a user choice; Compact and Minimal close it on their own.
        if (Navigation.DisplayMode != NavigationViewDisplayMode.Expanded) return;
        var appearance = UserDataService.Instance.LoadAppearance();
        if (appearance.NavigationPaneCollapsed == !open) return;
        appearance.NavigationPaneCollapsed = !open;
        try { UserDataService.Instance.SaveAppearance(appearance); }
        catch { } // a preference that fails to save only reverts on the next start
    }

    // shortcut: the adorner is not clipped by the pane's scroll viewer; clip it if the menu ever scrolls at the minimum height.
    private sealed class IconBadgeAdorner(UIElement item) : System.Windows.Documents.Adorner(item)
    {
        private FrameworkElement? _badge;
        public FrameworkElement? Badge
        {
            get => _badge;
            set
            {
                if (_badge is not null) RemoveVisualChild(_badge);
                _badge = value;
                if (_badge is not null) AddVisualChild(_badge);
                InvalidateMeasure();
            }
        }

        protected override int VisualChildrenCount => _badge is null ? 0 : 1;
        protected override System.Windows.Media.Visual GetVisualChild(int index) => _badge!;
        protected override Size MeasureOverride(Size constraint)
        {
            _badge?.Measure(constraint);
            return base.MeasureOverride(constraint);
        }
        protected override Size ArrangeOverride(Size finalSize)
        {
            _badge?.Arrange(new Rect(new Point(26, 2), _badge.DesiredSize));
            return finalSize;
        }
    }

    internal static async Task<bool> RunPackageOperationAsync(Window? owner, Func<Task<bool>> operation)
    {
        if (owner?.Content is not UIElement content) return await RunAsync();
        if (!content.IsEnabled) return false;
        void PreventClose(object? sender, System.ComponentModel.CancelEventArgs e) => e.Cancel = true;
        owner.Closing += PreventClose;
        content.SetCurrentValue(IsEnabledProperty, false);
        try { return await RunAsync(); }
        finally
        {
            owner.Closing -= PreventClose;
            content.SetCurrentValue(IsEnabledProperty, true);
        }

        async Task<bool> RunAsync()
        {
            try
            {
                if (ToolDownloadService.IsWingetBusy)
                    throw new WingetWaitException(L.Get("Tools:WingetStillRunning"));
                return await operation();
            }
            catch (WingetWaitException ex)
            {
                if (owner is { IsVisible: true })
                    await Views.Dialogs.AppDialog.ShowWarningAsync(owner, "WinGet", ex.Message);
                return false;
            }
        }
    }

    // The first page calls this when its startup dialogs or playbook have finished.
    internal async Task RunDeferredStartupChecksAsync()
    {
        if (_startupChecksStarted) return;
        _startupChecksStarted = true;
        await Task.Delay(1000);
        if (!IsVisible) return;
        await UpdateService.Instance.CheckAndPromptAsync(this, showNoUpdate: false);
        // A driver update (often the GPU one) recreates the device key and drops the interrupt settings without a word.
        if (!IsVisible) return;
        var drifted = await Task.Run(InterruptService.DriftedDevices);
        if (!IsVisible || drifted.Count == 0) return;
        var devices = string.Join("\n", drifted.Select(drift => drift.Text));
        if (!await Views.Dialogs.AppDialog.ConfirmAsync(this, L.Get("Maintenance:LayoutResetTitle"),
                L.Format("Maintenance:LayoutResetMessage", devices), L.Get("Tweaks:RevertedTweaksReapply"), L.Get("UI:Later"),
                Views.Dialogs.DialogKind.Warning)) return;
        if (await InterruptService.Instance.ReapplyAsync(drifted))
            await Views.Dialogs.AppDialog.ShowRestartRequiredAsync(this, devices);
        else
            await Views.Dialogs.AppDialog.ShowErrorAsync(this, L.Get("Devices:ApplyFailedTitle"), L.Get("Devices:ApplyFailedMessage"));
    }

    private void Navigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected) Navigate("settings");
        else if (args.SelectedItemContainer is NavigationViewItem { Tag: string destination }) Navigate(destination);
    }

    private void Navigate(string destination)
    {
        if (!_pages.TryGetValue(destination, out var page))
        {
            _pages[destination] = page = destination switch
            {
                "tools" => new ExternalToolsPage(),
                "security" => new SecurityPage(),
                "startup" => new StartupPage(),
                "devices" => new DevicesPage(),
                "repair" => new RepairPage(),
                "power" => new PowerPlanPage(),
                "battery" => new BatteryPage(),
                "cleanup" => new CleanupPage(),
                "scripts" => new AutomatedScriptsPage(),
                "quick" => new QuickAccessPage(),
                "settings" => new AboutPage(),
                _ => new RegistryTweaksPage()
            };
        }
        // Frame stops property inheritance: without this, unstyled text stays black in the dark theme.
        page.SetResourceReference(Page.ForegroundProperty, "SystemControlForegroundBaseHighBrush");
        MainFrame.Navigate(page);
        if (destination == "registry") UpdateRegistryTweaksBadge();
    }

    /// <summary>Selects a section from inside another one, e.g. Security → System opening Startup.</summary>
    public System.Windows.Controls.Page ShowSection(string destination)
    {
        SelectSection(Navigation.MenuItems.OfType<NavigationViewItem>().First(item => (string)item.Tag == destination));
        return _pages[destination];
    }

    private void SelectSection(NavigationViewItem item)
    {
        if (!ReferenceEquals(Navigation.SelectedItem, item))
            Navigation.SelectedItem = item;
        else if (MainFrame.Content is null)
            Navigate((string)item.Tag);
    }

    /// <summary>After a profile import every other section must re-read its lists.</summary>
    public void ResetPages()
    {
        foreach (var key in _pages.Where(pair => pair.Value != MainFrame.Content).Select(pair => pair.Key).ToList())
            _pages.Remove(key);
    }

    public void UpdateRegistryTweaksBadge()
    {
        var activeCount = TweakService.Instance.TweakCategories
            .SelectMany(category => category.Tweaks)
            .Count(tweak => tweak.IsEnabled);
        RegistryTweaksBadge.Visibility = activeCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        RegistryTweaksBadgeText.Text = activeCount.ToString();
    }
}
