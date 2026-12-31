using System.Windows;
using System.Windows.Controls;
using TweakHub.Services;

namespace TweakHub.Views;

/// <summary>Global AMD driver settings, the driver's background software and the shared display fixes.</summary>
public partial class AmdSettingsView : UserControl
{
    internal const string SlimmerName = "Radeon Software Slimmer"; // its name in the External Tools catalogue

    public AmdSettingsView() : this(AmdSettingsService.Instance) { }

    internal AmdSettingsView(IDriverSettings service)
    {
        InitializeComponent();
        Cards.Service = service;
    }

    public Task ScanAsync() => Cards.ScanAsync();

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
