using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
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
        _ => "Security:BrowserExtNotInstalled"
    });
    public bool CanInstall => Browser.UsesWebStore && State == ExtensionState.NotInstalled;
    public bool CanRemove => State == ExtensionState.InstalledByTweakHub;
    public string PageLabel => L.Get(Browser.UsesWebStore ? "Security:BrowserExtStore" : "Security:BrowserExtProject");
}

public sealed record BrowserRow(ChromiumBrowser Browser, IReadOnlyList<BrowserExtensionRow> Extensions)
{
    public Visibility ManualVisibility => Browser.UsesWebStore ? Visibility.Collapsed : Visibility.Visible;
}

public sealed record BrowserPolicyRow(PerformanceTweak Tweak)
{
    public string StateText => L.Get(Tweak.IsEnabled ? "Security:BrowserPolicyApplied"
        : Tweak.IsPartiallyApplied ? "Security:BrowserPolicyPartial" : "Security:BrowserPolicyNotApplied");
    public bool CanRestore => TweakService.HasBackup(Tweak);
}

public sealed record BrowserSettingRow(BrowserSetting Setting, BrowserSettingState State, bool Managed)
{
    public string Name => L.Get($"Security:BrowserSetting_{Setting.Id}");
    public string Description => L.Get($"Security:BrowserSetting_{Setting.Id}_Desc");
    public string Meta => string.Join(" · ", new[]
    {
        string.Join(", ", BrowserSettingsService.Browsers(Setting).Select(browser => BrowserSettingsService.BrowserNames[browser])),
        L.Format("Security:BrowserSettingRisk", Setting.Risk),
        Setting.IsFlag ? L.Get("Security:BrowserSettingFlag") : null,
        Setting.IsFlag || Setting.Restart ? L.Get("Security:BrowserSettingRestart") : null
    }.Where(part => part is not null));
    public string StateText => State switch
    {
        BrowserSettingState.Unavailable => L.Get("Security:BrowserSettingUnavailable"),
        BrowserSettingState.Applied when !Managed => L.Get("Security:BrowserSettingByOthers"),
        BrowserSettingState.Applied => L.Get("Security:BrowserPolicyApplied"),
        BrowserSettingState.Partial => L.Get("Security:BrowserPolicyPartial"),
        _ => L.Get("Security:BrowserPolicyNotApplied")
    };
    public bool IsOn => State == BrowserSettingState.Applied;
    public bool CanToggle => State != BrowserSettingState.Unavailable && (!IsOn || Managed);
    public override string ToString() => Name; // read by screen readers
}

public sealed record BrowserSettingGroup(string Title, IReadOnlyList<BrowserSettingRow> Settings)
{
    public override string ToString() => Title;
}

public partial class BrowserHardeningView : UserControl
{
    private IReadOnlyList<BrowserSettingRow> _settings = [];

    public BrowserHardeningView()
    {
        InitializeComponent();
        // Every visit rereads: other pages (Tweaks, a profile import) change the same values.
        Loaded += async (_, _) => await RefreshAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        ContentPanel.IsEnabled = false;
        StatusText.Text = L.Get("Devices:Scanning");
        try
        {
            var browsers = await Task.Run(() => BrowserHardeningService.Detect()
                .Select(browser => new BrowserRow(browser, BrowserHardeningService.Extensions
                    .Select(extension => new BrowserExtensionRow(browser, extension, BrowserHardeningService.GetState(browser, extension)))
                    .ToList()))
                .ToList());
            BrowserList.ItemsSource = browsers;
            _settings = await Task.Run(() => BrowserSettingsService.Catalog
                .Select(setting => new BrowserSettingRow(setting, BrowserSettingsService.GetState(setting), BrowserSettingsService.HasBackup(setting)))
                .ToList());
            SettingList.ItemsSource = BrowserSettingsService.Categories
                .Select(category => new BrowserSettingGroup(L.Get($"Security:BrowserCategory_{category}"),
                    _settings.Where(row => row.Setting.Category == category).ToList()))
                .ToList();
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
        finally { ContentPanel.IsEnabled = true; }
    }

    private string CurrentPreset()
    {
        var applied = _settings.Where(row => row.IsOn).Select(row => row.Setting.Id).ToHashSet();
        if (applied.Count == 0) return L.Get("Security:BrowserPresetNone");
        var match = BrowserSettingsService.PresetIds.FirstOrDefault(preset => applied.SetEquals(
            BrowserSettingsService.Preset(preset).Select(setting => setting.Id)
                .Where(id => _settings.Any(row => row.Setting.Id == id && row.State != BrowserSettingState.Unavailable))));
        return L.Get(match is null ? "Security:BrowserPresetCustom" : $"Security:BrowserPreset_{match}");
    }

    /// <summary>Settings in the saved (or imported) selection that are not on yet.</summary>
    private List<BrowserSetting> SavedPending()
    {
        var saved = UserDataService.Instance.LoadBrowserSettings().ToHashSet();
        return _settings.Where(row => saved.Contains(row.Setting.Id) && !row.IsOn && row.State != BrowserSettingState.Unavailable)
            .Select(row => row.Setting).ToList();
    }

    private void OpenPage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: BrowserRow row, Tag: string url }) return;
        try { Process.Start(new ProcessStartInfo(row.Browser.ExePath, url))?.Dispose(); }
        catch (Exception ex) { _ = AppDialog.ShowErrorAsync(Window.GetWindow(this), row.Browser.Name, ex.Message); }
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
            .Where(setting => _settings.Any(row => row.Setting == setting && !row.IsOn && row.State != BrowserSettingState.Unavailable))
            .ToList(), apply: true);
    }

    private async void ApplySaved_Click(object sender, RoutedEventArgs e) =>
        await ChangeAsync(L.Get("Security:BrowserApplySaved"), SavedPending(), apply: true);

    private async void RestoreAll_Click(object sender, RoutedEventArgs e) =>
        await ChangeAsync(L.Get("Security:BrowserRestoreAll"), _settings.Where(row => row.Managed).Select(row => row.Setting).ToList(), apply: false);

    private async Task ChangeAsync(string title, IReadOnlyCollection<BrowserSetting> settings, bool apply)
    {
        var owner = Window.GetWindow(this);
        try
        {
            if (settings.Count == 0) return;
            var running = BrowserSettingsService.RunningBrowsers(settings);
            if (running.Count > 0)
            {
                await AppDialog.ShowWarningAsync(owner, title, L.Format("Security:BrowserCloseFirst", string.Join(", ", running)));
                return;
            }
            var preview = string.Join("\n", settings.SelectMany(setting => setting.IsFlag
                ? [L.Format("Security:BrowserFlagPreview", setting.Flag, string.Join(", ", setting.FlagBrowsers.Select(browser => BrowserSettingsService.BrowserNames[browser])))]
                : BrowserSettingsService.Changes(setting).Select(change => apply ? change.ToRegCommand() : $"{change.KeyPath}\\{change.ValueName}")));
            var names = string.Join("\n", settings.Select(setting => "• " + L.Get($"Security:BrowserSetting_{setting.Id}")));
            if (!await AppDialog.ConfirmAsync(owner, title,
                    L.Format(apply ? "Security:BrowserSettingApplyConfirm" : "Security:BrowserSettingRestoreConfirm", names, preview),
                    L.Get(apply ? "Tweaks:Apply" : "Devices:RestoreOriginal"), L.Get("UI:Cancel"))) return;
            ContentPanel.IsEnabled = false;
            var done = apply ? await BrowserSettingsService.ApplyAsync(settings) : await BrowserSettingsService.RestoreAsync(settings);
            if (done) BrowserSettingsService.Remember(settings, apply);
            else await AppDialog.ShowErrorAsync(owner, L.Get("Devices:ApplyFailedTitle"), L.Get("Security:BrowserActionFailed"));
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
