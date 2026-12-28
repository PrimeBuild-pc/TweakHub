using System.Windows;
using System.Windows.Data;
using TweakHub.Localization;
using TweakHub.Models;
using TweakHub.Services;

namespace TweakHub.Views.Dialogs;

public partial class PlaybookReviewDialog : Window
{
    private Row[] _rows = [];
    private bool _closed;

    internal string Selection { get; private set; } = string.Empty;

    /// <summary>Create a restore point before the first step; offered, and on by default, when several steps run.</summary>
    internal bool CreateRestorePoint => RestorePoint.Visibility == Visibility.Visible && RestorePoint.IsChecked == true;

    internal PlaybookReviewDialog(Playbook playbook)
    {
        InitializeComponent();
        Title = Heading.Text = L.Format("Scripts:PlaybookReviewTitle", playbook.Name);
        Closed += (_, _) => _closed = true;
        ContentRendered += async (_, _) => await LoadAsync(playbook);
    }

    private async Task LoadAsync(Playbook playbook)
    {
        try
        {
            var preview = await PlaybookService.Instance.PreviewAsync(playbook);
            if (_closed) return;
            if (!preview.CanRun)
            {
                ShowNotice(string.Join(Environment.NewLine, preview.Errors));
                return;
            }

            _rows = preview.Steps.Select(step => new Row(step, UpdateSelection)).ToArray();
            Rows.ItemsSource = _rows;
            DifferencesOnly.IsEnabled = true;
            UpdateSelection();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            if (!_closed) ShowNotice(L.Get("Scripts:PlaybookCannotRun"));
        }
        finally
        {
            if (!_closed) Loading.Visibility = Visibility.Collapsed;
        }
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (Rows.ItemsSource is null) return;
        var view = CollectionViewSource.GetDefaultView(Rows.ItemsSource);
        view.Filter = DifferencesOnly.IsChecked == true
            ? item => ((Row)item).Step.State != PlaybookPreviewState.AtTarget
            : null;
        if (view.IsEmpty) ShowNotice(L.Get("Scripts:PlaybookReviewNoDifferences"));
        else Notice.Visibility = Visibility.Collapsed;
    }

    private void ShowNotice(string text)
    {
        NoticeText.Text = text;
        Notice.Visibility = Visibility.Visible;
    }

    private void UpdateSelection()
    {
        var included = _rows.Count(row => row.Included);
        RunButton.IsEnabled = included > 0;
        RestorePoint.Visibility = included > 1 ? Visibility.Visible : Visibility.Collapsed;
        SelectedCount.Text = L.Format("Scripts:PlaybookReviewSelection", included, _rows.Length);
    }

    private void Run_Click(object sender, RoutedEventArgs e)
    {
        Selection = string.Concat(_rows.Select(row => row.Included ? '1' : '0'));
        DialogResult = true;
    }

    private sealed class Row(PlaybookStepPreview step, Action selectionChanged)
    {
        private bool _included = true;

        public PlaybookStepPreview Step { get; } = step;
        public bool Included
        {
            get => _included;
            set
            {
                _included = value;
                selectionChanged();
            }
        }

        public string Status => L.Get(Step.State switch
        {
            PlaybookPreviewState.Change => "Scripts:PlaybookPreviewChange",
            PlaybookPreviewState.AtTarget => "Scripts:PlaybookAtTarget",
            PlaybookPreviewState.Unavailable => "Scripts:PlaybookPreviewUnavailable",
            _ => "Scripts:PlaybookPreviewUnknownEffect"
        });
    }
}
