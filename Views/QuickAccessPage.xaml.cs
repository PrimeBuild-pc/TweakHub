using System.Windows;
using System.Windows.Controls;
using System.IO;
using TweakHub.Localization;
using TweakHub.Models;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views
{
    public partial class QuickAccessPage : Page
    {
        private sealed record ShortcutGroup(
            string Name,
            IReadOnlyList<SystemShortcut> Shortcuts);

        internal sealed class Preferences
        {
            public List<string> Pinned { get; init; } = ["devmgmt.msc", "services.msc", "taskschd.msc", "eventvwr.msc"];
        }

        private readonly ShortcutService _shortcutService;
        private readonly string _preferencesPath = Path.Combine(AppDataPath.BasePath, "quick-access.json");
        private Preferences _preferences = new();

        public QuickAccessPage()
        {
            InitializeComponent();
            _shortcutService = ShortcutService.Instance;
            Loaded += QuickAccessPage_Loaded;
        }

        private void QuickAccessPage_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_shortcutService.SystemShortcuts.Count == 0)
                    _shortcutService.LoadSystemShortcuts();
                _preferences = JsonStore.Load<Preferences>(_preferencesPath);
                LoadErrorText.Visibility = Visibility.Collapsed;
                ApplyFilter();
                Loaded -= QuickAccessPage_Loaded;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"QuickAccessPage load failed: {ex}");
                ShowLoadError();
            }
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

        private void ApplyFilter()
        {
            if (!IsLoaded) return;
            var query = SearchBox.Text.Trim();
            var matches = _shortcutService.SystemShortcuts
                .Where(s => s.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                    || s.Description.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                .ToDictionary(s => s.Key, StringComparer.OrdinalIgnoreCase);
            var pinned = (_preferences.Pinned ?? []).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var frequent = pinned.Where(matches.ContainsKey).Select(key => matches[key]).ToList();
            FrequentControl.ItemsSource = frequent;
            FrequentPanel.Visibility = frequent.Count > 0 || query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            FrequentEmptyText.Visibility = frequent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var key in pinned) matches.Remove(key);
            var shown = matches.Values
                .GroupBy(shortcut => shortcut.Category)
                .OrderBy(group => ShortcutService.CategoryOrder(group.Key))
                .Select(group => new ShortcutGroup(
                    ShortcutService.LocalizeCategory(group.Key),
                    group.OrderBy(shortcut => shortcut.Name).ToList()))
                .ToList();
            ShortcutsControl.ItemsSource = shown;
            NoResultsText.Visibility = shown.Count == 0 && frequent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void TogglePinned_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { DataContext: SystemShortcut shortcut } button) return;
            var pinned = (_preferences.Pinned ?? []).ToList();
            if (pinned.RemoveAll(key => string.Equals(key, shortcut.Key, StringComparison.OrdinalIgnoreCase)) == 0)
                pinned.Add(shortcut.Key);
            var updated = new Preferences { Pinned = pinned };
            try
            {
                JsonStore.Save(_preferencesPath, updated);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await AppDialog.ShowErrorAsync(Window.GetWindow(this), Title, L.Get("Tools:ShortcutPinsSaveFailed"));
                return;
            }

            _preferences = updated;
            if (button.IsKeyboardFocusWithin) SearchBox.Focus();
            ApplyFilter();
        }

        private void Shortcut_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is SystemShortcut shortcut)
                ExecuteShortcut(shortcut);
        }

        private async void ExecuteShortcut(SystemShortcut shortcut)
        {
            try
            {
                if (!_shortcutService.ExecuteShortcut(shortcut))
                {
                    await AppDialog.ShowWarningAsync(
                        Window.GetWindow(this),
                        L.Get("Tools:ShortcutExecutionFailed"),
                        L.Format("Tools:ShortcutExecutionFailedMessage", shortcut.Name));
                }
            }
            catch (Exception ex)
            {
                await AppDialog.ShowErrorAsync(
                    Window.GetWindow(this),
                    L.Get("Tools:ShortcutError"),
                    L.Format("Tools:ShortcutErrorMessage", ex.Message));
            }
        }

        private void ShowLoadError() => LoadErrorText.Visibility = Visibility.Visible;
    }
}
