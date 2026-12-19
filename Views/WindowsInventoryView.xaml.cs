using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using TweakHub.Localization;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views;

internal enum WindowsInventoryKind { Storage, Graphics, Apps }

public partial class WindowsInventoryView : UserControl
{
    private readonly WindowsInventoryKind _kind;

    public sealed record InstalledPackage(string Name, string Version, string PackageFamilyName, bool NonRemovable)
    {
        public string Display => $"{Name} · {Version}";
    }

    internal WindowsInventoryView(WindowsInventoryKind kind)
    {
        _kind = kind;
        InitializeComponent();
        DescriptionText.Text = L.Get($"Devices:Inventory{kind}Description");
        switch (kind)
        {
            case WindowsInventoryKind.Storage:
                CompressButton.Visibility = DecompressButton.Visibility = Visibility.Visible;
                break;
            case WindowsInventoryKind.Graphics:
                SettingsButton.Content = L.Get("Devices:InventoryGraphicsSettings");
                SettingsButton.Visibility = Visibility.Visible;
                break;
            case WindowsInventoryKind.Apps:
                PackageLists.Visibility = Visibility.Visible;
                ReportText.Visibility = Visibility.Collapsed;
                ProvisionedButton.Visibility = SelectedAppButton.Visibility = SettingsButton.Visibility = Visibility.Visible;
                SettingsButton.Content = L.Get("Devices:InventoryAppsSettings");
                ProvisionedApps.Text = L.Get("Devices:InventoryProvisionedHint");
                break;
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    internal Task RefreshAsync() => ShowProgressAsync(async () =>
    {
        switch (_kind)
        {
            case WindowsInventoryKind.Storage:
                await LoadStorageAsync();
                break;
            case WindowsInventoryKind.Graphics:
                var devices = await DeviceService.Instance.GetDevicesAsync();
                var gpus = devices.Where(device => device.Present && device.Class.Equals("Display", StringComparison.OrdinalIgnoreCase))
                    .Select(device => $"{device.DisplayName}  [{device.Id}]");
                ReportText.Text = string.Join(Environment.NewLine, gpus.DefaultIfEmpty(L.Get("Devices:InventoryEmpty")));
                break;
            case WindowsInventoryKind.Apps:
                const string script = """
                    $apps = @(Get-AppxPackage -ErrorAction Stop | Where-Object { -not $_.IsFramework -and -not $_.IsResourcePackage } |
                        Sort-Object Name | ForEach-Object {
                            [pscustomobject]@{ Name = $_.Name; Version = [string]$_.Version
                                PackageFamilyName = $_.PackageFamilyName; NonRemovable = [bool]$_.NonRemovable }
                        })
                    ConvertTo-Json -InputObject $apps -Compress
                    """;
                var output = await RunAsync(script + PowerShellService.AsciiJson);
                CurrentApps.ItemsSource = JsonSerializer.Deserialize<InstalledPackage[]>(output) ?? [];
                if (CurrentApps.Items.Count == 0) StatusText.Text = L.Get("Devices:InventoryEmpty");
                break;
        }
    });

    private async Task LoadStorageAsync()
    {
        var root = Path.GetPathRoot(Environment.SystemDirectory)!;
        var disk = new DriveInfo(root);
        ReportText.Text = L.Format("Devices:InventoryDiskSpace", root, disk.AvailableFreeSpace / 1073741824d, disk.TotalSize / 1073741824d);
        var compact = await RunAsync("""
            & (Join-Path $env:SystemRoot 'System32\compact.exe') /CompactOS:query
            # The query can report the current state via a non-zero status (102 for automatic non-Compact).
            if ($LASTEXITCODE -notin @(0, 100, 101, 102, 103)) { exit $LASTEXITCODE }
            exit 0
            """);
        ReportText.Text += $"\n\nCompactOS\n{compact}";
        var trim = await RunAsync("""
            & (Join-Path $env:SystemRoot 'System32\fsutil.exe') behavior query DisableDeleteNotify
            exit $LASTEXITCODE
            """);
        ReportText.Text += $"\n\n{L.Get("Devices:InventoryTrim")}\n{trim}";
        var reserved = await RunAsync("""
            & (Join-Path $env:SystemRoot 'System32\dism.exe') /Online /Get-ReservedStorageState
            exit $LASTEXITCODE
            """, administrator: true);
        ReportText.Text += $"\n\n{L.Get("Devices:InventoryReserved")}\n{reserved}";
    }

    private async void Compress_Click(object sender, RoutedEventArgs e) => await ChangeCompressionAsync(compress: true);

    private async void Decompress_Click(object sender, RoutedEventArgs e) => await ChangeCompressionAsync(compress: false);

    private async Task ChangeCompressionAsync(bool compress)
    {
        var key = compress ? "InventoryCompress" : "InventoryDecompress";
        if (!await AppDialog.ConfirmAsync(Window.GetWindow(this), L.Get($"Devices:{key}"),
                L.Get($"Devices:{key}Confirm"), L.Get($"Devices:{key}"), L.Get("UI:Cancel"))) return;
        await ShowProgressAsync(async () =>
        {
            var mode = compress ? "always" : "never";
            await RunAsync($"& (Join-Path $env:SystemRoot 'System32\\compact.exe') /CompactOS:{mode}\nexit $LASTEXITCODE", administrator: true, minutes: 90);
            await LoadStorageAsync();
        });
    }

    private async void Provisioned_Click(object sender, RoutedEventArgs e) => await ShowProgressAsync(async () =>
    {
        var output = await RunAsync("""
            Get-AppxProvisionedPackage -Online -ErrorAction Stop | Sort-Object DisplayName |
                ForEach-Object { '{0} · {1}' -f $_.DisplayName, $_.Version }
            """, administrator: true);
        ProvisionedApps.Text = output.Length > 0 ? output : L.Get("Devices:InventoryEmpty");
    });

    private void CurrentApps_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var package = CurrentApps.SelectedItem as InstalledPackage;
        SelectedAppButton.IsEnabled = package is { NonRemovable: false } && package.PackageFamilyName.Length > 0;
        StatusText.Text = package is null ? string.Empty : L.Get(package.NonRemovable
            ? "Devices:InventoryAppProtected" : "Devices:InventoryAppScope");
    }

    private async void Settings_Click(object sender, RoutedEventArgs e) => await OpenSettingsAsync(
        _kind == WindowsInventoryKind.Graphics ? "ms-settings:display-advancedgraphics" : "ms-settings:appsfeatures");

    private async void SelectedApp_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentApps.SelectedItem is InstalledPackage { NonRemovable: false } package && package.PackageFamilyName.Length > 0)
            await OpenSettingsAsync("ms-settings:appsfeatures-app?" + Uri.EscapeDataString(package.PackageFamilyName));
    }

    private async Task OpenSettingsAsync(string uri)
    {
        try { SecurityService.OpenSettings(uri); }
        catch (Win32Exception ex) { await AppDialog.ShowErrorAsync(Window.GetWindow(this), SettingsButton.Content.ToString()!, ex.Message); }
    }

    private async Task ShowProgressAsync(Func<Task> action)
    {
        Actions.IsEnabled = false;
        StatusText.Text = string.Empty;
        Loading.Show(L.Get("Devices:InventoryLoading"));
        try { await action(); }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or IOException or UnauthorizedAccessException or Win32Exception)
        {
            StatusText.Text = ex.Message;
        }
        finally
        {
            Loading.Hide();
            Actions.IsEnabled = true;
        }
    }

    private static async Task<string> RunAsync(string script, bool administrator = false, int minutes = 3)
    {
        var result = await PowerShellService.Instance.ExecuteScriptAsync("$ErrorActionPreference = 'Stop'\n" + script,
            administrator, TimeSpan.FromMinutes(minutes));
        if (!result.Success)
            throw new InvalidOperationException(result.Error.Length > 0 ? result.Error.Trim() : result.Output.Trim());
        return result.Output.Trim();
    }
}
