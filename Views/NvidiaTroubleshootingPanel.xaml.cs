using System.Windows;
using System.Windows.Controls;
using ToggleSwitch = ModernWpf.Controls.ToggleSwitch;
using TweakHub.Models;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

/// <summary>Display and driver fixes for people who have the problem; see <see cref="TroubleshootingFixes"/>.</summary>
public partial class NvidiaTroubleshootingPanel : UserControl
{
    public NvidiaTroubleshootingPanel()
    {
        InitializeComponent();
        Loaded += Panel_Loaded;
    }

    private async void Panel_Loaded(object sender, RoutedEventArgs e)
    {
        var service = TweakService.Instance;
        if (service.TweakCategories.Count == 0) service.LoadTweaks();
        try
        {
            // Read again each time: Tweak Check and Restore all change the same values from other pages.
            foreach (var fix in service.TroubleshootingTweaks) await service.RefreshTweakStateAsync(fix);
            FixList.ItemsSource = service.TroubleshootingTweaks;
        }
        catch (Exception ex)
        {
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), Localization.L.Get("Devices:TroubleshootingTitle"), ex.Message);
        }
    }

    private async void Documentation_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try
        {
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), Localization.L.Get("Tweaks:DetailDocumentation"),
                Localization.L.Format("Repair:LinkError", e.Uri.AbsoluteUri));
        }
    }

    private async void Fix_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch toggle || toggle.Tag is not PerformanceTweak fix
            || !RegistryTweaksPage.IsUserToggle(toggle.IsKeyboardFocusWithin, toggle.IsEnabled)) return;

        var target = toggle.IsOn;
        // Disabled while it applies, so the state written back below is not taken for another click.
        toggle.IsEnabled = false;
        try
        {
            var error = await TweakService.Instance.ApplyTweakWithDetailsAsync(fix, target);
            if (error is null) return;
            await TweakService.Instance.RefreshTweakStateAsync(fix);
            toggle.IsOn = fix.IsEnabled;
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), fix.Name, error);
        }
        catch (Exception ex)
        {
            toggle.IsOn = !target;
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), fix.Name, ex.Message);
        }
        finally
        {
            toggle.IsEnabled = true;
        }
    }
}
