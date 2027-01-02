using System.Windows;
using System.Windows.Controls;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

/// <summary>Global AMD driver settings, AMD Software's extras and background software, and the shared display fixes.</summary>
public partial class AmdSettingsView : UserControl
{
    internal const string SlimmerName = "Radeon Software Slimmer"; // its name in the External Tools catalogue

    public AmdSettingsView() : this(AmdSettingsService.Instance) { }

    internal AmdSettingsView(IDriverSettings service)
    {
        InitializeComponent();
        Cards.Service = service;
    }

    public async Task ScanAsync()
    {
        // Reads the registry, so not on the UI thread.
        QuietRestoreButton.IsEnabled = await Task.Run(() => AmdQuietService.CanRestore);
        await Cards.ScanAsync();
    }

    private async void Quiet_Click(object sender, RoutedEventArgs e) =>
        await QuietAsync("Devices:AmdQuietConfirm", "Devices:AmdQuietDone", AmdQuietService.ApplyAsync);

    private async void QuietRestore_Click(object sender, RoutedEventArgs e) =>
        await QuietAsync("Devices:AmdQuietRestoreConfirm", "Devices:AmdQuietRestored", AmdQuietService.RestoreAsync);

    private async Task QuietAsync(string confirmKey, string doneKey, Func<Task<string?>> change)
    {
        var owner = Window.GetWindow(this);
        var title = L.Get("Devices:AmdQuietTitle");
        if (!await AppDialog.ConfirmAsync(owner, title, L.Get(confirmKey), L.Get("Devices:Apply"), L.Get("Tools:Cancel"))) return;
        QuietButton.IsEnabled = QuietRestoreButton.IsEnabled = false;
        QuietStatus.Visibility = Visibility.Collapsed;
        try
        {
            if (await Task.Run(change) is { } error) await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), error);
            else (QuietStatus.Text, QuietStatus.Visibility) = (L.Get(doneKey), Visibility.Visible);
        }
        finally
        {
            QuietButton.IsEnabled = true;
            await ScanAsync(); // Super Resolution and Fluid Motion Frames change state when AMD Software closes
        }
    }

    // The Startup page already turns services and tasks off and back on, so the button only finds AMD's.
    private void Startup_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main && main.ShowSection("startup") is StartupPage startup) startup.Find("AMD");
    }

    private void Slimmer_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main && main.ShowSection("tools") is ExternalToolsPage tools) tools.ShowTool(SlimmerName);
    }
}
