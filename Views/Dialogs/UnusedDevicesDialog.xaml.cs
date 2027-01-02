using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Views.Dialogs;

/// <summary>
/// The preview of "Disable unused": Recommended rows ticked, Review rows not, each with its reason and caution. The audio
/// pair can be changed here; the plan is recalculated and the user's own ticks stay on rows that did not change.
/// </summary>
public partial class UnusedDevicesDialog : Window
{
    private readonly IReadOnlyList<PnpDeviceInfo> _devices;
    private readonly DeviceService.UsageContext _context;
    private readonly DevicePreset _preset;
    private readonly AudioState? _audio;
    private AudioChoice _choice;
    private readonly List<(CheckBox Box, PlanItem Item)> _rows = [];

    internal UnusedDevicesDialog(IReadOnlyList<PnpDeviceInfo> devices, DeviceService.UsageContext context, DevicePreset preset, AudioState? audio, AudioChoice choice)
    {
        InitializeComponent();
        AutomationProperties.SetName(this, Title);
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width - 24);
        MaxHeight = area.Height - 24;
        (_devices, _context, _preset, _audio, _choice) = (devices, context, preset, audio, choice);
        Build();
    }

    /// <summary>The devices ticked when the dialog returned true.</summary>
    internal IReadOnlyList<PlanItem> Selected => [.. _rows.Where(row => row.Box.IsChecked == true).Select(row => row.Item)];
    internal AudioChoice Choice => _choice;

    private void Build()
    {
        var kept = new Dictionary<(string, PlanDecision, string), bool>();
        foreach (var (box, item) in _rows) kept[(item.Device.Id, item.Decision, item.ReasonKey)] = box.IsChecked == true;
        _rows.Clear();
        RowsPanel.Children.Clear();
        var plan = UnusedDevicePlanner.Plan(_devices, _context, _preset, _audio, _choice);
        foreach (var decision in new[] { PlanDecision.Recommended, PlanDecision.Review })
        {
            var items = plan.Where(item => item.Decision == decision).OrderBy(item => item.Device.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (items.Count == 0) continue;
            RowsPanel.Children.Add(new TextBlock
            {
                Text = L.Format(decision == PlanDecision.Recommended ? "Devices:UnusedRecommended" : "Devices:UnusedReview", items.Count),
                FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, RowsPanel.Children.Count == 0 ? 8 : 16, 0, 4)
            });
            foreach (var item in items)
            {
                var box = CreateRow(item, kept.TryGetValue((item.Device.Id, item.Decision, item.ReasonKey), out var ticked) ? ticked : decision == PlanDecision.Recommended);
                RowsPanel.Children.Add(box);
                _rows.Add((box, item));
            }
        }
        if (_rows.Count == 0)
            RowsPanel.Children.Add(new TextBlock { Text = L.Get("Devices:UnusedNone"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 8, 4, 0) });
        var defaultsProtected = plan.Any(item => item.ReasonKey == "Devices:PlanExcludedAudioDefault");
        var canRestore = AudioEnhancements.Instance.HasSaved;
        SoundSettingsPanel.Visibility = _preset == DevicePreset.Gaming || defaultsProtected || canRestore ? Visibility.Visible : Visibility.Collapsed;
        EnhancementsOffButton.Visibility = _preset == DevicePreset.Gaming && KeptEndpoints().Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EnhancementsRestoreButton.Visibility = canRestore ? Visibility.Visible : Visibility.Collapsed;
        var settingsHints = new List<string>();
        if (defaultsProtected) settingsHints.Add(L.Get("Devices:PlanExcludedAudioDefault"));
        if (_preset == DevicePreset.Gaming) settingsHints.Add(L.Get("Devices:SoundEnhancementsHint"));
        SoundSettingsHint.Text = string.Join("\n", settingsHints);
        var preset = L.Get($"Devices:Preset{_preset}");
        HeaderText.Text = _audio is null || _choice.Skipped ? $"{preset} · {L.Get("Devices:UnusedAudioSkipped")}"
            : L.Format("Devices:UnusedHeader", preset, UnusedDevicePlanner.EndpointText(_audio, _choice.OutputId, _devices),
                UnusedDevicePlanner.EndpointText(_audio, _choice.MicId, _devices));
        UpdateCount();
    }

    private CheckBox CreateRow(PlanItem item, bool ticked)
    {
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = item.Device.DisplayName, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var reason = new TextBlock { Text = DeviceService.UnusedText(item.ReasonKey, _context), FontSize = 12, TextWrapping = TextWrapping.Wrap };
        reason.SetResourceReference(TextBlock.ForegroundProperty, "SystemControlForegroundBaseMediumBrush");
        text.Children.Add(reason);
        if (item.CautionKey is not null)
        {
            var caution = new TextBlock { Text = L.Get(item.CautionKey), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            caution.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
            text.Children.Add(caution);
        }
        var box = new CheckBox { Content = text, IsChecked = ticked, Margin = new Thickness(0, 4, 0, 4), Padding = new Thickness(8, 0, 0, 0) };
        AutomationProperties.SetName(box, $"{item.Device.DisplayName}, {reason.Text}");
        box.Checked += Row_Changed;
        box.Unchecked += Row_Changed;
        return box;
    }

    private void Row_Changed(object sender, RoutedEventArgs e) => UpdateCount();

    private void UpdateCount()
    {
        var ticked = _rows.Count(row => row.Box.IsChecked == true);
        DisableButton.Content = L.Format("Devices:UnusedDisableSelected", ticked);
        DisableButton.IsEnabled = ticked > 0;
    }

    private void ChangeAudio_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AudioPairDialog(_audio, _devices, _choice) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Choice is not { } choice) return;
        _choice = choice;
        Build();
    }

    // The preview is the whole file; nothing is sent, the user attaches it.
    private async void Report_Click(object sender, RoutedEventArgs e)
    {
        var title = L.Get("Devices:PlanReport");
        try
        {
            var json = UnusedPlanReport.Build(_devices, _context, _preset, _audio, _choice, UpdateService.CurrentVersion, Environment.OSVersion.Version.ToString());
            if (!await AppDialog.ConfirmAsync(this, title, json, title, L.Get("UI:Cancel"))) return;
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var path = Path.Combine(desktop, $"TweakHub-DevicePlan-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            await File.WriteAllTextAsync(path, json);
            await AppDialog.ShowAsync(this, title, L.Format("UI:ReadingReportShare", path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            await AppDialog.ShowErrorAsync(this, title, L.Get("UI:ReadingReportFailed"));
        }
    }

    private async void OpenSoundSettings_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:sound") { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            await AppDialog.ShowErrorAsync(this, L.Get("Devices:OpenSoundSettings"), ex.Message);
        }
    }

    private List<AudioDevice> KeptEndpoints() => _audio is null || _choice.Skipped ? []
        : _audio.Endpoints.Where(endpoint => endpoint.Id == _choice.OutputId || endpoint.Id == _choice.MicId).ToList();

    private async void EnhancementsOff_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var results = KeptEndpoints().Select(endpoint => (endpoint.Name, Result: AudioEnhancements.Instance.TurnOff(endpoint.Id))).ToList();
            var lines = new List<string>();
            foreach (var (result, key) in new[]
            {
                (EnhancementResult.Off, "Devices:EnhancementsOffDone"), (EnhancementResult.Unavailable, "Devices:EnhancementsUnavailable"),
                (EnhancementResult.Failed, "Devices:EnhancementsFailed")
            })
            {
                var names = string.Join(", ", results.Where(item => item.Result == result).Select(item => item.Name));
                if (names.Length > 0) lines.Add(L.Format(key, names));
            }
            ShowEnhancements(string.Join("\n", lines));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            await AppDialog.ShowErrorAsync(this, L.Get("Devices:EnhancementsOff"), ex.Message);
        }
    }

    private async void EnhancementsRestore_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var restored = AudioEnhancements.Instance.Restore();
            ShowEnhancements(L.Get(restored ? "Devices:EnhancementsRestored" : "Devices:EnhancementsRestoreFailed"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            await AppDialog.ShowErrorAsync(this, L.Get("Devices:EnhancementsRestore"), ex.Message);
        }
    }

    private void ShowEnhancements(string status)
    {
        Build();
        EnhancementsStatus.Text = status;
        EnhancementsStatus.Visibility = Visibility.Visible;
    }

    // A click that lands after the dialog closed (queued double click, Enter, UI Automation) would throw.
    private void Disable_Click(object sender, RoutedEventArgs e)
    {
        if (IsVisible && _rows.Any(row => row.Box.IsChecked == true)) DialogResult = true;
    }

    private void Body_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
