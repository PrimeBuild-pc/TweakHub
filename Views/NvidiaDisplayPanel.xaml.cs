using System.Windows;
using System.Windows.Controls;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

/// <summary>Refresh rate and NVIDIA output colour of each screen; see <see cref="DisplayService"/>.</summary>
public partial class NvidiaDisplayPanel : UserControl
{
    private const int RevertSeconds = 15;

    internal sealed record Choice(OutputColor Color, string Label);

    internal sealed class Row(ScreenState state, int number)
    {
        public ScreenState State => state;
        public string Name => L.Format("Devices:DisplayPanelScreen", number, state.Mode.Width, state.Mode.Height)
            + (state.Mode.IsPrimary ? " · " + L.Get("Devices:DisplayPanelMain") : "");
        public string RefreshText => L.Format("Devices:DisplayPanelRefresh", state.Mode.Refresh, state.Mode.MaxRefresh);
        public bool CanRaise => state.Mode.MaxRefresh > state.Mode.Refresh;
        public string RaiseText => L.Format("Devices:DisplayPanelSwitch", state.Mode.MaxRefresh);
        public bool CanRestoreRefresh => state.Backup is { Refresh: { } hz } backup && hz != state.Mode.Refresh
            && backup.Width == state.Mode.Width && backup.Height == state.Mode.Height;
        public string RestoreRefreshText => L.Format("Devices:DisplayPanelRestoreRefresh", state.Backup?.Refresh);
        public bool HasColor => state.Color is not null;
        public string ColorText => state.Color is { } color ? L.Format("Devices:DisplayPanelColorNow", Describe(color)) : "";
        public bool CanRestoreColor => state.Backup?.Color is { } saved && saved != state.Color;
        public IReadOnlyList<Choice> Choices { get; } = state.Choices.Select(color => new Choice(color, Describe(color))).ToList();
        public Choice? Selected { get; set; }
    }

    public NvidiaDisplayPanel()
    {
        InitializeComponent();
        Loaded += async (_, _) => await Reload();
    }

    internal static string Describe(OutputColor color)
    {
        var format = color.Format switch { 0 => "RGB", 1 => "YCbCr 4:2:2", 2 => "YCbCr 4:4:4", 3 => "YCbCr 4:2:0", _ => "?" }; // NV_COLOR_FORMAT
        var range = color.Range switch
        {
            OutputColor.Full => L.Get("Devices:DisplayPanelFull"),
            OutputColor.Limited => L.Get("Devices:DisplayPanelLimited"),
            _ => L.Get("Devices:DisplayPanelAutomatic")
        };
        var bpc = color.Bpc switch { 1 => " · 6 bpc", 2 => " · 8 bpc", 3 => " · 10 bpc", 4 => " · 12 bpc", 5 => " · 16 bpc", _ => "" }; // NV_BPC
        return $"{format} · {range}{bpc}";
    }

    private async Task Reload()
    {
        try
        {
            var screens = await Task.Run(DisplayService.Instance.Read);
            ScreenList.ItemsSource = screens.Select((state, index) =>
            {
                var row = new Row(state, index + 1);
                row.Selected = row.Choices.FirstOrDefault(choice => state.Color is { } now && now.SameSignal(choice.Color));
                return row;
            }).ToList();
        }
        catch (Exception ex) { await ShowError(ex); }
    }

    private Task ShowError(Exception ex) =>
        AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:DisplayPanelTitle"), ex.Message);

    /// <summary>Makes the change, then undoes it unless the user says within the countdown that the picture is good.</summary>
    private async Task Try(Func<DisplayChange> make)
    {
        IsEnabled = false;
        try
        {
            var change = make();
            var keep = false;
            try
            {
                keep = await AppDialog.ConfirmKeepAsync(Window.GetWindow(this), L.Get("Devices:DisplayPanelTitle"),
                    seconds => L.Format("Devices:DisplayPanelKeepQuestion", seconds), RevertSeconds,
                    L.Get("Devices:DisplayPanelKeep"), L.Get("Devices:DisplayPanelRevert"));
            }
            finally
            {
                if (keep) change.Keep(); else change.Revert();
            }
        }
        catch (Exception ex) { await ShowError(ex); }
        finally
        {
            await Reload();
            IsEnabled = true;
        }
    }

    private static Row RowOf(object sender) => (Row)((FrameworkElement)sender).DataContext;

    private async void Raise_Click(object sender, RoutedEventArgs e)
    {
        var mode = RowOf(sender).State.Mode;
        await Try(() => DisplayService.Instance.ChangeRefresh(mode, mode.MaxRefresh));
    }

    private async void RestoreRefresh_Click(object sender, RoutedEventArgs e)
    {
        var state = RowOf(sender).State;
        if (state.Backup?.Refresh is { } refresh) await Try(() => DisplayService.Instance.ChangeRefresh(state.Mode, refresh));
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        if (row.Selected is { } choice && row.State.Color is { } now && now != choice.Color)
            await Try(() => DisplayService.Instance.ChangeColor(row.State.Mode, choice.Color));
    }

    private async void RestoreColor_Click(object sender, RoutedEventArgs e)
    {
        var state = RowOf(sender).State;
        if (state.Backup?.Color is { } color) await Try(() => DisplayService.Instance.ChangeColor(state.Mode, color));
    }
}
