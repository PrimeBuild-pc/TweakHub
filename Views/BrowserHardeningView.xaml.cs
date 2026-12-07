using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TweakHub.Localization;
using TweakHub.Models;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

public sealed record BrowserExtensionRow(ChromiumBrowser Browser, BrowserExtension Extension, ExtensionState State)
{
    public string StateText => L.Get(State switch
    {
        ExtensionState.InstalledByTweakHub => "Security:BrowserExtByTweakHub",
        ExtensionState.ManagedElsewhere => "Security:BrowserExtElsewhere",
        ExtensionState.InstalledByUser => "Security:BrowserExtByUser",
        _ => "Security:BrowserExtNotInstalled"
    });
    public bool CanInstall => Browser.UsesWebStore && State == ExtensionState.NotInstalled;
    public bool CanRemove => State == ExtensionState.InstalledByTweakHub;
    public string PageLabel => L.Get(Browser.UsesWebStore ? "Security:BrowserExtStore" : "Security:BrowserExtProject");
}

public sealed record BrowserRow(ChromiumBrowser Browser, IReadOnlyList<BrowserExtensionRow> Extensions, IReadOnlyList<InstalledExtension> Installed)
{
    public Visibility ManualVisibility => Browser.UsesWebStore ? Visibility.Collapsed : Visibility.Visible;
    public string InstalledText => Installed.Count == 0 ? L.Get("Security:BrowserExtNoneInstalled")
        : L.Format("Security:BrowserExtInstalledList", Installed.Count, string.Join(", ", Installed.Select(extension => extension.Name)));
}

public sealed record BrowserPolicyRow(PerformanceTweak Tweak)
{
    public string StateText => L.Get(Tweak.IsEnabled ? "Security:BrowserPolicyApplied"
        : Tweak.IsPartiallyApplied ? "Security:BrowserPolicyPartial" : "Security:BrowserPolicyNotApplied");
    public bool CanRestore => TweakService.HasBackup(Tweak);
}

public sealed record BrowserSettingRow(BrowserSetting Setting, BrowserSettingState State, bool Managed, bool Unlocked,
    IReadOnlyCollection<string> Installed, IReadOnlyCollection<string> Pending)
{
    public string Name => L.Get($"Security:BrowserSetting_{Setting.Id}");
    public string Description => L.Get($"Security:BrowserSetting_{Setting.Id}_Desc");
    // The same badges as Registry Tweaks: 1-2 Safe, 3 Moderate.
    private string RiskClass => Setting.Risk <= 2 ? "Safe" : "Moderate";
    public string RiskText => L.Get($"Tweaks:Risk{RiskClass}");
    public string RiskHint => L.Get($"Tweaks:Risk{RiskClass}Hint");
    private IEnumerable<string> BrowserIds => BrowserSettingsService.Browsers(Setting);
    public string Details => string.Join("\n", new[]
    {
        L.Format("Security:BrowserSettingBrowsers", string.Join(", ", BrowserIds.Select(browser => Installed.Contains(browser)
            ? BrowserSettingsService.BrowserNames[browser] : L.Format("Security:BrowserSettingNotInstalled", BrowserSettingsService.BrowserNames[browser])))),
        Setting.IsFlag ? L.Get("Security:BrowserSettingFlagNote") : null,
        BrowserSettingsService.RestartBrowsers(Setting).Any() ? L.Get("Security:BrowserSettingRestartNote") : null
    }.Where(line => line is not null));
    public bool IsAvailable => State != BrowserSettingState.Unavailable;
    public bool IsOn => State == BrowserSettingState.Applied;
    public bool IsPartial => State == BrowserSettingState.Partial;
    /// <summary>On, set outside TweakHub and not unlocked yet: the switch waits for the user's OK.</summary>
    public bool IsLocked => IsOn && !Managed && !Unlocked;
    public bool CanToggle => IsAvailable && !IsLocked;
    public string? DisabledReason => !IsAvailable
        ? L.Format("Security:BrowserSettingNoBrowser", string.Join(", ", BrowserIds.Select(browser => BrowserSettingsService.BrowserNames[browser])))
        : IsLocked ? L.Get("Security:BrowserSettingLocked") : null;
    public IReadOnlyList<string> RestartTargets => BrowserSettingsService.RestartBrowsers(Setting).Where(Pending.Contains).ToList();
    public bool RestartPending => RestartTargets.Count > 0;
    public string? RestartHint => RestartPending
        ? L.Format("Security:BrowserRestartHint", string.Join(", ", RestartTargets.Select(browser => BrowserSettingsService.BrowserNames[browser])))
        : null;
    public override string ToString() => Name; // read by screen readers
}

public sealed record BrowserSettingGroup(string Icon, string Title, IReadOnlyList<BrowserSettingRow> Settings)
{
    public override string ToString() => Title;
}

public sealed record BrowserRestartRow(string Browser, string Label)
{
    public override string ToString() => Label;
}

public partial class BrowserHardeningView : UserControl
{
    private static readonly IReadOnlyDictionary<string, string> CategoryIcons = new Dictionary<string, string>
    {
        ["privacy"] = "", ["ai"] = "", ["performance"] = "", ["security"] = ""
    };

    private IReadOnlyList<BrowserSettingRow> _settings = [];
    private IReadOnlyDictionary<string, string> _installed = new Dictionary<string, string>();
    private IReadOnlyList<string> _pending = [];
    private readonly HashSet<string> _unlocked = [];
    // While a browser waits for a restart, notice when the user restarts it on their own.
    private readonly DispatcherTimer _restartTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _refreshing;

    public BrowserHardeningView()
    {
        InitializeComponent();
        // Every visit rereads: other pages (Tweaks, a profile import) change the same values.
        Loaded += async (_, _) => { _restartTimer.Start(); await RefreshAsync(); };
        Unloaded += (_, _) => _restartTimer.Stop();
        _restartTimer.Tick += async (_, _) =>
        {
            if (_pending.Count == 0 || _refreshing) return;
            var installed = _installed;
            var now = await Task.Run(() => BrowserSettingsService.PendingRestart(installed));
            if (!now.ToHashSet().SetEquals(_pending)) await RefreshAsync();
        };
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        _refreshing = true;
        ContentPanel.IsEnabled = false;
        StatusText.Text = L.Get("Devices:Scanning");
        try
        {
            var browsers = await Task.Run(() => BrowserHardeningService.Detect().Select(browser =>
            {
                var installed = BrowserHardeningService.InstalledExtensions(browser);
                return new BrowserRow(browser, BrowserHardeningService.Extensions
                    .Select(extension => new BrowserExtensionRow(browser, extension, BrowserHardeningService.GetState(browser, extension, installed)))
                    .ToList(), installed);
            }).ToList());
            BrowserList.ItemsSource = browsers;
            var unlocked = _unlocked.ToHashSet();
            (_installed, _pending, _settings) = await Task.Run(() =>
            {
                var installed = BrowserSettingsService.Installed();
                var ids = installed.Keys.ToList();
                var pending = BrowserSettingsService.PendingRestart(installed);
                IReadOnlyList<BrowserSettingRow> rows = BrowserSettingsService.Catalog
                    .Select(setting => new BrowserSettingRow(setting, BrowserSettingsService.GetState(setting, ids),
                        BrowserSettingsService.HasBackup(setting), unlocked.Contains(setting.Id), ids, pending))
                    .ToList();
                return (installed, pending, rows);
            });
            SettingList.ItemsSource = BrowserSettingsService.Categories
                .Select(category => new BrowserSettingGroup(CategoryIcons[category], L.Get($"Security:BrowserCategory_{category}"),
                    _settings.Where(row => row.Setting.Category == category).ToList()))
                .ToList();
            RestartList.ItemsSource = _pending.Select(browser => new BrowserRestartRow(browser,
                L.Format("Security:BrowserRestartButton", BrowserSettingsService.BrowserNames[browser]))).ToList();
            PresetText.Text = L.Format("Security:BrowserPresetLabel", CurrentPreset());
            ApplySavedButton.IsEnabled = SavedPending().Count > 0;
            RestoreAllButton.IsEnabled = _settings.Any(row => row.Managed);

            await TweakService.Instance.LoadWithStatesAsync();
            var legacy = TweakService.Instance.TweakCategories.SelectMany(category => category.Tweaks)
                .Where(tweak => tweak.Id.StartsWith("browser_", StringComparison.Ordinal))
                .Select(tweak => new BrowserPolicyRow(tweak)).ToList();
            PolicyList.ItemsSource = legacy;
            // The 1.10/1.11 groups stay for people who applied them; the single settings above cover the same values.
            LegacyCard.Visibility = legacy.Any(row => row.CanRestore) ? Visibility.Visible : Visibility.Collapsed;
            StatusText.Text = browsers.Count == 0 ? L.Get("Security:BrowsersNone") : string.Empty;
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { ContentPanel.IsEnabled = true; _refreshing = false; }
    }

    private string CurrentPreset()
    {
        var applied = _settings.Where(row => row.IsOn).Select(row => row.Setting.Id).ToHashSet();
        if (applied.Count == 0) return L.Get("Security:BrowserPresetNone");
        var match = BrowserSettingsService.PresetIds.FirstOrDefault(preset => applied.SetEquals(
            BrowserSettingsService.Preset(preset).Select(setting => setting.Id)
                .Where(id => _settings.Any(row => row.Setting.Id == id && row.IsAvailable))));
        return L.Get(match is null ? "Security:BrowserPresetCustom" : $"Security:BrowserPreset_{match}");
    }

    /// <summary>Settings in the saved (or imported) selection that are not on yet.</summary>
    private List<BrowserSetting> SavedPending()
    {
        var saved = UserDataService.Instance.LoadBrowserSettings().ToHashSet();
        return _settings.Where(row => saved.Contains(row.Setting.Id) && !row.IsOn && row.IsAvailable)
            .Select(row => row.Setting).ToList();
    }

    private void OpenPage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: BrowserRow row, Tag: string url }) return;
        try { Process.Start(new ProcessStartInfo(row.Browser.ExePath, url))?.Dispose(); }
        catch (Exception ex) { _ = AppDialog.ShowErrorAsync(Window.GetWindow(this), row.Browser.Name, ex.Message); }
    }

    private void Details_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FrameworkElement details })
            details.Visibility = details.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void RiskExplanation_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as System.Windows.Documents.Hyperlink)?.DataContext is BrowserSettingRow row)
            await AppDialog.ShowAsync(Window.GetWindow(this), row.RiskText, row.RiskHint);
    }

    private async void Unlock_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: BrowserSettingRow row }) return;
        if (!await AppDialog.ConfirmAsync(Window.GetWindow(this), row.Name, L.Format("Security:BrowserSettingUnlockConfirm", row.Name),
                L.Get("Security:BrowserSettingUnlock"), L.Get("UI:Cancel"))) return;
        _unlocked.Add(row.Setting.Id);
        await RefreshAsync();
    }

    private async void Setting_Toggled(object sender, RoutedEventArgs e)
    {
        // Only a user's click: rebuilding the list also sets IsOn.
        if (sender is not ModernWpf.Controls.ToggleSwitch { DataContext: BrowserSettingRow row } toggle || !toggle.IsKeyboardFocusWithin
            || toggle.IsOn == row.IsOn) return;
        await ChangeAsync(row.Name, [row.Setting], toggle.IsOn);
    }

    private async void Preset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string preset }) return;
        await ChangeAsync(L.Get($"Security:BrowserPreset_{preset}"), BrowserSettingsService.Preset(preset)
            .Where(setting => _settings.Any(row => row.Setting == setting && !row.IsOn && row.IsAvailable))
            .ToList(), on: true);
    }

    private async void ApplySaved_Click(object sender, RoutedEventArgs e) =>
        await ChangeAsync(L.Get("Security:BrowserApplySaved"), SavedPending(), on: true);

    private async void RestoreAll_Click(object sender, RoutedEventArgs e) =>
        await ChangeAsync(L.Get("Security:BrowserRestoreAll"), _settings.Where(row => row.Managed).Select(row => row.Setting).ToList(), on: null);

    /// <param name="on">true turns on, false turns off, null restores what was there before TweakHub.</param>
    private async Task ChangeAsync(string title, IReadOnlyCollection<BrowserSetting> settings, bool? on)
    {
        var owner = Window.GetWindow(this);
        try
        {
            if (settings.Count == 0) return;
            IReadOnlyCollection<string> browsers = on is null ? BrowserSettingsService.PolicyKeys.Keys.ToList() : _installed.Keys.ToList();
            var running = BrowserSettingsService.RunningBrowsers(settings, browsers);
            if (running.Count > 0)
            {
                await AppDialog.ShowWarningAsync(owner, title, L.Format("Security:BrowserCloseFirst", string.Join(", ", running)));
                return;
            }
            var preview = string.Join("\n", settings.SelectMany(setting => setting.IsFlag
                ? [L.Format("Security:BrowserFlagPreview", setting.Flag, string.Join(", ", setting.FlagBrowsers.Where(browsers.Contains)
                    .Select(browser => BrowserSettingsService.BrowserNames[browser])))]
                : BrowserSettingsService.Changes(setting, browsers).Select(change => on switch
                {
                    true => change.ToRegCommand(),
                    false => (change with { Value = null }).ToRegCommand(),
                    null => $"{change.KeyPath}\\{change.ValueName}"
                })));
            var names = string.Join("\n", settings.Select(setting => "• " + L.Get($"Security:BrowserSetting_{setting.Id}")));
            if (!await AppDialog.ConfirmAsync(owner, title,
                    L.Format(on is null ? "Security:BrowserSettingRestoreConfirm" : "Security:BrowserSettingApplyConfirm", names, preview),
                    L.Get(on is null ? "Devices:RestoreOriginal" : "Tweaks:Apply"), L.Get("UI:Cancel"))) return;
            ContentPanel.IsEnabled = false;
            var done = on is null
                ? await BrowserSettingsService.RestoreAsync(settings)
                : await BrowserSettingsService.SetAsync(settings, on.Value, _installed.Keys.ToList());
            if (done) BrowserSettingsService.Remember(settings, on == true);
            else await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), L.Get("Security:BrowserActionFailed"));
        }
        catch (Exception ex) { await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), ex.Message); }
        finally { await RefreshAsync(); }
    }

    private async void RestartBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BrowserRestartRow row }) await RestartAsync([row.Browser]);
    }

    private async void RestartRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BrowserSettingRow row }) await RestartAsync(row.RestartTargets);
    }

    private async Task RestartAsync(IReadOnlyList<string> browsers)
    {
        var owner = Window.GetWindow(this);
        try
        {
            foreach (var browser in browsers)
            {
                if (!_installed.TryGetValue(browser, out var exe)) continue;
                var name = BrowserSettingsService.BrowserNames[browser];
                var title = L.Format("Security:BrowserRestartButton", name);
                bool keepTabs;
                if (browser == "firefox")
                {
                    if (!await AppDialog.ConfirmAsync(owner, title, L.Get("Security:BrowserRestartFirefox"), title, L.Get("UI:Cancel"))) continue;
                    keepTabs = false;
                }
                else
                {
                    // Primary: reopen the tabs; the alternative restarts with a new window.
                    var choice = await AppDialog.ConfirmWithAlternativeAsync(owner, title, L.Format("Security:BrowserRestartConfirm", name),
                        L.Get("Security:BrowserRestartKeepTabs"), L.Get("Security:BrowserRestartNoTabs"));
                    if (choice is null) continue;
                    keepTabs = choice == false;
                }
                ContentPanel.IsEnabled = false;
                if (!await BrowserSettingsService.RestartAsync(browser, exe, keepTabs))
                    await AppDialog.ShowWarningAsync(owner, title, L.Format("Security:BrowserRestartFailed", name));
            }
        }
        catch (Exception ex) { await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), ex.Message); }
        finally { await RefreshAsync(); }
    }

    private async void Extension_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: BrowserExtensionRow row, Tag: string action }) return;
        var owner = Window.GetWindow(this);
        if (action == "Page")
        {
            try
            {
                // The store page opens in the browser being set up; the project page in the default browser.
                Process.Start(row.Browser.UsesWebStore
                    ? new ProcessStartInfo(row.Browser.ExePath, BrowserHardeningService.StoreUrl(row.Browser, row.Extension))
                    : new ProcessStartInfo(row.Extension.HomeUrl) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex) { await AppDialog.ShowErrorAsync(owner, row.Browser.Name, ex.Message); }
            return;
        }

        var install = action == "Install";
        var message = install
            ? L.Format("Security:BrowserInstallConfirm", row.Extension.Name, row.Browser.Name,
                $"{BrowserHardeningService.ForcelistKey(row.Browser)}\n{BrowserHardeningService.Entry(row.Browser, row.Extension)}")
            : L.Format("Security:BrowserRemoveConfirm", row.Extension.Name, row.Browser.Name);
        if (!await AppDialog.ConfirmAsync(owner, L.Get("Security:BrowsersTitle"), message,
                L.Get(install ? "Security:BrowserExtInstall" : "Security:BrowserExtRemove"), L.Get("UI:Cancel"))) return;
        ContentPanel.IsEnabled = false;
        try
        {
            var done = install
                ? await BrowserHardeningService.InstallAsync(row.Browser, row.Extension)
                : await BrowserHardeningService.RemoveAsync(row.Browser, row.Extension);
            if (!done) await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), L.Get("Security:BrowserActionFailed"));
        }
        catch (Exception ex) { await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), ex.Message); }
        finally { await RefreshAsync(); }
    }

    private async void Policy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: BrowserPolicyRow row, Tag: string action }) return;
        var owner = Window.GetWindow(this);
        var apply = action == "Apply";
        var preview = string.Join("\n", TweakService.GetCompositeRegistryChanges(row.Tweak.Id).Select(change => change.ToRegCommand()));
        if (!await AppDialog.ConfirmAsync(owner, row.Tweak.Name,
                apply ? L.Format("Security:BrowserPolicyConfirm", row.Tweak.Description, preview) : row.Tweak.Description,
                L.Get(apply ? "Tweaks:Apply" : "Devices:RestoreOriginal"), L.Get("UI:Cancel"))) return;
        ContentPanel.IsEnabled = false;
        try
        {
            if (!await TweakService.Instance.ApplyTweakAsync(row.Tweak, apply))
                await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), L.Get("Security:BrowserActionFailed"));
        }
        catch (Exception ex) { await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), ex.Message); }
        finally { await RefreshAsync(); }
    }
}
