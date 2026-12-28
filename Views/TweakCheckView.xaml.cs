using System.IO;
using System.Windows;
using System.Windows.Controls;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

public partial class TweakCheckView : UserControl
{
    private bool _elevated;

    public TweakCheckView() => InitializeComponent();

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync(_elevated);

    private async void ElevatedScan_Click(object sender, RoutedEventArgs e) => await ScanAsync(elevated: true);

    public async Task ScanAsync(bool elevated)
    {
        _elevated |= elevated;
        ScanButton.IsEnabled = ElevatedScanButton.IsEnabled = false;
        Loading.Show(L.Get("Devices:LoadingChecks"));
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
            var checks = await TweakCheckService.Instance.ScanAsync(elevated);
            var favorites = UserDataService.Instance.LoadFavoriteTweaks();
            foreach (var check in checks) check.IsFavorite = favorites.Contains(FavoriteKey(check));
            ChecksList.ItemsSource = checks.OrderByDescending(check => check.IsFavorite).ToList();
            SummaryText.Text = L.Format("Devices:ChecksSummary", checks.Count, checks.Count(check => check.Status == TweakCheckStatus.Flagged));
            if (checks.Count(check => check.Status == TweakCheckStatus.Review) is > 0 and var review)
                SummaryText.Text += " " + L.Format("Devices:ChecksReviewSummary", review);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException)
        {
            ErrorText.Text = L.Format("Devices:ScanFailed", ex.Message);
            ErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            Loading.Hide();
            ScanButton.IsEnabled = ElevatedScanButton.IsEnabled = true;
        }
    }

    // Shares favorite-tweaks.json with Registry tweaks, so profiles export it; reloaded so neither page overwrites the other.
    internal static string FavoriteKey(TweakCheck check) => $"check:{check.Id}";

    private async void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TweakCheck check }) return;
        var favorites = UserDataService.Instance.LoadFavoriteTweaks();
        if (!check.IsFavorite) favorites.Add(FavoriteKey(check)); else favorites.Remove(FavoriteKey(check));
        try
        {
            UserDataService.Instance.SaveFavoriteTweaks(favorites);
            check.IsFavorite = !check.IsFavorite;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:ApplyFailedTitle"), ex.Message);
        }
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TweakCheck check }) check.IsPreviewVisible = !check.IsPreviewVisible;
    }

    private async void Repair_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TweakCheck check } button) return;
        if (check.Items.Count > 0 && !check.Items.Any(item => item.IsSelected))
        {
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), check.Title, L.Get("Devices:CheckSelectFirst"));
            return;
        }
        var message = L.Format("Devices:RepairConfirmMessage", check.Title);
        if (check.Items.Count > 0) message += "\n\n" + string.Join("\n", check.Items.Where(item => item.IsSelected).Select(item => $"• {item.Name}"));
        else if (check.Repair.Count == 0) message += "\n\n" + L.Get("Devices:RepairNoUndo");
        if (check.ChangesBootOptions) message += "\n\n" + L.Get("Devices:RepairBitLockerNote");
        // Undo appears in the row right after the repair, and is exact when no older backup exists.
        // A list of items or a change to the boot options is always confirmed first.
        var undoable = check.Items.Count == 0 && !check.ChangesBootOptions && check.Repair.Count > 0 && !check.CanUndo;
        if (!undoable && !await AppDialog.ConfirmAsync(Window.GetWindow(this), L.Get("Devices:RepairConfirmTitle"), message,
                L.Get("Devices:Repair"), L.Get("Tools:Cancel"))) return;

        button.IsEnabled = false;
        var result = await TweakCheckService.Instance.RepairAsync(check);
        if (!result.Success)
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:ApplyFailedTitle"),
                string.IsNullOrWhiteSpace(result.Error) ? L.Get("Devices:ApplyFailedMessage") : result.Error.Trim());
        else if (check.RequiresRestart)
            await AppDialog.ShowRestartRequiredAsync(Window.GetWindow(this), check.Title);
        await ScanAsync(_elevated);
    }

    private async void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TweakCheck check } button) return;
        button.IsEnabled = false;
        if (!await TweakCheckService.Instance.UndoAsync(check))
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:ApplyFailedTitle"), L.Get("Devices:ApplyFailedMessage"));
        else if (check.RequiresRestart)
            await AppDialog.ShowRestartRequiredAsync(Window.GetWindow(this), check.Title);
        await ScanAsync(_elevated);
    }
}
