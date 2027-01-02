using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

/// <summary>A few global NVIDIA driver settings: current and suggested value, applied one by one and restorable.</summary>
public partial class NvidiaSettingsView : UserControl
{
    internal const string InspectorName = "NVIDIA Profile Inspector"; // its name in the External Tools catalogue
    private const string ProfilesUrl = "https://discord.com/channels/1206415718728601600/1542162875270045757";
    private const string InviteUrl = "https://discord.gg/AkuAZMwnGY";

    public NvidiaSettingsView() : this(NvidiaSettingsService.Instance) { }

    internal NvidiaSettingsView(NvidiaSettingsService service)
    {
        InitializeComponent();
        Cards.Service = service;
    }

    public Task ScanAsync() => Cards.ScanAsync();

    private async void Profiles_SettingsChanged(object? sender, EventArgs e) => await ScanAsync();

    private async void Profiles_Click(object sender, RoutedEventArgs e) => await OpenLinkAsync(ProfilesUrl);
    private async void JoinDiscord_Click(object sender, RoutedEventArgs e) => await OpenLinkAsync(InviteUrl);

    private async Task OpenLinkAsync(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception ex) { await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:NvidiaTitle"), $"{ex.Message}\n{url}"); }
    }

    // External Tools already installs, updates and removes it with WinGet, so the button leads to its row there.
    private void Inspector_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main && main.ShowSection("tools") is ExternalToolsPage tools)
            tools.ShowTool(InspectorName);
    }
}
