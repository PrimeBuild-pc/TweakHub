using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

/// <summary>Exports and imports NVIDIA Profile Inspector files for the global driver profile.</summary>
public partial class NvidiaProfilesPanel : UserControl
{
    private const string FileFilter = "NVIDIA Profile Inspector (*.nip)|*.nip";
    private const int MaxLines = 200;
    private readonly NipProfileService _service;

    public NvidiaProfilesPanel() : this(NipProfileService.Instance) { }

    internal NvidiaProfilesPanel(NipProfileService service)
    {
        _service = service;
        InitializeComponent();
        Loaded += (_, _) => UndoButton.IsEnabled = _service.CanUndo;
    }

    /// <summary>Raised after an import or undo, so the page around this panel can read the driver again.</summary>
    public event EventHandler? SettingsChanged;

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = FileFilter, DefaultExt = ".nip", FileName = "NVIDIA global profile.nip" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        await RunAsync(async () =>
        {
            var (count, error) = await Task.Run(() => _service.Export(dialog.FileName));
            if (error is null) Show(L.Format("Devices:NipExported", count));
            else await ShowErrorAsync(error);
        });
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = FileFilter };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        await RunAsync(async () =>
        {
            var (plan, error) = await Task.Run(() => _service.Preview(dialog.FileName));
            if (plan is null) await ShowErrorAsync(error!);
            else await ConfirmAsync(plan, "Devices:NipImportConfirm", () => _service.Import(plan));
        });
    }

    private async void Undo_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var (plan, error) = await Task.Run(_service.PreviewUndo);
        if (plan is null) await ShowErrorAsync(error!);
        else await ConfirmAsync(plan, "Devices:NipUndoConfirm", _service.Undo);
    });

    private async Task ConfirmAsync(NipPlan plan, string message, Func<NipResult> change)
    {
        var owner = Window.GetWindow(this);
        var skipped = plan.Skipped.Count == 0 ? [] : plan.Skipped.Select(SkippedLine).Prepend(L.Get("Devices:NipSkippedHeader"));
        var summary = L.Format("Devices:NipChanges", plan.Changes.Count, plan.Unchanged);
        if (plan.Changes.Count == 0)
        {
            await AppDialog.ShowAsync(owner, L.Get("Devices:NipTitle"), string.Join("\n", skipped.Take(MaxLines).Prepend(summary)));
            return;
        }
        var lines = plan.Changes.Select(item => $"• {item.Name}: {Text(item.From, item.FromUser)} → {Text(item.To, true)}").Concat(skipped).ToList();
        if (lines.Count > MaxLines) lines = [.. lines.Take(MaxLines), $"… (+{lines.Count - MaxLines})"];
        var details = new ScrollViewer
        {
            MaxHeight = 190,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = true,
            Content = new TextBlock { Text = string.Join("\n", lines), TextWrapping = TextWrapping.Wrap }
        };
        if (!await AppDialog.ConfirmWithDetailsAsync(owner, L.Get("Devices:NipTitle"), L.Get(message) + "\n\n" + summary, details, L.Get("Devices:Apply"))) return;
        var result = await Task.Run(change);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
        var refused = result.Refused.Count == 0 ? null : L.Format("Devices:NipRefused", string.Join(", ", result.Refused.Take(MaxLines)));
        if (result.Error is not null) await ShowErrorAsync(refused is null ? result.Error : result.Error + "\n\n" + refused);
        else
        {
            Show(L.Format("Devices:NipImported", plan.Changes.Count - result.Refused.Count));
            if (refused is not null) await AppDialog.ShowWarningAsync(owner, L.Get("Devices:NipTitle"), refused);
        }
    }

    private static string Text(DrsData? value, bool isUser)
    {
        if (value is null) return L.Get("Devices:NvidiaDriverDecides");
        var text = value.Type switch
        {
            // Large values are flags or ids, which the tools around these files write in hexadecimal.
            DrsType.Dword when uint.Parse(value.Text, CultureInfo.InvariantCulture) is > 0xFFFF and var number => $"0x{number:X8}",
            DrsType.Dword => value.Text,
            DrsType.Binary => L.Format("Devices:NipBinary", Convert.FromBase64String(value.Text).Length),
            _ => $"\"{(value.Text.Length <= 60 ? value.Text : value.Text[..60] + "…")}\""
        };
        return isUser ? text : L.Format("Devices:NvidiaDriverDefault", text);
    }

    private static string SkippedLine(NipSkipped skipped) => "• " + L.Format($"Devices:NipSkip{skipped.Reason}", skipped.What, skipped.Count);

    private async Task RunAsync(Func<Task> action)
    {
        ContentPanel.IsEnabled = false;
        StatusText.Visibility = Visibility.Collapsed;
        try { await action(); }
        finally
        {
            ContentPanel.IsEnabled = true;
            UndoButton.IsEnabled = _service.CanUndo;
        }
    }

    private void Show(string status)
    {
        StatusText.Text = status;
        StatusText.Visibility = Visibility.Visible;
    }

    private Task ShowErrorAsync(string error) => AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:ApplyFailedTitle"), error);
}
