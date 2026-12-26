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
        // Loaded fires on every tab switch: scan once (again only after a failed scan); Refresh reads fresh data.
        Loaded += async (_, _) => { if (ServicesList.ItemsSource is null) await RefreshAsync(); };
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        ContentPanel.IsEnabled = false;
        StatusText.Text = L.Get("Devices:Scanning");
        try
        {
            ServicesList.ItemsSource = await OptionalServicesService.Instance.ScanAsync();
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
            var undo = OptionalServicesService.UndoOf(service, mode, service.Managed, service.CanChange);
            if (!undo.Exact && !await AppDialog.ConfirmAsync(Window.GetWindow(this), L.Get("Maintenance:ServicesTitle"),
                    L.Format("Maintenance:ServiceConfirm", service.Name, service.Explanation,
                        mode is null ? L.Get("Devices:RestoreOriginal") : L.Get(mode == 3 ? "Maintenance:Manual" : "Maintenance:Disabled")),
                    L.Get("Tweaks:Apply"), L.Get("UI:Cancel"))) return;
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

    private async Task<bool> SetModeAsync(OptionalService service, int? mode)
    {
        var done = await OptionalServicesService.Instance.SetModeAsync(service, mode);
        if (!done) await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:ApplyFailedTitle"), L.Get("Maintenance:ServiceFailed"));
        return done;
    }

    private static async Task<string> DescribeAsync(string name) =>
        $"{name}: {(await OptionalServicesService.Instance.ScanAsync()).Single(service => service.Name == name).ModeText}";
}
