using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace TweakHub.Views.Dialogs;

public enum DialogKind { Info, Warning, Error, Shield }

/// <summary>Modal message, confirmation, or input dialog for TweakHub.</summary>
public partial class AppDialogWindow : Window
{
    public AppDialogWindow(string title, string message, string primaryText, string? secondaryText, DialogKind kind, string? input = null)
    {
        InitializeComponent();
        Title = title;
        AutomationProperties.SetName(this, title);
        TitleText.Text = title;
        MessageText.Text = message;
        PrimaryButton.Content = primaryText;
        (IconText.Text, var brush) = kind switch
        {
            DialogKind.Warning => ("", "WarningBrush"),
            DialogKind.Error => ("", "DangerBrush"),
            DialogKind.Shield => ("", "AccentBrush"),
            _ => ("", "AccentBrush")
        };
        IconText.SetResourceReference(TextBlock.ForegroundProperty, brush);

        if (secondaryText is null)
        {
            // A lone button sits where Windows puts Close: the right half of the footer.
            SecondaryButton.Visibility = Visibility.Collapsed;
            Grid.SetColumn(PrimaryButton, 2);
            PrimaryButton.IsCancel = true;
        }
        else SecondaryButton.Content = secondaryText;
        if (input is not null)
        {
            InputBox.Text = input;
            InputBox.Visibility = Visibility.Visible;
            AutomationProperties.SetName(InputBox, message);
        }
        Loaded += (_, _) =>
        {
            if (ReviewDetails.Content is not null || !PrimaryButton.IsDefault && secondaryText is not null) SecondaryButton.Focus();
            else if (input is null) PrimaryButton.Focus();
            else
            {
                InputBox.Focus();
                InputBox.SelectAll();
            }
        };
    }

    public string InputText => InputBox.Text.Trim();

    internal bool AlternativeChosen { get; private set; }

    internal void SetReviewDetails(FrameworkElement details)
    {
        MessageScroll.MaxHeight = 215;
        ReviewDetails.Content = details;
        ReviewDetails.Visibility = Visibility.Visible;
        PrimaryButton.IsDefault = false;
    }

    /// <summary>Closes the dialog as refused after <paramref name="seconds"/>; Enter does not accept, the screen may be blank.</summary>
    internal void SetCountdown(int seconds, Func<int, string> message)
    {
        PrimaryButton.IsDefault = false;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            if (--seconds > 0) MessageText.Text = message(seconds);
            else if (IsVisible) DialogResult = false;
        };
        Loaded += (_, _) => timer.Start();
        Closed += (_, _) => timer.Stop();
    }

    internal void SetCopied(string value, string label)
    {
        CopiedBox.Text = value;
        CopiedLabel.Text = label;
        AutomationProperties.SetName(CopiedBox, label);
        CopiedPanel.Visibility = Visibility.Visible;
    }

    internal void SetAlternative(string label)
    {
        AlternativeButton.Content = label;
        AlternativeButton.Visibility = Visibility.Visible;
        AlternativeGap.Width = new GridLength(8);
        AlternativeColumn.Width = new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(SecondaryButton, 4);
    }

    private void Alternative_Click(object sender, RoutedEventArgs e)
    {
        if (!IsVisible) return;
        AlternativeChosen = true;
        DialogResult = true;
    }

    /// <summary>Shows one check box per choice below the message.</summary>
    public void SetChoices(IEnumerable<(string Label, bool IsChecked)> choices)
    {
        foreach (var (label, isChecked) in choices)
            ChoicePanel.Children.Add(new CheckBox { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, IsChecked = isChecked, Margin = new Thickness(0, 0, 0, 8) });
        ChoicePanel.Visibility = Visibility.Visible;
    }

    public IReadOnlyList<int> CheckedChoices =>
        [.. ChoicePanel.Children.OfType<CheckBox>().Select((box, index) => (box, index)).Where(item => item.box.IsChecked == true).Select(item => item.index)];

    // A click that lands after the dialog closed (queued double click, Enter, UI Automation) would throw and crash the app.
    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        if (IsVisible) DialogResult = true;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
