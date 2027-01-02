using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using ModernWpf.Controls;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

/// <summary>Switches for the NVIDIA App's automatic features and usage data; hidden where there is nothing to switch.</summary>
public partial class NvidiaAppPanel : UserControl
{
    internal sealed record Option(NvidiaAppFeature Feature)
    {
        public bool IsOn { get; set; }
        public string Name => L.Get($"Devices:NvidiaApp{Feature}Name");
        public string Description => L.Get($"Devices:NvidiaApp{Feature}Explain");
    }

    private readonly NvidiaAppSettingsService _service;

    public NvidiaAppPanel() : this(NvidiaAppSettingsService.Instance) { }

    internal NvidiaAppPanel(NvidiaAppSettingsService service)
    {
        _service = service;
        InitializeComponent();
        Loaded += async (_, _) => await ShowAsync();
    }

    private async Task ShowAsync()
    {
        try
        {
            var options = await Task.Run(() => Enum.GetValues<NvidiaAppFeature>()
                .Select(feature => (feature, on: _service.Read(feature)))
                .Where(item => item.on is not null)
                .Select(item => new Option(item.feature) { IsOn = item.on!.Value }).ToList());
            OptionList.ItemsSource = options;
            Visibility = options.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            Visibility = Visibility.Collapsed; // unreadable: nothing can be offered
        }
    }

    private async void Option_Toggled(object sender, RoutedEventArgs e)
    {
        // Also raised when the binding first sets the switch.
        if (sender is not ToggleSwitch { Tag: Option option } toggle || toggle.IsOn == option.IsOn) return;
        try
        {
            _service.Write(option.Feature, toggle.IsOn);
            // The list is not rebuilt after a change that worked: the switch keeps the keyboard focus.
            option.IsOn = toggle.IsOn;
            RestartText.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:NvidiaAppTitle"), ex.Message);
            await ShowAsync();
        }
    }
}
