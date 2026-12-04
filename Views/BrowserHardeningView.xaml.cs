using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using TweakHub.Localization;
using TweakHub.Models;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

public sealed record BrowserExtensionRow(ChromiumBrowser Browser, BrowserExtension Extension, ExtensionState State)
{
    public string StateText => L.Get(State switch
    {
        ExtensionState.InstalledByTweakHub => "Security:BrowserExtByTweakHub",
        ExtensionState.ManagedElsewhere => "Security:BrowserExtElsewhere",
        _ => "Security:BrowserExtNotInstalled"
    });
    public bool CanInstall => Browser.UsesWebStore && State == ExtensionState.NotInstalled;
    public bool CanRemove => State == ExtensionState.InstalledByTweakHub;
    public string PageLabel => L.Get(Browser.UsesWebStore ? "Security:BrowserExtStore" : "Security:BrowserExtProject");
}

public sealed record BrowserRow(ChromiumBrowser Browser, IReadOnlyList<BrowserExtensionRow> Extensions)
{
    public Visibility ManualVisibility => Browser.UsesWebStore ? Visibility.Collapsed : Visibility.Visible;
}

public sealed record BrowserPolicyRow(PerformanceTweak Tweak)
{
    public string StateText => L.Get(Tweak.IsEnabled ? "Security:BrowserPolicyApplied"
        : Tweak.IsPartiallyApplied ? "Security:BrowserPolicyPartial" : "Security:BrowserPolicyNotApplied");
    public bool CanRestore => TweakService.HasBackup(Tweak);
}

public partial class BrowserHardeningView : UserControl
{
    public BrowserHardeningView()
    {
        InitializeComponent();
        Loaded += async (_, _) => { if (BrowserList.ItemsSource is null) await RefreshAsync(); };
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        ContentPanel.IsEnabled = false;
        StatusText.Text = L.Get("Devices:Scanning");
        try
        {
            var browsers = await Task.Run(() => BrowserHardeningService.Detect()
                .Select(browser => new BrowserRow(browser, BrowserHardeningService.Extensions
                    .Select(extension => new BrowserExtensionRow(browser, extension, BrowserHardeningService.GetState(browser, extension)))
                    .ToList()))
                .ToList());
            BrowserList.ItemsSource = browsers;
            await TweakService.Instance.LoadWithStatesAsync();
            PolicyList.ItemsSource = TweakService.Instance.TweakCategories.SelectMany(category => category.Tweaks)
                .Where(tweak => tweak.Id.StartsWith("browser_", StringComparison.Ordinal))
                .Select(tweak => new BrowserPolicyRow(tweak)).ToList();
            StatusText.Text = browsers.Count == 0 ? L.Get("Security:BrowsersNone") : string.Empty;
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { ContentPanel.IsEnabled = true; }
    }

    private async void Extension_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: BrowserExtensionRow row, Tag: string action }) return;
        var owner = Window.GetWindow(this);
        if (action == "Page")
        {
            try
            {
                // The store page opens in the browser being set up; the project page in the default browser.
                Process.Start(row.Browser.UsesWebStore
                    ? new ProcessStartInfo(row.Browser.ExePath, BrowserHardeningService.StoreUrl(row.Browser, row.Extension))
                    : new ProcessStartInfo(row.Extension.HomeUrl) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex) { await AppDialog.ShowErrorAsync(owner, row.Browser.Name, ex.Message); }
            return;
        }

        var install = action == "Install";
        var message = install
            ? L.Format("Security:BrowserInstallConfirm", row.Extension.Name, row.Browser.Name,
                $"{BrowserHardeningService.ForcelistKey(row.Browser)}\n{BrowserHardeningService.Entry(row.Browser, row.Extension)}")
            : L.Format("Security:BrowserRemoveConfirm", row.Extension.Name, row.Browser.Name);
        if (!await AppDialog.ConfirmAsync(owner, L.Get("Security:BrowsersTitle"), message,
                L.Get(install ? "Security:BrowserExtInstall" : "Security:BrowserExtRemove"), L.Get("UI:Cancel"))) return;
        ContentPanel.IsEnabled = false;
        try
        {
            var done = install
                ? await BrowserHardeningService.InstallAsync(row.Browser, row.Extension)
                : await BrowserHardeningService.RemoveAsync(row.Browser, row.Extension);
            if (!done) await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), L.Get("Security:BrowserActionFailed"));
        }
        catch (Exception ex) { await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), ex.Message); }
        finally { await RefreshAsync(); }
    }

    private async void Policy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: BrowserPolicyRow row, Tag: string action }) return;
        var owner = Window.GetWindow(this);
        var apply = action == "Apply";
        var preview = string.Join("\n", TweakService.GetCompositeRegistryChanges(row.Tweak.Id).Select(change => change.ToRegCommand()));
        if (!await AppDialog.ConfirmAsync(owner, row.Tweak.Name,
                apply ? L.Format("Security:BrowserPolicyConfirm", row.Tweak.Description, preview) : row.Tweak.Description,
                L.Get(apply ? "Tweaks:Apply" : "Devices:RestoreOriginal"), L.Get("UI:Cancel"))) return;
        ContentPanel.IsEnabled = false;
        try
        {
            if (!await TweakService.Instance.ApplyTweakAsync(row.Tweak, apply))
                await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), L.Get("Security:BrowserActionFailed"));
        }
        catch (Exception ex) { await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), ex.Message); }
        finally { await RefreshAsync(); }
    }
}
