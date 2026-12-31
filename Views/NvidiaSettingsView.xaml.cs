using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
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

    /// <summary>One setting on the page: what the driver reports, and whether its card is open.</summary>
    internal sealed class Card(NvidiaSettingState state) : INotifyPropertyChanged
    {
        private bool _isOpen;
        public event PropertyChangedEventHandler? PropertyChanged;
        public NvidiaSettingState State => state;
        public string HeaderName => $"{state.Name}. {state.CurrentText}";

        public bool IsOpen
        {
            get => _isOpen;
            set
            {
                if (_isOpen == value) return;
                _isOpen = value;
                PropertyChanged?.Invoke(this, new(nameof(IsOpen)));
            }
        }
    }

    private readonly NvidiaSettingsService _service;
    private List<Card> _cards = [];

    public NvidiaSettingsView() : this(NvidiaSettingsService.Instance) { }

    internal NvidiaSettingsView(NvidiaSettingsService service)
    {
        _service = service;
        InitializeComponent();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await ScanAsync();
    private async void Profiles_SettingsChanged(object? sender, EventArgs e) => await ScanAsync();

    public async Task ScanAsync()
    {
        ContentPanel.IsEnabled = false;
        string? problem = null;
        IReadOnlyList<NvidiaSettingState>? states = null;
        try
        {
            states = await Task.Run(_service.Read);
            if (states is null) problem = L.Get("Devices:NvidiaUnavailable");
        }
        catch (NvidiaDrsException ex) { problem = L.Format("Devices:NvidiaError", ex.Message); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { problem = ex.Message; } // the saved values cannot be read
        finally { ContentPanel.IsEnabled = true; }
        Show(states ?? []);
        ApplyButton.IsEnabled = states?.Any(state => state.CanApply) == true;
        StatusText.Text = problem ?? string.Empty;
        StatusText.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Show(IReadOnlyList<NvidiaSettingState> states)
    {
        // A rescan must not close the card the user is working in.
        var open = _cards.FirstOrDefault(card => card.IsOpen)?.State.Setting.Id;
        _cards = states.Select(state => new Card(state) { IsOpen = state.Setting.Id == open }).ToList();
        SettingsPanel.Children.Clear();
        foreach (var card in _cards)
        {
            card.PropertyChanged += (_, _) =>
            {
                if (card.IsOpen) foreach (var other in _cards.Where(other => other != card)) other.IsOpen = false;
            };
            SettingsPanel.Children.Add(Present(card, "CardTemplate"));
            var details = Present(card, "DetailsTemplate");
            details.SetBinding(VisibilityProperty, new Binding(nameof(Card.IsOpen)) { Source = card, Converter = (IValueConverter)Resources["BoolToVis"] });
            SettingsPanel.Children.Add(details);
        }

        ContentControl Present(Card card, string template) =>
            new() { Content = card, ContentTemplate = (DataTemplate)Resources[template], Focusable = false, IsTabStop = false };
    }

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

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        var chosen = _cards.Select(card => card.State).Where(state => state.IsSelected && state.CanApply).ToList();
        if (chosen.Count == 0)
        {
            await AppDialog.ShowAsync(Window.GetWindow(this), L.Get("Devices:NvidiaTitle"), L.Get("Devices:NvidiaSelectFirst"));
            return;
        }
        await ChangeAsync(chosen, L.Get("Devices:NvidiaApplyConfirm"), state => $"{state.ValueText(state.Current.Value)} → {state.ValueText(state.Setting.Target)}", _service.Apply);
    }

    private async void Alternative_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Card { State: var state } })
            await ChangeAsync([state], L.Get("Devices:NvidiaApplyConfirm"), item => $"{item.ValueText(item.Current.Value)} → {item.ValueText(item.Setting.Alternative)}",
                ids => _service.ApplyAlternative(ids.Single()));
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Card { State: var state } })
            await ChangeAsync([state], L.Get("Devices:NvidiaRestoreConfirm"), item => $"{item.ValueText(item.Current.Value)} → {item.PreviousText}", _service.Restore);
    }

    private async Task ChangeAsync(List<NvidiaSettingState> states, string message, Func<NvidiaSettingState, string> line, Func<IReadOnlyCollection<uint>, string?> change)
    {
        var owner = Window.GetWindow(this);
        if (!await AppDialog.ConfirmAsync(owner, L.Get("Devices:NvidiaTitle"),
                message + "\n\n" + string.Join("\n", states.Select(state => $"• {state.Name}: {line(state)}")), L.Get("Devices:Apply"), L.Get("Tools:Cancel"))) return;
        ContentPanel.IsEnabled = false;
        try
        {
            var error = await Task.Run(() => change(states.Select(state => state.Setting.Id).ToList()));
            if (error is not null) await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), error);
        }
        finally { await ScanAsync(); }
    }
}
