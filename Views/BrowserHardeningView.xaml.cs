using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TweakHub.Localization;
using TweakHub.Models;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

/// <summary>One extension tile: installed (any) or recommended and missing.</summary>
/// <param name="Recommended">Null for an extension TweakHub does not recommend; only recommended ones go in the preset.</param>
public sealed record BrowserExtensionRow(ChromiumBrowser Browser, string Id, string Name, ExtensionState State, ExtensionBlock Block,
    BrowserExtension? Recommended, string? UpdateUrl, bool IsFavorite)
{
    public bool IsInstalled => State != ExtensionState.NotInstalled;
    public string StateText => Block switch
    {
        ExtensionBlock.ByTweakHub => L.Get("Security:BrowserExtDisabled"),
        ExtensionBlock.Elsewhere => L.Get("Security:BrowserExtBlockedElsewhere"),
        _ => State switch
        {
            ExtensionState.InstalledByTweakHub => L.Get("Security:BrowserExtByTweakHub"),
            ExtensionState.ManagedElsewhere => L.Get("Security:BrowserExtElsewhere"),
            ExtensionState.InstalledByUser => L.Get("Security:BrowserExtInstalled"),
            _ => string.Empty
        }
    };
    public bool CanFavorite => Recommended is not null;
    public bool CanInstall => Recommended is not null && Browser.UsesWebStore && State == ExtensionState.NotInstalled;
    public bool CanDisable => State == ExtensionState.InstalledByUser && Block == ExtensionBlock.None;
    public bool CanEnable => State == ExtensionState.InstalledByUser && Block == ExtensionBlock.ByTweakHub;
    public bool CanUninstall => State is ExtensionState.InstalledByUser or ExtensionState.InstalledByTweakHub;
    public bool HasStorePage => State == ExtensionState.NotInstalled;
    public string PageLabel => L.Get(Browser.UsesWebStore ? "Security:BrowserExtStore" : "Security:BrowserExtProject");
    public override string ToString() => Name;
}

public sealed record BrowserRow(ChromiumBrowser Browser, IReadOnlyList<BrowserExtensionRow> Extensions)
{
    public IEnumerable<BrowserExtensionRow> Present => Extensions.Where(row => row.IsInstalled);
    public IEnumerable<BrowserExtensionRow> Missing => Extensions.Where(row => !row.IsInstalled);
    public string PresentTitle => $"{L.Get("Security:BrowserExtInstalled")} ({Present.Count()})";
    public Visibility PresentVisibility => Present.Any() ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MissingVisibility => Missing.Any() ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ManualVisibility => Browser.UsesWebStore ? Visibility.Collapsed : Visibility.Visible;
    public override string ToString() => Browser.Name;
}

public sealed record BrowserPolicyRow(PerformanceTweak Tweak)
{
    public string StateText => L.Get(Tweak.IsEnabled ? "Security:BrowserPolicyApplied"
        : Tweak.IsPartiallyApplied ? "Security:BrowserPolicyPartial" : "Security:BrowserPolicyNotApplied");
    public bool CanRestore => TweakService.HasBackup(Tweak);
}

public sealed record BrowserSettingRow(BrowserSetting Setting, BrowserSettingState State, bool Managed, bool Unlocked,
    IReadOnlyCollection<string> Installed, IReadOnlyCollection<string> Pending, bool IsFavorite)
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
    /// <summary>What the switch writes, for the installed browsers (every browser when none is installed).</summary>
    public string Preview
    {
        get
        {
            var browsers = BrowserIds.Any(Installed.Contains) ? BrowserIds.Where(Installed.Contains).ToList() : BrowserIds.ToList();
            return Setting.IsFlag
                ? L.Format("Security:BrowserFlagPreview", Setting.Flag, string.Join(", ", browsers.Select(browser => BrowserSettingsService.BrowserNames[browser])))
                : string.Join("\n", BrowserSettingsService.Changes(Setting, browsers).Select(change => change.ToRegCommand()));
        }
    }
    public bool IsAvailable => State != BrowserSettingState.Unavailable;
    public bool IsOn => State == BrowserSettingState.Applied;
    public bool IsPartial => State == BrowserSettingState.Partial;
    public bool IsExternal => IsOn && !Managed;
    /// <summary>On, set outside TweakHub and not unlocked yet: the switch waits for the user's OK.</summary>
    public bool IsLocked => IsExternal && !Unlocked;
    public string LockGlyph => IsLocked ? "\uE72E" : "\uE785";
    public string LockHint => L.Get(IsLocked ? "Security:BrowserSettingLocked" : "Security:BrowserSettingRelock");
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
    private IReadOnlyList<BrowserRow> _browsers = [];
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
            var preset = UserDataService.Instance.LoadBrowserSettings().ToHashSet();
            var browsers = await Task.Run(() => BrowserHardeningService.Detect().Select(browser => ReadBrowser(browser, preset)).ToList());
            BrowserList.ItemsSource = _browsers = browsers;
            var unlocked = _unlocked.ToHashSet();
            (_installed, _pending, _settings) = await Task.Run(() =>
            {
                var installed = BrowserSettingsService.Installed();
                var ids = installed.Keys.ToList();
                var pending = BrowserSettingsService.PendingRestart(installed);
                IReadOnlyList<BrowserSettingRow> rows = BrowserSettingsService.Catalog
                    .Select(setting => new BrowserSettingRow(setting, BrowserSettingsService.GetState(setting, ids),
                        BrowserSettingsService.HasBackup(setting), unlocked.Contains(setting.Id), ids, pending, preset.Contains(setting.Id)))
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
            foreach (var button in PresetButtons.Children.OfType<Button>())
            {
                var name = (string)button.Tag;
                var extensions = BrowserHardeningService.Extensions.Where(extension => extension.Presets.Contains(name))
                    .Select(extension => extension.Name).ToList();
                button.ToolTip = L.Format("Security:BrowserPresetHint", BrowserSettingsService.Preset(name).Count(),
                    extensions.Count == 0 ? "—" : string.Join(", ", extensions));
            }
            ApplyButton.IsEnabled = PresetSettings().Count > 0 || PresetExtensions().Count > 0;
            SaveSelectionButton.IsEnabled = Unsaved().Any();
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

    private static BrowserRow ReadBrowser(ChromiumBrowser browser, IReadOnlySet<string> preset)
    {
        var installed = BrowserHardeningService.InstalledExtensions(browser);
        var recommended = BrowserHardeningService.Extensions.Select(extension =>
        {
            var id = BrowserHardeningService.ExtensionId(browser, extension);
            return new BrowserExtensionRow(browser, id, extension.Name, BrowserHardeningService.GetState(browser, extension, installed),
                BrowserHardeningService.GetBlock(browser, id), extension,
                installed.FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.UpdateUrl,
                preset.Contains(BrowserSettingsService.ExtensionEntry(extension)));
        }).ToList();
        var others = installed.Where(item => recommended.All(row => !row.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase)))
            .Select(item => new BrowserExtensionRow(browser, item.Id, item.Name, ExtensionState.InstalledByUser,
                BrowserHardeningService.GetBlock(browser, item.Id), null, item.UpdateUrl, false));
        return new(browser, recommended.Concat(others).OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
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

    /// <summary>The preset's settings still to turn on.</summary>
    private List<BrowserSetting> PresetSettings() =>
        _settings.Where(row => row.IsFavorite && !row.IsOn && row.IsAvailable).Select(row => row.Setting).ToList();

    /// <summary>The preset's extensions still to install, in the browsers that can force-install them.</summary>
    private List<BrowserExtensionRow> PresetExtensions() =>
        _browsers.SelectMany(browser => browser.Extensions).Where(row => row.IsFavorite && row.CanInstall).ToList();

    /// <summary>What is on or installed on this PC and not in the preset yet.</summary>
    private IEnumerable<string> Unsaved() => _settings.Where(row => row.IsOn && !row.IsFavorite).Select(row => row.Setting.Id)
        .Concat(_browsers.SelectMany(browser => browser.Extensions).Where(row => row.IsInstalled && row.CanFavorite && !row.IsFavorite)
            .Select(row => BrowserSettingsService.ExtensionEntry(row.Recommended!)));

    private async void SaveSelection_Click(object sender, RoutedEventArgs e) =>
        await SavePresetAsync(UserDataService.Instance.LoadBrowserSettings().Concat(Unsaved()).ToList());

    private async void Favorite_Click(object sender, RoutedEventArgs e)
    {
        var id = (sender as Button)?.DataContext switch
        {
            BrowserSettingRow row => row.Setting.Id,
            BrowserExtensionRow { Recommended: { } extension } => BrowserSettingsService.ExtensionEntry(extension),
            _ => null
        };
        if (id is null) return;
        var preset = UserDataService.Instance.LoadBrowserSettings();
        await SavePresetAsync(preset.Contains(id) ? preset.Where(item => item != id) : preset.Append(id));
    }

    private async Task SavePresetAsync(IEnumerable<string> ids)
    {
        try { UserDataService.Instance.SaveBrowserSettings(BrowserSettingsService.Normalize(ids)); }
        catch (Exception ex) { await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:ApplyFailedTitle"), ex.Message); }
        await RefreshInPlaceAsync();
    }

    // Rebuilding the lists would otherwise move the page under the pointer.
    private async Task RefreshInPlaceAsync()
    {
        var offset = Scroller.VerticalOffset;
        await RefreshAsync();
        Scroller.ScrollToVerticalOffset(offset);
    }

    private async void OpenPage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BrowserRow row, Tag: string url }) await OpenInternalPageAsync(row.Browser, url);
    }

    // Browsers ignore chrome:// addresses passed by another program, so the address goes through the clipboard.
    private async Task OpenInternalPageAsync(ChromiumBrowser browser, string url)
    {
        var owner = Window.GetWindow(this);
        try
        {
            Clipboard.SetText(url); // before the dialog, which says it is already copied
            if (!await AppDialog.ConfirmCopiedAsync(owner, browser.Name, L.Format("Security:BrowserPasteAddress", browser.Name),
                    url, L.Format("Security:BrowserOpenBrowser", browser.Name))) return;
            Process.Start(new ProcessStartInfo(browser.ExePath))?.Dispose();
        }
        catch (Exception ex) { await AppDialog.ShowErrorAsync(owner, browser.Name, ex.Message); }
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

    // No dialog: unlocking writes nothing, and the switch still shows the values before it does.
    private async void Lock_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: BrowserSettingRow row }) return;
        if (!_unlocked.Remove(row.Setting.Id)) _unlocked.Add(row.Setting.Id);
        await RefreshInPlaceAsync();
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
            .ToList(), on: true, _browsers.SelectMany(browser => browser.Extensions)
            .Where(row => row.CanInstall && row.Recommended!.Presets.Contains(preset)).ToList());
    }

    private async void Apply_Click(object sender, RoutedEventArgs e) =>
        await ChangeAsync(L.Get("Security:BrowserMyPreset"), PresetSettings(), on: true, PresetExtensions());

    private async void RestoreAll_Click(object sender, RoutedEventArgs e) =>
        await ChangeAsync(L.Get("Security:BrowserRestoreAll"), _settings.Where(row => row.Managed).Select(row => row.Setting).ToList(), on: null);

    /// <summary>
    /// Turning on safe settings that TweakHub has not changed yet: restoring them puts back exactly what is there now.
    /// Installing extensions, or a setting that can break pages, still asks first.
    /// </summary>
    internal static bool CanUndoExactly(bool? on, IEnumerable<BrowserSettingRow> rows, int installs) =>
        on == true && installs == 0 && rows.All(row => !row.Managed && row.Setting.Risk <= 2);

    /// <param name="on">true turns on, false turns off, null restores what was there before TweakHub.</param>
    /// <param name="undoing">Undo was clicked right after the change: nothing to ask.</param>
    private async Task ChangeAsync(string title, IReadOnlyCollection<BrowserSetting> settings, bool? on,
        IReadOnlyCollection<BrowserExtensionRow>? extensions = null, bool undoing = false)
    {
        var owner = Window.GetWindow(this);
        Undo.Hide();
        try
        {
            extensions ??= [];
            if (settings.Count == 0 && extensions.Count == 0) return;
            var installs = extensions.GroupBy(row => row.Browser).SelectMany(group => BrowserHardeningService.InstallChanges(
                group.Key, BrowserHardeningService.ReadForcelist(group.Key), group.Select(row => row.Recommended!))).ToList();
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
                })).Concat(installs.Select(change => change.ToRegCommand())));
            var names = string.Join("\n", settings.Select(setting => "• " + L.Get($"Security:BrowserSetting_{setting.Id}"))
                .Concat(extensions.Select(row => $"• {row.Name} ({row.Browser.Name})")));
            var undoable = CanUndoExactly(on, _settings.Where(row => settings.Contains(row.Setting)), installs.Count);
            if (!undoable && !undoing && !await AppDialog.ConfirmAsync(owner, title,
                    L.Format(on is null ? "Security:BrowserSettingRestoreConfirm" : "Security:BrowserSettingApplyConfirm", names, preview),
                    L.Get(on is null ? "Devices:RestoreOriginal" : "Tweaks:Apply"), L.Get("UI:Cancel"))) return;
            ContentPanel.IsEnabled = false;
            var done = on is null
                ? await BrowserSettingsService.RestoreAsync(settings)
                : await BrowserSettingsService.SetAsync(settings, on.Value, _installed.Keys.ToList(), installs);
            if (!done) await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), L.Get("Security:BrowserActionFailed"));
            else
            {
                foreach (var row in extensions) BrowserSettingsService.MarkChanged(BrowserSettingsService.IdOf(row.Browser));
                if (undoable) Undo.Show($"{title}: {L.Get("UI:Applied")}", () => ChangeAsync(title, settings, on: null, undoing: true));
            }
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
        try
        {
            if (action == "Page")
            {
                // The store page opens in the browser being set up; the project page in the default browser.
                Process.Start(row.Browser.UsesWebStore
                    ? new ProcessStartInfo(row.Browser.ExePath, BrowserHardeningService.StoreUrl(row.Browser, row.Recommended!))
                    : new ProcessStartInfo(row.Recommended!.HomeUrl) { UseShellExecute = true })?.Dispose();
                return;
            }
            // Only what TweakHub force-installed can be removed from here; for the rest the browser has to do it.
            if (action == "Uninstall" && row.State != ExtensionState.InstalledByTweakHub)
            {
                // Primary (false): the store page; the alternative (true): the extensions page.
                var extensionsPage = await AppDialog.ConfirmWithAlternativeAsync(owner, row.Name,
                    L.Format("Security:BrowserUninstallConfirm", row.Name, row.Browser.Name),
                    L.Get("Security:BrowserExtStore"), L.Get("Security:BrowserExtensionsPage"));
                if (extensionsPage == false)
                    Process.Start(new ProcessStartInfo(row.Browser.ExePath, BrowserHardeningService.StorePage(row.Id, row.UpdateUrl)))?.Dispose();
                else if (extensionsPage == true)
                    await OpenInternalPageAsync(row.Browser, "chrome://extensions/?id=" + row.Id);
                return;
            }

            var message = action switch
            {
                "Install" => L.Format("Security:BrowserInstallConfirm", row.Name, row.Browser.Name,
                    $"{BrowserHardeningService.ForcelistKey(row.Browser)}\n{BrowserHardeningService.Entry(row.Browser, row.Recommended!)}"),
                "Disable" => L.Format("Security:BrowserDisableConfirm", row.Name, row.Browser.Name,
                    $"{BrowserHardeningService.BlocklistKey(row.Browser)}\n{row.Id}"),
                "Uninstall" => L.Format("Security:BrowserRemoveConfirm", row.Name, row.Browser.Name),
                _ => null // enabling again needs no warning
            };
            if (message is not null && !await AppDialog.ConfirmAsync(owner, row.Name, message,
                    L.Get($"Security:BrowserExt{action}"), L.Get("UI:Cancel"))) return;
            ContentPanel.IsEnabled = false;
            var done = action switch
            {
                "Install" => await BrowserHardeningService.InstallAsync(row.Browser, row.Recommended!),
                "Uninstall" => await BrowserHardeningService.RemoveAsync(row.Browser, row.Recommended!),
                _ => await BrowserHardeningService.SetBlockedAsync(row.Browser, row.Id, action == "Disable")
            };
            if (!done) await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), L.Get("Security:BrowserActionFailed"));
            else BrowserSettingsService.MarkChanged(BrowserSettingsService.IdOf(row.Browser));
            await RefreshInPlaceAsync();
        }
        catch (Exception ex)
        {
            await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), ex.Message);
            await RefreshInPlaceAsync();
        }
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
            if (await TweakService.Instance.ApplyTweakWithDetailsAsync(row.Tweak, apply) is { } error)
                await AppDialog.ShowErrorAsync(owner, row.Tweak.Name, error);
        }
        catch (Exception ex) { await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), ex.Message); }
        finally { await RefreshAsync(); }
    }
}
