using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Navigation;
using Microsoft.Win32;
using ToggleSwitch = ModernWpf.Controls.ToggleSwitch;
using TweakHub.Localization;
using TweakHub.Models;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views
{
    public partial class RegistryTweaksPage : Page
    {
        private readonly TweakService _tweakService;
        private bool _filterQueued;
        private readonly RegistryService _registryService;
        private readonly UserDataService _userData = UserDataService.Instance;
        private readonly WindowsUpdatePresetService _windowsUpdatePresets = WindowsUpdatePresetService.Instance;
        private readonly ObservableCollection<CustomRegistryTweak> _customTweaks = new();
        private readonly ObservableCollection<PerformanceTweak> _favoriteBuiltInTweaks = new();
        private readonly ObservableCollection<CustomRegistryTweak> _favoriteCustomTweaks = new();
        private HashSet<string> _favoriteTweakKeys = [];
        private bool _ignoreToggleEvent;
        private bool _initializing;
        private bool _loaded;
        private int _windowsUpdateStatusRequest;
        public RegistryTweaksPage()
        {
            InitializeComponent();
            _tweakService = TweakService.Instance;
            _registryService = RegistryService.Instance;

            DataContext = _registryService;
            CustomTweaksList.ItemsSource = _customTweaks;
            FavoriteBuiltInTweaksList.ItemsSource = _favoriteBuiltInTweaks;
            FavoriteCustomTweaksList.ItemsSource = _favoriteCustomTweaks;
            Loaded += RegistryTweaksPage_Loaded;
            // The service lives for the whole app: listen only while shown, so a page dropped after a profile import can be freed.
            Unloaded += (_, _) => Listen(false);
        }

        private void Listen(bool listen)
        {
            _tweakService.TweakCategories.CollectionChanged -= TweakCategories_CollectionChanged;
            _tweakService.PropertyChanged -= TweakService_PropertyChanged;
            if (!listen) return;
            _tweakService.TweakCategories.CollectionChanged += TweakCategories_CollectionChanged;
            _tweakService.PropertyChanged += TweakService_PropertyChanged;
            // Backups may have changed while the page was hidden (or come from an earlier session).
            UpdateRestoreAllButton();
        }

        // The list shows a filtered copy: rebuild it when the catalogue is reloaded.
        // LoadTweaks clears and adds every category: rebuild once per reload, not once per change.
        private void TweakCategories_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (_initializing || _filterQueued) return;
            _filterQueued = true;
            Dispatcher.InvokeAsync(() => { _filterQueued = false; if (IsLoaded) ApplyRiskFilter(); });
        }


        private void TweakService_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(TweakService.HasAppliedTweaksThisSession))
                Dispatcher.Invoke(UpdateRestoreAllButton);
        }

        private void UpdateRestoreAllButton()
        {
            RestoreAllButton.Visibility = _tweakService.HasAppliedTweaksThisSession ? Visibility.Visible : Visibility.Collapsed;
            RestoreAllButton.IsEnabled = _tweakService.HasAppliedTweaksThisSession;
            RestoreAllButton.Opacity = _tweakService.HasAppliedTweaksThisSession ? 1.0 : 0.65;
        }

        private async void RegistryTweaksPage_Loaded(object sender, RoutedEventArgs e)
        {
            Listen(true);
            if (_initializing) return;
            // The page is kept between sections: coming back only re-reads the toggles, which other sections may have changed.
            if (_loaded)
            {
                LoadCustomTweaks();
                LoadFavoriteTweaks();
                RefreshCfgPrograms(); // Tweak check can hand a program back to Windows.
                await _tweakService.RefreshTweakStatesAsync();
                NotifyMainWindowBadgeUpdate();
                return;
            }
            _initializing = true;
            RegistryActions.IsEnabled = RegistryTabs.IsEnabled = false;
            try
            {
                if (!_tweakService.RegistryDisclaimerShown)
                {
                    if (!await AppDialog.ShowDisclaimerAsync(Window.GetWindow(this)))
                    {
                        Application.Current.Shutdown();
                        return;
                    }
                    _tweakService.RegistryDisclaimerShown = true;
                }

                InitialLoading.Show(L.Get("UI:LoadingRegistryTweaks"));
                // The splash screen has usually read them already; a failed read is tried again.
                var preload = SplashWindow.TweakLoad;
                SplashWindow.TweakLoad = null;
                await (preload is { IsFaulted: false } ? preload : _tweakService.LoadWithStatesAsync());
                ApplyRiskFilter();
                NotifyMainWindowBadgeUpdate();
                LoadCustomTweaks();
                LoadFavoriteTweaks();

                var tweaks = _tweakService.TweakCategories.SelectMany(category => category.Tweaks).ToList();
                RestartVerificationService.Instance.MigrateLegacyCurrentBoot(tweaks);
                var pending = RestartVerificationService.Instance.CurrentBootPendingTweakIds();
                foreach (var tweak in tweaks) tweak.IsRestartPending = pending.Contains(tweak.Id);
                _loaded = true;
            }
            finally
            {
                RegistryActions.IsEnabled = RegistryTabs.IsEnabled = true;
                InitialLoading.Hide();
                _initializing = false;
            }

            await Task.WhenAll(RefreshWindowsUpdatePresetAsync(), ShowRestartVerificationAsync());
            // Application.Current is null when the app was closed while a startup dialog was open.
            if (Application.Current?.MainWindow is MainWindow main) await main.RunDeferredStartupChecksAsync();
        }

        private async Task ShowRestartVerificationAsync()
        {
            var results = await RestartVerificationService.Instance.VerifyAfterRebootAsync();
            if (results.Count == 0) return;

            new RestartVerificationDialog(results) { Owner = Window.GetWindow(this) }.ShowDialog();
        }

        private void RiskFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaded) ApplyRiskFilter();
        }

        /// <summary>Shows the categories with only the tweaks that match the filter; the cards are the same objects, so toggles keep working.</summary>
        private void ApplyRiskFilter()
        {
            var filter = (RiskFilterBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "All";
            var categories = FilterByRisk(_tweakService.TweakCategories, filter);
            TweakCategoriesControl.ItemsSource = categories;
            RiskFilterCount.Text = filter == "All" ? string.Empty
                : L.Format("Tweaks:RiskFilterCount", categories.Sum(category => category.Tweaks.Count));
            CfgCard.Visibility = filter is "All" or "Danger" ? Visibility.Visible : Visibility.Collapsed;
            RefreshCfgPrograms();
        }

        private void RefreshCfgPrograms() => CfgProgramsList.ItemsSource = SecurityTweaks.CfgPrograms();

        private async void CfgChoose_Click(object sender, RoutedEventArgs e)
        {
            var owner = Window.GetWindow(this);
            var title = L.Get("Tweaks:CfgOffName");
            var dialog = new OpenFileDialog { Filter = L.Get("Tweaks:CfgFileFilter") };
            if (dialog.ShowDialog(owner) != true) return;
            if (SecurityTweaks.CfgProgram(dialog.FileName, System.IO.File.Exists) is not { } program)
            {
                await AppDialog.ShowErrorAsync(owner, title, L.Get("Tweaks:CfgWindowsProgram"));
                return;
            }
            if (!await AppDialog.ConfirmAsync(owner, title, L.Format("Tweaks:CfgConfirm", program) + "\n\n" + L.Get("Tweaks:LowerSecurityConfirm"),
                    L.Get("Tweaks:LowerSecurityApply"), L.Get("Tweaks:Cancel"), DialogKind.Warning)) return;
            await ChangeCfgAsync(() => SecurityTweaks.TurnCfgOffAsync(program));
        }

        private async void CfgRestore_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { DataContext: string program }) await ChangeCfgAsync(() => SecurityTweaks.RestoreCfgAsync(program));
        }

        private async Task ChangeCfgAsync(Func<Task<string?>> change)
        {
            CfgCard.IsEnabled = false;
            try
            {
                if (await change() is { } error) await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Tweaks:CfgOffName"), error);
            }
            catch (Exception ex) { await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Tweaks:CfgOffName"), ex.Message); }
            finally
            {
                CfgCard.IsEnabled = true;
                _tweakService.RefreshBackupState();
                RefreshCfgPrograms();
            }
        }

        internal static List<TweakCategory> FilterByRisk(IEnumerable<TweakCategory> categories, string filter) => categories
            .Select(category => new TweakCategory
            {
                Name = category.Name, Description = category.Description, Icon = category.Icon,
                Tweaks = new(category.Tweaks.Where(tweak => filter switch
                {
                    "All" => true,
                    "Recommended" => TweakService.IsRecommended(tweak),
                    _ => tweak.RiskClass == filter
                }))
            })
            .Where(category => category.Tweaks.Count > 0)
            .ToList();

        private async Task RefreshWindowsUpdatePresetAsync()
        {
            var request = ++_windowsUpdateStatusRequest;
            var preset = await _windowsUpdatePresets.DetectAsync();
            if (request != _windowsUpdateStatusRequest) return;
            WindowsUpdatePresetComboBox.SelectedValue = preset == WindowsUpdatePreset.Custom ? null : preset.ToString();
            WindowsUpdatePresetStatusText.Text = L.Format("Tweaks:WindowsUpdateCurrentMode", L.Get($"Tweaks:WindowsUpdatePreset{preset}"));
            UpdateWindowsUpdatePresetDescription();
            WindowsUpdatePresetActions.IsEnabled = true;
        }

        private void WindowsUpdatePreset_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
            UpdateWindowsUpdatePresetDescription();

        private void UpdateWindowsUpdatePresetDescription()
        {
            if (WindowsUpdatePresetDescriptionText == null) return;
            var preset = WindowsUpdatePresetComboBox?.SelectedValue as string;
            WindowsUpdatePresetDescriptionText.Text = preset == null
                ? L.Get("Tweaks:WindowsUpdatePresetCustomDescription")
                : L.Get($"Tweaks:WindowsUpdatePreset{preset}Description");
            if (WindowsUpdatePresetPreview?.Visibility == Visibility.Visible) UpdateWindowsUpdatePresetPreview();
        }

        private async void ApplyWindowsUpdatePreset_Click(object sender, RoutedEventArgs e)
        {
            if (!Enum.TryParse<WindowsUpdatePreset>(WindowsUpdatePresetComboBox.SelectedValue as string, out var preset)) return;
            if (preset == WindowsUpdatePreset.Disabled && !await AppDialog.ConfirmAsync(
                    Window.GetWindow(this),
                    L.Get("Tweaks:WindowsUpdateDisableTitle"),
                    L.Get("Tweaks:WindowsUpdateDisableWarning"),
                    L.Get("Tweaks:Apply"),
                    L.Get("Tweaks:Cancel"))) return;

            WindowsUpdatePresetComboBox.IsEnabled = false;
            var progress = new ProgressWindow(L.Get("Tweaks:WindowsUpdateApplying"));
            progress.Show();
            try
            {
                var result = await _windowsUpdatePresets.ApplyAsync(preset);
                _tweakService.RefreshBackupState();
                if (!result.Success)
                {
                    await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Tweaks:WindowsUpdateApplyFailed"), result.Error);
                    return;
                }

                await _tweakService.RefreshTweakStatesAsync();
                await RefreshWindowsUpdatePresetAsync();
                if (preset is WindowsUpdatePreset.Default or WindowsUpdatePreset.Disabled)
                    RestartVerificationService.Instance.TrackWindowsUpdate(preset);
                NotifyMainWindowBadgeUpdate();
                if (preset == WindowsUpdatePreset.Security && WindowsUpdatePresetService.IsHomeEdition)
                    await AppDialog.ShowWarningAsync(Window.GetWindow(this), L.Get("Tweaks:WindowsUpdateSecurityHomeTitle"),
                        L.Get("Tweaks:WindowsUpdateSecurityHomeMessage"));
                else
                    await AppDialog.ShowAsync(Window.GetWindow(this), L.Get("Tweaks:WindowsUpdateApplied"),
                        L.Format("Tweaks:WindowsUpdateAppliedMessage", L.Get($"Tweaks:WindowsUpdatePreset{preset}")));
                if (preset is WindowsUpdatePreset.Default or WindowsUpdatePreset.Disabled && !_tweakService.RestartNoticeShownThisSession)
                {
                    _tweakService.RestartNoticeShownThisSession = true;
                    await AppDialog.ShowRestartRequiredAsync(Window.GetWindow(this), L.Get("Tweaks:WindowsUpdateRestartMessage"));
                }
            }
            catch (Exception ex)
            {
                await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Tweaks:WindowsUpdateApplyFailed"), ex.Message);
            }
            finally
            {
                _tweakService.RefreshBackupState();
                progress.Close();
                WindowsUpdatePresetComboBox.IsEnabled = true;
            }
        }

        private void PreviewWindowsUpdatePreset_Click(object sender, RoutedEventArgs e)
        {
            WindowsUpdatePresetPreview.Visibility = WindowsUpdatePresetPreview.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
            if (WindowsUpdatePresetPreview.Visibility == Visibility.Visible) UpdateWindowsUpdatePresetPreview();
        }

        private void UpdateWindowsUpdatePresetPreview()
        {
            WindowsUpdatePresetPreviewText.Text = Enum.TryParse<WindowsUpdatePreset>(
                WindowsUpdatePresetComboBox.SelectedValue as string, out var preset)
                ? _windowsUpdatePresets.GetPreview(preset)
                : string.Empty;
            WindowsUpdatePresetCommand.Visibility = WindowsUpdatePresetPreviewText.Text.Length == 0
                ? Visibility.Collapsed : Visibility.Visible;
        }

        private void NotifyMainWindowBadgeUpdate()
        {
            try
            {
                // Find MainWindow and update the badge
                if (Application.Current.MainWindow is MainWindow mainWindow)
                {
                    mainWindow.UpdateRegistryTweaksBadge();
                }
            }
            catch
            {
                // Ignore errors in badge update
            }
            UpdateRevertedBanner();
        }

        private void UpdateRevertedBanner()
        {
            var reverted = _tweakService.RevertedTweaks();
            RevertedTweaksBanner.Visibility = reverted.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            RevertedTweaksText.Text = L.Format("Tweaks:RevertedTweaksMessage", string.Join(", ", reverted.Select(tweak => tweak.Name)));
        }

        private async void ReapplyReverted_Click(object sender, RoutedEventArgs e)
        {
            var reverted = _tweakService.RevertedTweaks();
            if (reverted.Count == 0 || await RestartElevatedForBulkAsync(reverted.Count)) return;
            ReapplyRevertedButton.IsEnabled = false;
            try
            {
                var failed = new List<string>();
                foreach (var tweak in reverted)
                {
                    try
                    {
                        if (await _tweakService.ApplyTweakWithDetailsAsync(tweak, true) is { } error)
                            failed.Add($"{tweak.Name} — {error}");
                    }
                    catch (Exception ex) { failed.Add($"{tweak.Name} — {ex.Message}"); }
                }
                await _tweakService.RefreshTweakStatesAsync();
                var message = L.Format("Tweaks:AppliedCount", reverted.Count - failed.Count);
                if (failed.Count > 0) message += "\n" + L.Format("Tweaks:FailedCount", failed.Count) + "\n\n" + string.Join("\n\n", failed);
                await AppDialog.ShowAsync(Window.GetWindow(this), L.Get("Tweaks:RevertedTweaksTitle"), message);
            }
            catch (Exception ex)
            {
                await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Tweaks:TweakError"), L.Format("Tweaks:TweakErrorMessage", ex.Message));
            }
            finally
            {
                ReapplyRevertedButton.IsEnabled = true;
                NotifyMainWindowBadgeUpdate();
            }
        }

        private void LoadCustomTweaks()
        {
            _customTweaks.Clear();
            foreach (var tweak in _userData.LoadCustomTweaks())
            {
                RefreshCustomTweakState(tweak);
                _customTweaks.Add(tweak);
            }
        }

        private void RefreshCustomTweakState(CustomRegistryTweak tweak)
        {
            try
            {
                var value = RegistryService.ParseData(tweak.ValueType, tweak.Data, out _);
                tweak.IsApplied = _registryService.IsValueSet(tweak.RegistryPath, tweak.RegistryKey, value);
            }
            catch { tweak.IsApplied = false; }
        }

        private void LoadFavoriteTweaks()
        {
            _favoriteTweakKeys = _userData.LoadFavoriteTweaks();
            foreach (var tweak in _tweakService.TweakCategories.SelectMany(category => category.Tweaks))
                tweak.IsFavorite = _favoriteTweakKeys.Contains(FavoriteKey(tweak));
            foreach (var tweak in _customTweaks)
                tweak.IsFavorite = _favoriteTweakKeys.Contains(FavoriteKey(tweak));
            RefreshFavoriteLists();
        }

        private void FavoriteTweak_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button) return;
            // Tweak Check favorites live in the same file: start from what is on disk, not from the copy loaded with the page.
            _favoriteTweakKeys = _userData.LoadFavoriteTweaks();
            var key = button.DataContext switch
            {
                PerformanceTweak tweak => ToggleFavorite(tweak, FavoriteKey(tweak)),
                CustomRegistryTweak tweak => ToggleFavorite(tweak, FavoriteKey(tweak)),
                _ => null
            };
            if (key == null) return;
            _userData.SaveFavoriteTweaks(_favoriteTweakKeys);
            RefreshFavoriteLists();
        }

        private string ToggleFavorite(PerformanceTweak tweak, string key)
        {
            tweak.IsFavorite = !tweak.IsFavorite;
            if (tweak.IsFavorite) _favoriteTweakKeys.Add(key); else _favoriteTweakKeys.Remove(key);
            return key;
        }

        private string ToggleFavorite(CustomRegistryTweak tweak, string key)
        {
            tweak.IsFavorite = !tweak.IsFavorite;
            if (tweak.IsFavorite) _favoriteTweakKeys.Add(key); else _favoriteTweakKeys.Remove(key);
            return key;
        }

        private void RefreshFavoriteLists()
        {
            _favoriteBuiltInTweaks.Clear();
            foreach (var tweak in _tweakService.TweakCategories.SelectMany(category => category.Tweaks).Where(tweak => tweak.IsFavorite))
                _favoriteBuiltInTweaks.Add(tweak);
            _favoriteCustomTweaks.Clear();
            foreach (var tweak in _customTweaks.Where(tweak => tweak.IsFavorite))
                _favoriteCustomTweaks.Add(tweak);

            FavoriteBuiltInSection.Visibility = _favoriteBuiltInTweaks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            FavoriteCustomSection.Visibility = _favoriteCustomTweaks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            FavoritesEmptyText.Visibility = _favoriteBuiltInTweaks.Count + _favoriteCustomTweaks.Count == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private static string FavoriteKey(PerformanceTweak tweak) => $"builtin:{tweak.Id}";
        private static string FavoriteKey(CustomRegistryTweak tweak) => $"custom:{tweak.Id}";

        private async void ViewCustomTweak_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { DataContext: CustomRegistryTweak tweak, Tag: StackPanel preview }
                || preview.Tag is not TextBox textBox) return;

            if (preview.Visibility == Visibility.Visible)
            {
                preview.Visibility = Visibility.Collapsed;
                return;
            }

            try
            {
                var value = RegistryService.ParseData(tweak.ValueType, tweak.Data, out var kind);
                textBox.Text = RegistryService.PreviewCommand(new(tweak.RegistryPath, tweak.RegistryKey, value, kind));
                preview.Visibility = Visibility.Visible;
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
            {
                await AppDialog.ShowErrorAsync(Window.GetWindow(this), tweak.Name, ex.Message);
            }
        }

        private async void ApplyCustomTweak_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { DataContext: CustomRegistryTweak tweak }) return;
            try
            {
                var value = RegistryService.ParseData(tweak.ValueType, tweak.Data, out var kind);
                var error = await _registryService.ApplyValueWithDetailsAsync(new(tweak.RegistryPath, tweak.RegistryKey, value, kind));
                RefreshCustomTweakState(tweak);
                if (error is not null) // the row already shows the new state
                    await AppDialog.ShowErrorAsync(Window.GetWindow(this), tweak.Name, error);
            }
            catch (Exception ex)
            {
                await AppDialog.ShowErrorAsync(Window.GetWindow(this), tweak.Name, ex.Message);
            }
        }

        private async void RestoreCustomTweak_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { DataContext: CustomRegistryTweak tweak }) return;
            try
            {
                var value = RegistryService.ParseData(tweak.ValueType, tweak.Data, out var kind);
                var change = new RegistryValueChange(tweak.RegistryPath, tweak.RegistryKey, value, kind);
                var error = await _registryService.RestoreValuesWithDetailsAsync([change], [change]);
                RefreshCustomTweakState(tweak);
                if (error is not null) // the row already shows the new state
                    await AppDialog.ShowWarningAsync(Window.GetWindow(this), tweak.Name, error);
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
            {
                await AppDialog.ShowErrorAsync(Window.GetWindow(this), tweak.Name, ex.Message);
            }
        }

        private void EditCustomTweak_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { DataContext: CustomRegistryTweak tweak }) OpenCustomTweakDialog(tweak);
        }

        private async void DeleteCustomTweak_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { DataContext: CustomRegistryTweak tweak }
                || !await AppDialog.ConfirmAsync(Window.GetWindow(this), L.Get("Tweaks:Confirm"), L.Format("Tweaks:DeleteTweakMessage", tweak.Name))) return;

            _customTweaks.Remove(tweak);
            _favoriteTweakKeys = _userData.LoadFavoriteTweaks();
            _favoriteTweakKeys.Remove(FavoriteKey(tweak));
            _userData.SaveCustomTweaks(_customTweaks);
            _userData.SaveFavoriteTweaks(_favoriteTweakKeys);
            RefreshFavoriteLists();
        }

        private void AddCustomTweak_Click(object sender, RoutedEventArgs e)
        {
            OpenCustomTweakDialog();
        }

        private void OpenCustomTweakDialog(CustomRegistryTweak? existing = null)
        {
            var dialog = new CustomTweakDialog(existing) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true || dialog.Result is not { } result) return;

            if (existing == null)
            {
                _customTweaks.Add(result);
            }
            else
            {
                existing.Name = result.Name;
                existing.Description = result.Description;
                existing.RegistryPath = result.RegistryPath;
                existing.RegistryKey = result.RegistryKey;
                existing.ValueType = result.ValueType;
                existing.Data = result.Data;
                existing.RiskClass = result.RiskClass;
            }
            foreach (var tweak in _customTweaks) RefreshCustomTweakState(tweak);
            _userData.SaveCustomTweaks(_customTweaks);
            CustomTweaksList.Items.Refresh();
            RefreshFavoriteLists();
        }

        private async void RiskExplanation_Click(object sender, RoutedEventArgs e)
        {
            var link = sender as Hyperlink;
            var risk = link?.DataContext switch
            {
                PerformanceTweak tweak when link.Tag is "Evidence" => (tweak.EvidenceText, tweak.EvidenceHint),
                PerformanceTweak tweak when link.Tag is "Cost" => (tweak.CostText, tweak.CostHint),
                PerformanceTweak tweak => (tweak.RiskText, tweak.RiskHint),
                CustomRegistryTweak tweak => (tweak.RiskText, tweak.RiskHint),
                _ => default
            };
            if (risk.Item1 is not null && risk.Item2 is not null)
                await AppDialog.ShowAsync(Window.GetWindow(this), risk.Item1, risk.Item2);
        }

        /// <summary>
        /// The switch is disabled while its tweak is applied or restored. A change then comes from re-reading the state
        /// through the binding, not from the user, and must not start the opposite operation.
        /// </summary>
        internal static bool IsUserToggle(bool hasFocus, bool isEnabled) => hasFocus && isEnabled;

        private async void TweakToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_ignoreToggleEvent || sender is not ToggleSwitch toggle || toggle.Tag is not PerformanceTweak tweak
                || !IsUserToggle(toggle.IsKeyboardFocusWithin, toggle.IsEnabled)) return;

            var targetState = toggle.IsOn;
            var conflict = TweakService.ConflictReason(tweak, targetState);
            if (conflict.Length > 0)
            {
                RevertToggle(toggle, tweak, !targetState);
                await AppDialog.ShowWarningAsync(Window.GetWindow(this), tweak.Name, conflict);
                return;
            }
            // No per-toggle dialogs: the risk level and the restart icon are shown on every tweak, and it can be turned off again.
            if (targetState && tweak.Type == TweakType.NetworkAdapter && !await ChooseNetworkAdaptersAsync())
            {
                RevertToggle(toggle, tweak, !targetState);
                return;
            }

            var lowersSecurity = targetState && tweak.LowersSecurity;
            if (lowersSecurity && !await AppDialog.ConfirmAsync(Window.GetWindow(this), tweak.Name, SecurityTweaks.Confirmation(tweak),
                    L.Get("Tweaks:LowerSecurityApply"), L.Get("Tweaks:Cancel"), DialogKind.Warning))
            {
                RevertToggle(toggle, tweak, false);
                return;
            }

            toggle.IsEnabled = false;
            tweak.OperationState = TweakOperationState.Applying;
            try
            {
                var error = await _tweakService.ApplyTweakWithDetailsAsync(tweak, targetState, securityConfirmed: lowersSecurity);
                if (error is null)
                {
                    tweak.OperationState = TweakOperationState.Idle;
                    NotifyMainWindowBadgeUpdate();
                    return;
                }

                RevertToggle(toggle, tweak, !targetState);
                tweak.OperationState = TweakOperationState.Failed;
                await _tweakService.RefreshTweakStatesAsync();
                await AppDialog.ShowErrorAsync(Window.GetWindow(this), tweak.Name, error);
            }
            catch (Exception ex)
            {
                RevertToggle(toggle, tweak, tweak.Id == "disable_hibernation" ? HibernationService.Instance.IsDisabled : !targetState);
                tweak.OperationState = TweakOperationState.Failed;
                await AppDialog.ShowErrorAsync(Window.GetWindow(this), tweak.Name, ex.Message);
            }
            finally
            {
                toggle.IsEnabled = true;
                if (tweak.Id == TweakService.ManualUpdatesId) await RefreshWindowsUpdatePresetAsync();
            }
        }

        /// <summary>With more than one supported adapter the user picks where the preset goes; the choice is saved.</summary>
        private async Task<bool> ChooseNetworkAdaptersAsync()
        {
            var adapters = NetworkAdapterService.GetAdapters();
            var supported = adapters.Where(adapter => adapter.IsSupported).ToList();
            if (supported.Count == 0) return false;
            if (supported.Count > 1)
            {
                var selected = NetworkAdapterService.Selected(adapters);
                var chosen = await AppDialog.ChooseAsync(Window.GetWindow(this), L.Get("Tweaks:NetworkPresetChooseTitle"),
                    L.Get("Tweaks:NetworkPresetChooseMessage"),
                    supported.Select(adapter => (
                        $"{adapter.Name} — {adapter.Model}" + (adapter.Connected ? $" ({L.Get("Tweaks:NetworkAdapterConnected")})" : string.Empty),
                        selected.Contains(adapter))));
                if (chosen is null) return false;
                supported = [.. chosen.Select(index => supported[index])];
            }
            NetworkAdapterService.SaveSelection(supported);
            return true;
        }

        private void RevertToggle(ToggleSwitch toggle, PerformanceTweak tweak, bool state)
        {
            _ignoreToggleEvent = true;
            try
            {
                toggle.IsOn = state;
                tweak.IsEnabled = state;
            }
            finally
            {
                _ignoreToggleEvent = false;
            }
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            await _tweakService.RefreshTweakStatesAsync();
            await RefreshWindowsUpdatePresetAsync();
            foreach (var tweak in _customTweaks) RefreshCustomTweakState(tweak);
            NotifyMainWindowBadgeUpdate();
        }

        private void ViewTweak_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { DataContext: PerformanceTweak tweak })
            {
                if (!tweak.IsPreviewVisible) tweak.PreviewContent = BuildPreview(tweak);
                tweak.IsPreviewVisible = !tweak.IsPreviewVisible;
            }
        }

        private async void Documentation_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            e.Handled = true;
            try
            {
                Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Win32Exception)
            {
                await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Tweaks:DetailDocumentation"),
                    L.Format("Repair:LinkError", e.Uri.AbsoluteUri));
            }
        }

        private static string BuildPreview(PerformanceTweak tweak)
        {
            if (tweak.IsUnavailable) return string.Empty;
            var changes = tweak.Type == TweakType.NetworkAdapter
                ? NetworkAdapterService.PresetChanges()
                : tweak.Id == "disable_windows_ai_policies"
                    ? TweakService.WindowsAiChanges()
                    : TweakService.GetCompositeRegistryChanges(tweak.Id);
            if (tweak.Id == "disable_windows_ai_policies" && changes[0].Value is null)
                return L.Get("Tweaks:AiVisibilityConflict");
            if (changes.Count > 0) return string.Join("\n", changes.Select(RegistryService.PreviewCommand));

            return tweak.Id switch
            {
                "disable_cpu_throttling" => "powercfg /setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMIN 100",
                "disable_core_parking" => "powercfg /setacvalueindex SCHEME_CURRENT SUB_PROCESSOR CPMINCORES 100",
                "high_performance_power_plan" => $"powercfg /setactive {PowerService.Instance.PreferredScheme ?? PowerService.HighPerformanceScheme}",
                "disable_hibernation" => "powercfg.exe /hibernate off",
                "disable_sysmain" => ServicePreview("SysMain"),
                "disable_windows_search" => ServicePreview("WSearch"),
                NvidiaMemoryTweak.Id => L.Get("Tweaks:NvidiaContiguousMemoryUnavailable"),
                _ when tweak.Type == TweakType.Registry => RegistryService.PreviewCommand(new(tweak.RegistryPath, tweak.RegistryKey,
                    tweak.EnabledValue, tweak.EnabledValue switch
                    {
                        int => RegistryValueKind.DWord,
                        long => RegistryValueKind.QWord,
                        _ => RegistryValueKind.String
                    })),
                _ => string.Empty
            };
        }

        private static string ServicePreview(string name) =>
            $"Set-Service -Name '{name}' -StartupType Disabled\nStop-Service -Name '{name}' -Force -ErrorAction SilentlyContinue";

        private async void BackupButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var tweaks = _tweakService.TweakCategories.SelectMany(category => category.Tweaks).ToList();
                var count = _registryService.CreateBackup(tweaks);
                count += _registryService.CreateBackupValues(tweaks.SelectMany(tweak => TweakService.GetCompositeRegistryChanges(tweak.Id)));
                await AppDialog.ShowAsync(
                    Window.GetWindow(this),
                    L.Get("Tweaks:BackupCreated"),
                    L.Format("Tweaks:BackupCreatedMessage", count, System.IO.Path.Combine(_userData.DataDirectory, "registry-backup.json")));
            }
            catch (Exception ex)
            {
                await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Tweaks:BackupFailed"), ex.Message);
            }
        }

        // No question holds the page any more, so the toolbar is what stops a second click.
        private async void ApplyAllButton_Click(object sender, RoutedEventArgs e)
        {
            RegistryActions.IsEnabled = false;
            try { await ApplyRecommendedAsync(); }
            finally { RegistryActions.IsEnabled = true; }
        }

        private async Task ApplyRecommendedAsync()
        {
            Undo.Hide();
            var recommendedTweaks = _tweakService.TweakCategories
                .SelectMany(c => c.Tweaks)
                .Where(t => TweakService.IsRecommended(t) && !t.IsEnabled)
                .ToList();
            var updateNeedsChange = await _windowsUpdatePresets.DetectAsync() != TweakService.RecommendedWindowsUpdatePreset;

            // What the preset sets is not applied again on its own.
            var singleTweaks = TweakService.NotSetByPreset(recommendedTweaks, TweakService.RecommendedWindowsUpdatePreset);

            if (singleTweaks.Count == 0 && !updateNeedsChange)
            {
                await AppDialog.ShowAsync(Window.GetWindow(this), L.Get("Tweaks:NoChangesNeeded"),
                    L.Get("Tweaks:RecommendedAlreadyApplied"));
                return;
            }

            // A backup holds the value from before the first change, so with an older one Undo would go back too far.
            var undoable = !recommendedTweaks.Any(TweakService.HasBackup) && !(updateNeedsChange && _windowsUpdatePresets.HasBackup);
            if (!undoable && !await AppDialog.ConfirmAsync(
                    Window.GetWindow(this),
                    L.Get("Tweaks:ApplyAllRecommended"),
                    L.Get("Tweaks:ApplyAllRecommendedMessage"),
                    L.Get("Tweaks:Apply"),
                    L.Get("Tweaks:Cancel"))) return;

            var total = singleTweaks.Count + (updateNeedsChange ? 1 : 0);
            if (await RestartElevatedForBulkAsync(total)) return;
            var progressWindow = new ProgressWindow(L.Format("Tweaks:ApplyingRecommended", total));
            progressWindow.Show();

            var applied = 0;
            var appliedTweaks = new List<PerformanceTweak>();
            var updateApplied = false;
            var failed = new List<string>();

            if (updateNeedsChange)
            {
                try
                {
                    var result = await _windowsUpdatePresets.ApplyAsync(TweakService.RecommendedWindowsUpdatePreset);
                    if (result.Success)
                    {
                        applied++;
                        updateApplied = true;
                        await _tweakService.RefreshTweakStatesAsync(); // the switches the preset just turned on
                    }
                    else failed.Add($"{L.Get("Tweaks:WindowsUpdatePresets")} — {result.Error ?? L.Get("Tweaks:TweakVerificationFailed")}");
                }
                catch (Exception ex)
                {
                    failed.Add($"{L.Get("Tweaks:WindowsUpdatePresets")} — {ex.Message}");
                }
                // Without the preset nothing covers its values, so those tweaks are applied on their own after all.
                if (!updateApplied)
                {
                    total += recommendedTweaks.Count - singleTweaks.Count;
                    singleTweaks = recommendedTweaks;
                }
                progressWindow.UpdateProgress((applied + failed.Count) * 100 / total);
            }

            foreach (var tweak in singleTweaks)
            {
                try
                {
                    var error = await _tweakService.ApplyTweakWithDetailsAsync(tweak, true);
                    if (error is null) { applied++; appliedTweaks.Add(tweak); }
                    else failed.Add($"{tweak.Name} — {error}");
                }
                catch (Exception ex)
                {
                    failed.Add($"{tweak.Name} — {ex.Message}");
                }

                progressWindow.UpdateProgress((applied + failed.Count) * 100 / total);
            }

            _tweakService.RefreshBackupState();
            await RefreshWindowsUpdatePresetAsync();
            progressWindow.Close();

            var message = L.Format("Tweaks:AppliedCount", applied);
            if (undoable && applied > 0) Undo.Show(message, () => UndoRecommendedAsync(appliedTweaks, updateApplied));
            if (failed.Count > 0)
                message += "\n" + L.Format("Tweaks:FailedCount", failed.Count) + "\n\n" + string.Join("\n\n", failed);

            if (failed.Count > 0 || !undoable)
                await AppDialog.ShowAsync(Window.GetWindow(this), L.Get("Tweaks:TweaksApplied"), message);
            NotifyMainWindowBadgeUpdate();
        }

        /// <summary>Restores only what the last run applied; earlier changes are for "Restore all changes".</summary>
        private async Task UndoRecommendedAsync(IReadOnlyList<PerformanceTweak> tweaks, bool updatePreset)
        {
            RegistryActions.IsEnabled = false;
            var progress = new ProgressWindow(L.Get("Tweaks:Restoring"));
            progress.Show();
            var restored = 0;
            var failed = new List<string>();
            try
            {
                // The preset first, as in RestoreAllTweaksAsync: single tweaks may share its values.
                if (updatePreset && _windowsUpdatePresets.HasBackup) // not when "Restore all" got there first
                {
                    var result = await _windowsUpdatePresets.RestoreAsync();
                    if (result.Success) restored++;
                    else failed.Add($"{L.Get("Tweaks:WindowsUpdatePresets")} — {result.Error}");
                }
                // Last applied first: a power setting is restored before the power plan that holds it changes.
                foreach (var tweak in tweaks.Reverse())
                {
                    if (!TweakService.HasBackup(tweak)) continue; // already restored from its own row
                    if (await _tweakService.ApplyTweakWithDetailsAsync(tweak, false) is { } error) failed.Add($"{tweak.Name} — {error}");
                    else restored++;
                    progress.UpdateProgress((restored + failed.Count) * 100 / (tweaks.Count + 1));
                }
                if (updatePreset) await _tweakService.RefreshTweakStatesAsync();
                await RefreshWindowsUpdatePresetAsync();
            }
            finally
            {
                progress.Close();
                RegistryActions.IsEnabled = true;
            }
            NotifyMainWindowBadgeUpdate();
            var message = L.Format("Tweaks:RestoredCount", restored);
            Undo.Show(message, undo: null);
            if (failed.Count > 0)
                await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Tweaks:RestoreFailed"),
                    message + "\n" + L.Format("Tweaks:RestoreFailedCount", failed.Count) + "\n\n" + string.Join("\n\n", failed));
        }

        private async void CreateRestorePointButton_Click(object sender, RoutedEventArgs e)
        {
            RegistryActions.IsEnabled = false;
            var progress = new ProgressWindow(L.Get("Tweaks:CreatingRestorePoint"));
            progress.Show();

            try
            {
                progress.UpdateStatus(L.Get("Tweaks:RequestingRestorePoint"));
                progress.UpdateProgress(30);

                var result = await RestorePointService.CreateAsync();

                progress.UpdateProgress(100);
                progress.Close();

                if (result.Success)
                {
                    await AppDialog.ShowAsync(Window.GetWindow(this), L.Get("Tweaks:RestorePointCreated"), L.Get("Tweaks:RestorePointCreatedMessage"));
                }
                else
                {
                    await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Tweaks:RestorePointFailed"), result.Error);
                }
            }
            catch (Exception ex)
            {
                progress.Close();
                await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Tweaks:RestorePointFailed"), ex.Message);
            }
            finally { RegistryActions.IsEnabled = true; }
        }



        /// <summary>Each administrator change asks UAC once; one elevated restart asks only once. True when TweakHub is restarting.</summary>
        private async Task<bool> RestartElevatedForBulkAsync(int changes) =>
            changes > 1 && Elevation.CanRestartElevated
            && await AppDialog.ConfirmAsync(Window.GetWindow(this), L.Get("Scripts:PlaybookElevateTitle"),
                L.Format("Tweaks:BulkElevateMessage", changes), L.Get("Scripts:PlaybookElevateRestart"),
                L.Get("Scripts:PlaybookElevateContinue"), DialogKind.Shield)
            && App.RestartElevated();

        private async void RestoreAllButton_Click(object sender, RoutedEventArgs e)
        {
            if (!await AppDialog.ConfirmAsync(
                    Window.GetWindow(this),
                    L.Get("Tweaks:RestoreAllChanges"),
                    L.Get("Tweaks:RestoreAllMessage"),
                    L.Get("Tweaks:Restore"),
                    L.Get("Tweaks:Cancel"))) return;
            var steps = _tweakService.ManagedTweaks.Count(TweakService.HasBackup)
                        + (_windowsUpdatePresets.HasBackup ? 1 : 0);
            if (await RestartElevatedForBulkAsync(steps)) return;

            var progress = new ProgressWindow(L.Get("Tweaks:RestoringAll"));
            progress.Show();

            try
            {
                progress.UpdateStatus(L.Get("Tweaks:Restoring"));
                progress.UpdateProgress(20);
                var (restored, failed, windowsUpdateError) = await _tweakService.RestoreAllTweaksAsync();
                await RefreshWindowsUpdatePresetAsync();

                progress.UpdateProgress(100);
                progress.Close();

                var msg = L.Format("Tweaks:RestoredCount", restored);
                if (failed > 0) msg += "\n" + L.Format("Tweaks:RestoreFailedCount", failed);
                if (!string.IsNullOrWhiteSpace(windowsUpdateError)) msg += "\n\n" + windowsUpdateError;
                await AppDialog.ShowAsync(Window.GetWindow(this), L.Get("Tweaks:RestoreComplete"), msg);

                RestoreAllButton.Visibility = _tweakService.HasAppliedTweaksThisSession ? Visibility.Visible : Visibility.Collapsed;

                NotifyMainWindowBadgeUpdate();
            }
            catch (Exception ex)
            {
                progress.Close();
                await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Tweaks:RestoreFailed"), ex.Message);
            }
        }

    }
}
