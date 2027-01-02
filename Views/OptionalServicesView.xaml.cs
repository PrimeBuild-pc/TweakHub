using System.Windows;
using System.Windows.Controls;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

public partial class OptionalServicesView : UserControl
{
    public OptionalServicesView()
    {
        InitializeComponent();
        // Loaded fires on every tab switch: scan once (again after a failed scan, or when the Windows Search tweak
        // was applied or restored elsewhere); Refresh reads fresh data.
        Loaded += async (_, _) => { if (ServicesList.ItemsSource is null || _searchSaved != OptionalServicesService.SearchSaved) await RefreshAsync(); };
    }

    private bool _searchSaved;

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        ContentPanel.IsEnabled = false;
        StatusText.Text = L.Get("Devices:Scanning");
        _searchSaved = OptionalServicesService.SearchSaved;
        try
        {
            // Suggested ones first.
            ServicesList.ItemsSource = (await OptionalServicesService.Instance.ScanAsync()).OrderByDescending(service => service.Suggested).ToList();
            StatusText.Text = L.Get("Maintenance:ServicesNoStop");
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { ContentPanel.IsEnabled = true; }
    }

    private async void Change_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: OptionalService service, Tag: string action }) return;
        int? mode = action == "Restore" ? null : int.Parse(action, System.Globalization.CultureInfo.InvariantCulture);
        Undo.Hide();
        ContentPanel.IsEnabled = false;
        try
        {
            // The list may be old: decide on what the service has now.
            service = (await OptionalServicesService.Instance.ScanAsync()).Single(item => item.Name == service.Name);
            if (service.Start == mode) return;
            if (service.Name == OptionalServicesService.Search) { await ChangeSearchAsync(service, mode); return; }
            var undo = OptionalServicesService.UndoOf(service, mode, service.Managed, service.CanChange);
            if ((!undo.Exact || (mode == 4 && OptionalServicesService.DisableOnly(service.Name)) || (mode is not null && service.Suggested)) && !await ConfirmAsync(
                    L.Format("Maintenance:ServiceConfirm", service.Name, (service.Explanation + "\n" + service.Suggestion).TrimEnd(),
                        mode is null ? L.Get("Devices:RestoreOriginal") : L.Get(mode == 3 ? "Maintenance:Manual" : "Maintenance:Disabled")))) return;
            if (await SetModeAsync(service, mode) && undo.Exact)
                Undo.Show(await DescribeAsync(service.Name), async () =>
                {
                    ContentPanel.IsEnabled = false;
                    try { if (await SetModeAsync(service, undo.Mode)) Undo.Show(await DescribeAsync(service.Name), undo: null); }
                    finally { await RefreshAsync(); }
                });
        }
        catch (Exception ex)
        {
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:ApplyFailedTitle"), ex.Message);
        }
        finally { await RefreshAsync(); }
    }

    private Task<bool> ConfirmAsync(string message) => AppDialog.ConfirmAsync(Window.GetWindow(this),
        L.Get("Maintenance:ServicesTitle"), message, L.Get("Tweaks:Apply"), L.Get("UI:Cancel"));

    // The same change as the Windows Search tweak, through the tweak: one backup, and both screens agree.
    private async Task ChangeSearchAsync(OptionalService service, int? mode)
    {
        var disable = mode is not null;
        if (disable ? mode != 4 || !service.CanChange : !service.Managed) return;
        if (disable && !await ConfirmAsync(L.Format("Maintenance:ServiceConfirmSearch", service.Explanation))) return;
        if (await ApplySearchAsync(disable) && disable)
            Undo.Show(await DescribeAsync(service.Name), async () =>
            {
                ContentPanel.IsEnabled = false;
                try { if (await ApplySearchAsync(false)) Undo.Show(await DescribeAsync(service.Name), undo: null); }
                finally { await RefreshAsync(); }
            });
    }

    private async Task<bool> ApplySearchAsync(bool disable)
    {
        var tweak = TweakService.Instance.TweakCategories.SelectMany(category => category.Tweaks).Single(item => item.Id == "disable_windows_search");
        var error = await TweakService.Instance.ApplyTweakWithDetailsAsync(tweak, disable);
        if (error is not null) await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:ApplyFailedTitle"), error);
        return error is null;
    }

    private async Task<bool> SetModeAsync(OptionalService service, int? mode)
    {
        var done = await OptionalServicesService.Instance.SetModeAsync(service, mode);
        if (!done) await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:ApplyFailedTitle"), L.Get("Maintenance:ServiceFailed"));
        return done;
    }

    private static async Task<string> DescribeAsync(string name) =>
        $"{name}: {(await OptionalServicesService.Instance.ScanAsync()).Single(service => service.Name == name).ModeText}";
}
