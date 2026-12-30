using System.Windows;
using System.Windows.Controls;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

/// <summary>A few global NVIDIA driver settings: current and suggested value, applied one by one and restorable.</summary>
public partial class NvidiaSettingsView : UserControl
{
    private readonly NvidiaSettingsService _service;

    public NvidiaSettingsView() : this(NvidiaSettingsService.Instance) { }

    internal NvidiaSettingsView(NvidiaSettingsService service)
    {
        _service = service;
        InitializeComponent();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await ScanAsync();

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
        SettingsList.ItemsSource = states;
        ApplyButton.IsEnabled = states?.Any(state => state.CanApply) == true;
        StatusText.Text = problem ?? string.Empty;
        StatusText.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        var chosen = (SettingsList.ItemsSource as IEnumerable<NvidiaSettingState> ?? []).Where(state => state.IsSelected && state.CanApply).ToList();
        if (chosen.Count == 0)
        {
            await AppDialog.ShowAsync(Window.GetWindow(this), L.Get("Devices:NvidiaTitle"), L.Get("Devices:NvidiaSelectFirst"));
            return;
        }
        await ChangeAsync(chosen, L.Get("Devices:NvidiaApplyConfirm"), state => $"{state.ValueText(state.Current.Value)} → {state.ValueText(state.Setting.Target)}", _service.Apply);
    }

    private async void Alternative_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: NvidiaSettingState state })
            await ChangeAsync([state], L.Get("Devices:NvidiaApplyConfirm"), item => $"{item.ValueText(item.Current.Value)} → {item.ValueText(item.Setting.Alternative)}",
                ids => _service.ApplyAlternative(ids.Single()));
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: NvidiaSettingState state })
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
