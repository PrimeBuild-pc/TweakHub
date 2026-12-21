using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Views.Dialogs;

/// <summary>Asks which playback device and microphone to keep, so the audio functions that serve neither can be offered for disabling.</summary>
public partial class AudioPairDialog : Window
{
    private sealed record Item(string? Id, string Text);

    /// <summary>The pair to plan with; set when the dialog returns true. Null while cancelled.</summary>
    public AudioChoice? Choice { get; private set; }

    /// <param name="audio">Null when Windows could not report the audio devices: only "skip" and "cancel" remain.</param>
    internal AudioPairDialog(AudioState? audio, IReadOnlyList<PnpDeviceInfo> devices, AudioChoice? initial)
    {
        InitializeComponent();
        AutomationProperties.SetName(this, Title);
        if (audio is null)
        {
            MessageText.Text = L.Get("Devices:AudioPairUnknown");
            Choices.Visibility = Visibility.Collapsed;
            ConfirmButton.Visibility = Visibility.Collapsed;
            return;
        }
        MessageText.Text = L.Get("Devices:AudioPairMessage");
        List<Item> Items(bool capture)
        {
            var items = audio.Endpoints.Where(endpoint => endpoint.Capture == capture)
                .Select(endpoint => new Item(endpoint.Id, UnusedDevicePlanner.EndpointText(audio, endpoint.Id, devices))).ToList();
            // Playback needs a choice; the microphone may be none.
            if (capture) items.Insert(0, new Item(null, L.Get("Devices:AudioPairNone")));
            return items;
        }
        var outputs = Items(false);
        var mics = Items(true);
        OutputBox.ItemsSource = outputs;
        MicBox.ItemsSource = mics;
        OutputBox.SelectedItem = outputs.FirstOrDefault(item => item.Id is not null && string.Equals(item.Id, initial?.OutputId, StringComparison.OrdinalIgnoreCase));
        MicBox.SelectedItem = mics.FirstOrDefault(item => string.Equals(item.Id, initial?.MicId, StringComparison.OrdinalIgnoreCase));
        // No playback kept would make every output function a candidate: confirming needs one.
        ConfirmButton.IsEnabled = OutputBox.SelectedItem is not null;
        OutputBox.SelectionChanged += (_, _) => ConfirmButton.IsEnabled = OutputBox.SelectedItem is not null;
    }

    // A click that lands after the dialog closed (queued double click, Enter, UI Automation) would throw.
    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (!IsVisible || OutputBox.SelectedItem is not Item { Id: not null }) return;
        Choice = new((OutputBox.SelectedItem as Item)?.Id, (MicBox.SelectedItem as Item)?.Id, false);
        DialogResult = true;
    }

    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        if (!IsVisible) return;
        Choice = new(null, null, true);
        DialogResult = true;
    }

    private void Body_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not System.Windows.Controls.Primitives.Selector) DragMove();
    }
}
