using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

/// <summary>A graphics driver's settings as cards: current and suggested value, applied one by one and restorable.</summary>
public partial class DriverSettingsCards : UserControl
{
    /// <summary>One setting on the page: what the driver reports, and whether its card is open.</summary>
    internal sealed class Card(IDriverSettingState state) : INotifyPropertyChanged
    {
        private bool _isOpen;
        public event PropertyChangedEventHandler? PropertyChanged;
        public IDriverSettingState State => state;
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

    private IDriverSettings? _service;
    private List<Card> _cards = [];

    public DriverSettingsCards() => InitializeComponent();

    /// <summary>Set once, before the first scan.</summary>
    internal IDriverSettings Service
    {
        get => _service ?? throw new InvalidOperationException(nameof(Service));
        set
        {
            _service = value;
            TitleText.Text = value.Title;
            DescriptionText.Text = value.Description;
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    public async Task ScanAsync()
    {
        ContentPanel.IsEnabled = false;
        try
        {
            var (states, problem) = await Task.Run(Service.Scan);
            Show(states);
            ApplyButton.IsEnabled = states.Any(state => state.CanApply);
            StatusText.Text = problem ?? string.Empty;
            StatusText.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
            DetailText.Text = Service.Detail ?? string.Empty;
            DetailText.Visibility = Service.Detail is null ? Visibility.Collapsed : Visibility.Visible;
        }
        finally { ContentPanel.IsEnabled = true; }
    }

    private void Show(IReadOnlyList<IDriverSettingState> states)
    {
        // A rescan must not close the card the user is working in.
        var open = _cards.FirstOrDefault(card => card.IsOpen)?.State.Id;
        _cards = states.Select(state => new Card(state) { IsOpen = state.Id == open }).ToList();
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

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        var chosen = _cards.Select(card => card.State).Where(state => state.IsSelected && state.CanApply).ToList();
        if (chosen.Count == 0)
        {
            await AppDialog.ShowAsync(Window.GetWindow(this), Service.Title, L.Get("Devices:NvidiaSelectFirst"));
            return;
        }
        await ChangeAsync(chosen, L.Get("Devices:NvidiaApplyConfirm"), state => state.ApplyChange, Service.Apply);
    }

    private async void Alternative_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Card { State: var state } })
            await ChangeAsync([state], L.Get("Devices:NvidiaApplyConfirm"), item => item.AlternativeChange, ids => Service.ApplyAlternative(ids.Single()));
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Card { State: var state } })
            await ChangeAsync([state], L.Get("Devices:NvidiaRestoreConfirm"), item => item.RestoreChange, Service.Restore);
    }

    private async Task ChangeAsync(List<IDriverSettingState> states, string message, Func<IDriverSettingState, string> line, Func<IReadOnlyCollection<uint>, string?> change)
    {
        var owner = Window.GetWindow(this);
        if (!await AppDialog.ConfirmAsync(owner, Service.Title,
                message + "\n\n" + string.Join("\n", states.Select(state => $"• {state.Name}: {line(state)}")), L.Get("Devices:Apply"), L.Get("Tools:Cancel"))) return;
        ContentPanel.IsEnabled = false;
        try
        {
            var error = await Task.Run(() => change(states.Select(state => state.Id).ToList()));
            if (error is not null) await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), error);
        }
        finally { await ScanAsync(); }
    }
}
