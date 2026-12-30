using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

/// <summary>Opt-in outbound blocking. Separate from tweaks: not scored, not in presets, bulk apply or playbooks.</summary>
public partial class OutboundFirewallView : UserControl
{
    private OutboundState? _state;

    public OutboundFirewallView()
    {
        InitializeComponent();
        // Reading needs administrator rights: only once the tab is really on screen, then on Refresh.
        IsVisibleChanged += async (_, e) => { if ((bool)e.NewValue && _state is null) await RefreshAsync(); };
    }

    private Window? Owner => Window.GetWindow(this);

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        ContentPanel.IsEnabled = false;
        StatusText.Text = L.Get("Devices:Scanning");
        try
        {
            _state = await OutboundFirewallService.Instance.GetStateAsync();
            StatusText.Text = L.Get(_state.Blocking
                ? (_state.RevertPending ? "Security:OutboundStatusPending" : "Security:OutboundStatusOn")
                : "Security:OutboundStatusOff");
            RefusalText.Text = _state.Refusal ?? string.Empty;
            RefusalText.Visibility = _state.Refusal is null ? Visibility.Collapsed : Visibility.Visible;
            EnableButton.IsEnabled = _state.Refusal is null && !_state.Blocking;
            // Only undo a block TweakHub set: without a backup the block belongs to someone else.
            DisableButton.IsEnabled = OutboundFirewallService.Instance.HasBackup;
            AppsList.ItemsSource = _state.Apps;
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { ContentPanel.IsEnabled = true; }
    }

    private async Task RunAsync(Func<Task> action)
    {
        ContentPanel.IsEnabled = false;
        try { await action(); }
        catch (Exception ex) { await AppDialog.ShowErrorAsync(Owner, L.Get("Devices:ApplyFailedTitle"), ex.Message); }
        finally { await RefreshAsync(); }
    }

    private async void Enable_Click(object sender, RoutedEventArgs e)
    {
        if (!await AppDialog.ConfirmAsync(Owner, L.Get("Security:OutboundTitle"), L.Get("Security:OutboundEnableConfirm"),
                L.Get("Security:OutboundEnable"), L.Get("UI:Cancel"), DialogKind.Warning)) return;
        await RunAsync(async () =>
        {
            await OutboundFirewallService.Instance.EnableAsync();
            var deadline = DateTime.Now.AddSeconds(OutboundFirewallService.RevertSeconds);
            // The SYSTEM task reverts at the deadline even if this dialog stays open or the app closes.
            var keep = await AppDialog.ConfirmAsync(Owner, L.Get("Security:OutboundKeepTitle"),
                L.Format("Security:OutboundKeepMessage", deadline.ToString("T", L.Culture)),
                L.Get("Security:OutboundKeep"), L.Get("Security:OutboundRevert"), DialogKind.Warning, topmost: true);
            if (!keep) await OutboundFirewallService.Instance.DisableAsync();
            else if (!await OutboundFirewallService.Instance.ConfirmAsync())
                await AppDialog.ShowWarningAsync(Owner, L.Get("Security:OutboundTitle"), L.Get("Security:OutboundAlreadyReverted"));
        });
    }

    private async void Disable_Click(object sender, RoutedEventArgs e) =>
        await RunAsync(OutboundFirewallService.Instance.DisableAsync);

    private async void AddApp_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = L.Get("Security:OutboundExeFilter"), CheckFileExists = true };
        if (dialog.ShowDialog(Owner) != true) return;
        await AllowAsync(dialog.FileName);
    }

    private async void AllowBlocked_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: BlockedApp app }) return;
        await AllowAsync(app.Path);
        BlockedList.ItemsSource = (BlockedList.ItemsSource as IEnumerable<BlockedApp>)?.Where(item => item != app).ToList();
    }

    private async Task AllowAsync(string path)
    {
        var warning = OutboundFirewallService.WarningFor(path, "Unknown");
        var message = L.Format("Security:OutboundAllowConfirm", path) + (warning is null ? string.Empty : "\n\n" + warning);
        if (!await AppDialog.ConfirmAsync(Owner, L.Get("Security:OutboundAllowedTitle"), message,
                L.Get("Security:OutboundAllow"), L.Get("UI:Cancel"), warning is null ? DialogKind.Info : DialogKind.Warning)) return;
        await RunAsync(() => OutboundFirewallService.Instance.AllowAsync(path));
    }

    private async void RemoveApp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: OutboundApp app }) return;
        await RunAsync(() => OutboundFirewallService.Instance.RemoveAsync(app.Path));
    }

    private async void LoadBlocked_Click(object sender, RoutedEventArgs e)
    {
        ContentPanel.IsEnabled = false;
        BlockedStatus.Text = L.Get("Devices:Scanning");
        try
        {
            var allowed = _state?.Apps.Select(app => app.Path).ToList() ?? [];
            var blocked = await OutboundFirewallService.Instance.GetBlockedAsync(allowed);
            BlockedList.ItemsSource = blocked;
            BlockedStatus.Text = blocked.Count == 0 ? L.Get("Security:OutboundBlockedNone") : string.Empty;
        }
        catch (Exception ex) { BlockedStatus.Text = ex.Message; }
        finally { ContentPanel.IsEnabled = true; }
    }
}
