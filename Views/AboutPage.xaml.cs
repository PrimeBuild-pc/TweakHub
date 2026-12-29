using System.Diagnostics;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Navigation;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

public partial class AboutPage : Page
{
    private readonly ThemeService _themeService = ThemeService.Instance;

    public AboutPage()
    {
        InitializeComponent();
        VersionText.Text = $"TweakHub v{UpdateService.CurrentVersion}";
        DataPathText.Text = L.Format("UI:DataLocation", UserDataService.Instance.DataDirectory);
        if (UserDataService.HasLegacyUndoData(UserDataService.Instance.DataDirectory))
            ProfileResultText.Text = L.Get("UI:LegacyUndoAvailable");
        LoadAppearanceControls();
        LoadLaunchWithoutUac();
    }

    private void LoadLaunchWithoutUac()
    {
        var state = ElevatedLaunch.State;
        LaunchWithoutUacToggle.IsEnabled = state == LaunchWithoutUacState.Available;
        LaunchWithoutUacToggle.IsOn = ElevatedLaunch.IsEnabled;
        SetLaunchWithoutUacStatus(state switch
        {
            LaunchWithoutUacState.UnprotectedFolder => L.Get("UI:LaunchWithoutUacUnprotected"),
            LaunchWithoutUacState.NeedsAdministrator => L.Get("UI:LaunchWithoutUacNeedsAdministrator"),
            _ => string.Empty
        });
        // Only after a declined prompt at launch: one restart instead of a prompt for every change.
        RestartElevatedButton.Visibility = Elevation.CanRestartElevated ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RestartElevated_Click(object sender, RoutedEventArgs e) => App.RestartElevated();

    private void SetLaunchWithoutUacStatus(string message)
    {
        LaunchWithoutUacStatus.Text = message;
        LaunchWithoutUacStatus.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void LaunchWithoutUac_Toggled(object sender, RoutedEventArgs e)
    {
        // Showing the current state also raises the event.
        if (LaunchWithoutUacToggle.IsOn == ElevatedLaunch.IsEnabled) return;
        try
        {
            ElevatedLaunch.SetEnabled(LaunchWithoutUacToggle.IsOn);
            LoadLaunchWithoutUac();
        }
        catch (Exception ex)
        {
            LoadLaunchWithoutUac(); // what Windows has now
            SetLaunchWithoutUacStatus(L.Format("UI:LaunchWithoutUacFailed", ex.Message));
        }
    }

    private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch { }
        e.Handled = true;
    }

    private void LoadAppearanceControls()
    {
        ThemeModeComboBox.SelectedValue = _themeService.ThemeMode;
        UseSystemAccentToggle.IsOn = _themeService.UseSystemAccent;
        AccentColorTextBox.Text = _themeService.UseSystemAccent ? "#0078D4" : _themeService.CustomAccent;
        TransparencyToggle.IsOn = _themeService.TransparencyEnabled;
        if (LanguageComboBox.Items.Count == 1)
            foreach (var (code, name) in L.Languages)
                LanguageComboBox.Items.Add(new ComboBoxItem { Content = name, Tag = code });
        LanguageComboBox.SelectedValue = L.Normalize(UserDataService.Instance.LoadAppearance().Language);
        UpdateAccentInput();
    }

    private void UseSystemAccent_Changed(object sender, RoutedEventArgs e) => UpdateAccentInput();

    private void UpdateAccentInput()
    {
        if (AccentColorTextBox != null)
            AccentColorTextBox.IsEnabled = !UseSystemAccentToggle.IsOn;
    }

    private void ApplyAppearance_Click(object sender, RoutedEventArgs e)
    {
        var mode = ThemeModeComboBox.SelectedValue as string ?? "System";
        var language = LanguageComboBox.SelectedValue as string ?? "System";
        if (_themeService.SetPreferences(mode, UseSystemAccentToggle.IsOn,
                AccentColorTextBox.Text, TransparencyToggle.IsOn, language, out var error))
        {
            AppearanceResultText.Text = L.Get(L.RequiresRestart(language) ? "UI:AppliedRestartLanguage" : "UI:Applied");
        }
        else
        {
            AppearanceResultText.Text = error;
        }
    }

    private void ExportProfile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = L.Get("UI:ProfileSaveFilter"),
            FileName = $"TweakHub-profile-{DateTime.Now:yyyyMMdd}.tweakhub.json"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            UserDataService.Instance.ExportProfile(dialog.FileName);
            ProfileResultText.Text = L.Get("UI:ProfileExported");
        }
        catch (Exception ex)
        {
            ProfileResultText.Text = ex.Message;
        }
    }

    private async void ImportProfile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = L.Get("UI:ProfileOpenFilter")
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var summary = UserDataService.Instance.InspectProfile(dialog.FileName);
            if (!await AppDialog.ConfirmAsync(Window.GetWindow(this), L.Get("UI:ImportProfileTitle"),
                    L.Format("UI:ImportProfileSummary", summary.Scripts, summary.Tweaks, summary.Tools, summary.Playbooks),
                    L.Get("UI:Import"), L.Get("UI:Cancel"))) return;
            var result = UserDataService.Instance.ImportProfile(dialog.FileName);
            _themeService.ImportAppearance(result.Appearance);
            ShortcutService.Instance.Initialize();
            (Application.Current.MainWindow as MainWindow)?.ResetPages();
            LoadAppearanceControls();
            var message = L.Format("UI:ProfileImportedSummary",
                result.Scripts, result.Tweaks, result.Tools, result.Playbooks, result.RecoveryPath)
                + (L.RequiresRestart(result.Appearance.Language) ? Environment.NewLine + L.Get("UI:ProfileImportedRestart") : string.Empty);
            ProfileResultText.Text = L.Get("UI:ProfileImported");
            await AppDialog.ShowAsync(Window.GetWindow(this), L.Get("UI:ImportProfileTitle"), message);
        }
        catch (Exception ex)
        {
            ProfileResultText.Text = ex.Message;
        }
    }

    private async void ImportPreviousCopy_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = L.Get("UI:PreviousDataPickTitle") };
        if (dialog.ShowDialog() != true) return;
        var owner = Window.GetWindow(this);
        try
        {
            if (UserDataService.FindDataDirectory(dialog.FolderName) is not { } source)
            {
                await AppDialog.ShowErrorAsync(owner, L.Get("UI:PreviousDataTitle"), L.Get("UI:PreviousDataNotFound"));
                return;
            }
            var userData = UserDataService.Instance;
            var sameDirectory = userData.IsCurrentDataDirectory(source);
            if (!sameDirectory && !await AppDialog.ConfirmAsync(owner, L.Get("UI:PreviousDataTitle"),
                    L.Format("UI:PreviousDataConfirm", source), L.Get("UI:Import"), L.Get("UI:Cancel"))) return;

            var adoptLegacy = UserDataService.HasLegacyUndoData(source) &&
                await AppDialog.ConfirmAsync(owner, L.Get("UI:PreviousDataTitle"), L.Get("UI:LegacyUndoConfirm"),
                    L.Get("UI:Import"), L.Get("UI:LegacyUndoSkip"), DialogKind.Warning);
            if (sameDirectory)
            {
                if (!adoptLegacy) return;
                var adopted = userData.AdoptLegacyUndoData();
                var summary = L.Format("UI:LegacyUndoCopied", adopted.Copied) + KeptUndoMessage(adopted.Kept);
                await AppDialog.ShowAsync(owner, L.Get("UI:PreviousDataTitle"), summary);
                if (adopted.Copied > 0) App.Restart();
                return;
            }

            var result = userData.ImportPreviousData(source, AppDataPath.AppsPath, adoptLegacy);
            var profile = result.Profile;
            var message = L.Format("UI:PreviousDataImported", profile.Scripts, profile.Tweaks, profile.Tools, profile.Playbooks,
                result.UndoFiles, result.AppFiles, profile.RecoveryPath);
            await AppDialog.ShowAsync(owner, L.Get("UI:PreviousDataTitle"), message + KeptUndoMessage(result.KeptCurrent));
            // Services loaded their data at startup and would overwrite the imported files: start fresh.
            App.Restart();
        }
        catch (Exception ex)
        {
            ProfileResultText.Text = ex.Message;
        }
    }

    private static string KeptUndoMessage(IReadOnlyList<string> files) => files.Count == 0 ? string.Empty :
        Environment.NewLine + Environment.NewLine + L.Format("UI:PreviousDataKept", string.Join(", ", files));

    private async void ExportHardwareReport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = L.Get("UI:HardwareReportExport"),
            Filter = "JSON (*.json)|*.json",
            FileName = "TweakHub-Hardware.json"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        ExportHardwareReportButton.IsEnabled = false;
        SetHardwareReportStatus(L.Get("UI:HardwareReportCollecting"));
        try
        {
            await HardwareReportService.ExportAsync(dialog.FileName);
            SetHardwareReportStatus(L.Format("UI:HardwareReportSaved", dialog.FileName));
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Hardware report export failed: {0}", ex.GetType().Name);
            SetHardwareReportStatus(L.Get("UI:HardwareReportFailed"));
        }
        finally
        {
            ExportHardwareReportButton.IsEnabled = true;
        }
    }

    private void OpenHardwareReportIssue_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/PrimeBuild-pc/TweakHub/issues/73") { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            SetHardwareReportStatus(L.Get("UI:HardwareReportOpenFailed"));
        }
    }

    private void SetHardwareReportStatus(string message)
    {
        HardwareReportStatus.Text = message;
        UIElementAutomationPeer.FromElement(HardwareReportStatus)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private async void CheckForUpdates_Click(object sender, RoutedEventArgs e)
    {
        CheckForUpdatesButton.IsEnabled = false;
        UpdateStatusText.Text = L.Get("UI:Checking");
        await UpdateService.Instance.CheckAndPromptAsync(Window.GetWindow(this), showNoUpdate: true);
        UpdateStatusText.Text = L.Get("UI:CheckedJustNow");
        CheckForUpdatesButton.IsEnabled = true;
    }
}
