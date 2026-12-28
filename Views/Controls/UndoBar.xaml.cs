using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using TweakHub.Localization;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views.Controls;

/// <summary>
/// Says what was just done and offers to undo it, in place of a question asked before. Only for actions whose undo puts
/// back exactly what was there: see docs/less-friction.md.
/// </summary>
public partial class UndoBar : UserControl
{
    private Func<Task>? _undo;

    public UndoBar()
    {
        InitializeComponent();
        // Later changes made elsewhere would make the offer untrue.
        Unloaded += (_, _) => Hide();
    }

    /// <param name="undo">Null to say only what happened.</param>
    public void Show(string message, Func<Task>? undo)
    {
        _undo = undo;
        MessageText.Text = message;
        UndoButton.Visibility = undo is null ? Visibility.Collapsed : Visibility.Visible;
        Visibility = Visibility.Visible;
        UIElementAutomationPeer.CreatePeerForElement(MessageText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    public void Hide()
    {
        _undo = null;
        Visibility = Visibility.Collapsed;
    }

    private void Dismiss_Click(object sender, RoutedEventArgs e) => Hide();

    private async void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_undo is not { } undo) return;
        Hide(); // one undo per action
        try { await undo(); }
        catch (Exception ex) { await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:ApplyFailedTitle"), ex.Message); }
    }
}
