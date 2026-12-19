using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Views.Dialogs;

public partial class WingetSearchDialog : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _publisherLookup;
    private bool _searching;

    internal WingetCatalogPackage? Result { get; private set; }

    public WingetSearchDialog(string query)
    {
        InitializeComponent();
        QueryBox.Text = query;
        Loaded += (_, _) =>
        {
            QueryBox.Focus();
            QueryBox.SelectAll();
        };
    }

    private void Query_Changed(object sender, TextChangedEventArgs e)
    {
        if (SearchButton is not null) SearchButton.IsEnabled = !_searching && !string.IsNullOrWhiteSpace(QueryBox.Text);
    }

    private async void Query_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await SearchAsync();
    }

    private async void Search_Click(object sender, RoutedEventArgs e) => await SearchAsync();

    private async Task SearchAsync()
    {
        var query = QueryBox.Text.Trim();
        if (_searching || query.Length == 0) return;
        var token = _lifetime.Token;
        _searching = true;
        QueryBox.IsEnabled = false;
        SearchButton.IsEnabled = false;
        ResultsList.ItemsSource = null;
        ShowStatus("Scripts:PlaybookWingetSearchBusy");
        try
        {
            var matches = await WingetCatalog.SearchAsync(query, token);
            if (token.IsCancellationRequested) return;
            ResultsList.ItemsSource = matches;
            ShowStatus(matches.Count == 0 ? "Scripts:PlaybookWingetSearchEmpty" : null);
            if (matches.Count > 0) ResultsList.Focus();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or InvalidDataException or TimeoutException)
        {
            if (!token.IsCancellationRequested) ShowStatus("Scripts:PlaybookWingetSearchFailed");
        }
        finally
        {
            _searching = false;
            if (!token.IsCancellationRequested)
            {
                QueryBox.IsEnabled = true;
                SearchButton.IsEnabled = true;
            }
        }
    }

    private void ShowStatus(string? key)
    {
        StatusText.Text = key is null ? string.Empty : L.Get(key);
        StatusText.Visibility = key is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void Result_Changed(object sender, SelectionChangedEventArgs e)
    {
        _publisherLookup?.Cancel();
        _publisherLookup?.Dispose();
        _publisherLookup = null;
        PublisherText.Visibility = Visibility.Collapsed;
        var package = ResultsList.SelectedItem as WingetCatalogPackage;
        AddButton.IsEnabled = package is not null;
        SourceText.Visibility = package is null ? Visibility.Collapsed : Visibility.Visible;
        if (package is null) return;
        SourceText.Text = L.Format("Scripts:PlaybookWingetSearchSource", package.Source);
        _publisherLookup = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = _publisherLookup.Token;
        try
        {
            await Task.Delay(250, token);
            var publisher = await WingetCatalog.GetPublisherAsync(package.Id, token);
            if (!token.IsCancellationRequested && !string.IsNullOrWhiteSpace(publisher))
            {
                PublisherText.Text = L.Format("Scripts:PlaybookWingetSearchPublisher", publisher);
                PublisherText.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (ResultsList.SelectedItem is not WingetCatalogPackage package) return;
        Result = package;
        DialogResult = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        _lifetime.Cancel();
        _publisherLookup?.Dispose();
        _lifetime.Dispose();
        base.OnClosed(e);
    }
}
