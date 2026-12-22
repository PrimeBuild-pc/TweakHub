using System.Windows;
using System.Windows.Controls;
using TweakHub.Localization;

namespace TweakHub.Views.Dialogs;

internal class WorkshopWindow : Window
{
    protected readonly StackPanel Actions = new();
    protected readonly TextBox Report = new()
    {
        IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        MinHeight = 120
    };

    protected WorkshopWindow(Window? owner, string title)
    {
        if (owner?.IsLoaded == true) Owner = owner;
        ShowInTaskbar = Owner is null;
        WindowStartupLocation = owner?.IsLoaded == true ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        Title = T(title);
        System.Windows.Automation.AutomationProperties.SetName(Report, Title);
        Width = 780;
        Height = 560;
        MinWidth = 480;
        MinHeight = 360;
        SetResourceReference(BackgroundProperty, "SystemControlBackgroundChromeMediumBrush");
        SetResourceReference(ForegroundProperty, "SystemControlForegroundBaseHighBrush");
        var layout = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(Actions, Dock.Top);
        layout.Children.Add(Actions);
        layout.Children.Add(Report);
        Content = layout;
        // An empty report box looks like a field to fill in.
        Report.Visibility = Visibility.Collapsed;
        Report.TextChanged += (_, _) => Report.Visibility = Report.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    protected static string T(string key) => L.Get(key.Contains(':') ? key : $"Workshop:{key}");
    protected static string F(string key, params object?[] values) => L.Format($"Workshop:{key}", values);

    protected void Note(string key) => Actions.Children.Add(new TextBlock
    {
        Text = T(key), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8)
    });

    protected Button Button(Panel panel, string key, RoutedEventHandler click)
    {
        var button = new Button { Content = T(key), Margin = new Thickness(0, 0, 8, 8) };
        button.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
        button.Click += click;
        panel.Children.Add(button);
        return button;
    }

    protected ComboBox Choice(Panel panel, string key, object items)
    {
        var box = new ComboBox
        {
            ItemsSource = (System.Collections.IEnumerable)items, MinWidth = 130, Margin = new Thickness(0, 0, 8, 8)
        };
        System.Windows.Automation.AutomationProperties.SetName(box, T(key));
        panel.Children.Add(box);
        box.SelectedIndex = 0;
        return box;
    }

    protected WrapPanel Row()
    {
        var row = new WrapPanel();
        Actions.Children.Add(row);
        return row;
    }
}
