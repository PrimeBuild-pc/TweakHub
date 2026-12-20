using System.ComponentModel;
using System.IO;
using System.Security.Principal;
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
    private readonly Dictionary<string, WindowsAppPackage> _removedApps = new(StringComparer.OrdinalIgnoreCase);
    private bool _busy;

    private sealed record AppRow(WindowsAppPackage? Installed, WindowsAppCatalogEntry? Catalog, WindowsAppPackage? Recovery)
    {
        public string Name => Catalog?.Name ?? Installed!.Name;

        public string Display => Installed is { } package
            ? $"{Name} · {package.Version} · {L.Get(package.Protected ? "Devices:InventoryAppProtected"
                : package.CanRemove ? "Devices:InventoryAppReady" : "Devices:InventoryAppUseSettings")}"
            : $"{Name} · {L.Get(Recovery is null ? "Devices:InventoryAppStoreAvailable" : "Devices:InventoryAppLocalAvailable")}";
    }

    internal WindowsInventoryView(WindowsInventoryKind kind)
    {
        _kind = kind;
        InitializeComponent();
        DescriptionText.Text = L.Get($"Devices:Inventory{kind}Description");
        switch (kind)
        {
            case WindowsInventoryKind.Storage:
                CompressButton.Visibility = DecompressButton.Visibility = DiskHealthButton.Visibility = Visibility.Visible;
                break;
            case WindowsInventoryKind.Graphics:
                SettingsButton.Content = L.Get("Devices:InventoryGraphicsSettings");
                SettingsButton.Visibility = Visibility.Visible;
                break;
            case WindowsInventoryKind.Apps:
                PackageLists.Visibility = Visibility.Visible;
                ReportText.Visibility = Visibility.Collapsed;
                ProvisionedButton.Visibility = SelectedAppButton.Visibility = SettingsButton.Visibility = Visibility.Visible;
                RemoveAppsButton.Visibility = RestoreAppButton.Visibility = StoreAppButton.Visibility = Visibility.Visible;
                SettingsButton.Content = L.Get("Devices:InventoryAppsSettings");
                ProvisionedApps.Text = L.Get("Devices:InventoryProvisionedHint");
                break;
        }
    }

    private void DiskHealth_Click(object sender, RoutedEventArgs e) =>
        new DiagnosticsWorkshopWindow(Window.GetWindow(this), initial: "DiskHealth").ShowDialog();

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
                await LoadAppsAsync();
                break;
        }
    });

    private async Task LoadAppsAsync()
    {
        var installed = await WindowsAppsService.ListAsync();
        var rows = installed.Select(package => new AppRow(package, package.Catalog, null)).ToList();
        foreach (var entry in WindowsAppsService.Catalog)
        {
            if (installed.Any(package => package.Family.Equals(entry.Family, StringComparison.OrdinalIgnoreCase)))
            {
                _removedApps.Remove(entry.Family);
                continue;
            }
            var recovery = _removedApps.GetValueOrDefault(entry.Family);
            rows.Add(new(null, entry, File.Exists(recovery?.ManifestPath) ? recovery : null));
        }
        CurrentApps.ItemsSource = rows.OrderBy(row => row.Catalog is null).ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase);
    }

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
        var selected = CurrentApps.SelectedItems.Cast<AppRow>().ToArray();
        var single = selected.Length == 1 ? selected[0] : null;
        SelectedAppButton.IsEnabled = single?.Installed is { Protected: false, Family.Length: > 0 };
        RemoveAppsButton.IsEnabled = selected.Length > 0 && selected.All(row => row.Installed?.CanRemove == true);
        RestoreAppButton.IsEnabled = single?.Recovery is not null;
        StoreAppButton.IsEnabled = single is { Installed: null, Catalog: not null };
    }

    private async void RemoveApps_Click(object sender, RoutedEventArgs e)
    {
        var selected = CurrentApps.SelectedItems.Cast<AppRow>().ToArray();
        if (selected.Length == 0 || selected.Any(row => row.Installed?.CanRemove != true)) return;
        var packages = selected.Select(row => row.Installed!).DistinctBy(package => package.Family).ToArray();
        var title = L.Get("Devices:InventoryAppRemove");
        using var identity = WindowsIdentity.GetCurrent();
        var impacts = string.Join(Environment.NewLine + Environment.NewLine, packages.Select(package =>
        {
            var entry = package.Catalog!;
            return $"• {entry.Name} · {package.Version}{Environment.NewLine}{L.Get(entry.RemovalImpactKey)}";
        }));
        var message = L.Format("Devices:InventoryAppRemoveConfirm", identity.Name, impacts)
            + Environment.NewLine + Environment.NewLine + L.Get("Devices:InventoryAppReinstallHint");
        if (!await AppDialog.ConfirmAsync(Window.GetWindow(this), title, message,
                title, L.Get("UI:Cancel"), DialogKind.Warning)) return;
        await ShowProgressAsync(async () =>
        {
            // Keep the verified identities in memory before starting, even if a timeout interrupts the batch.
            foreach (var package in packages) _removedApps[package.Family] = package;
            WindowsAppChange[] results;
            try { results = await WindowsAppsService.RemoveAsync(packages); }
            finally { await LoadAppsAsync(); }
            var lines = packages.Select(package =>
                FormatAppChange(package.Catalog!.Name, results.FirstOrDefault(result => result.Family == package.Family), "Devices:InventoryAppRemoved"));
            await AppDialog.ShowAsync(Window.GetWindow(this), title, string.Join(Environment.NewLine, lines));
        });
    }

    private async void RestoreApp_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentApps.SelectedItems.Count != 1 || CurrentApps.SelectedItem is not AppRow { Recovery: { } recovery } row) return;
        await ShowProgressAsync(async () =>
        {
            WindowsAppChange result;
            try { result = await WindowsAppsService.RestoreAsync(recovery); }
            finally { await LoadAppsAsync(); }
            StatusText.Text = FormatAppChange(row.Name, result, "Devices:InventoryAppRestored");
        });
    }

    private async void StoreApp_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentApps.SelectedItems.Count == 1 && CurrentApps.SelectedItem is AppRow { Installed: null, Catalog: { } entry })
            await OpenSettingsAsync($"ms-windows-store://pdp/?ProductId={entry.ProductId}");
    }

    private static string FormatAppChange(string name, WindowsAppChange? result, string successKey) =>
        $"{name} · {L.Get(result?.Success == true ? successKey : "Devices:InventoryAppNotCompleted")}"
        + (string.IsNullOrEmpty(result?.Detail) ? "" : $" · {result.Detail}");

    private async void Settings_Click(object sender, RoutedEventArgs e) => await OpenSettingsAsync(
        _kind == WindowsInventoryKind.Graphics ? "ms-settings:display-advancedgraphics" : "ms-settings:appsfeatures");

    private async void SelectedApp_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentApps.SelectedItems.Count == 1 && CurrentApps.SelectedItem is AppRow { Installed: { Protected: false, Family.Length: > 0 } package })
            await OpenSettingsAsync("ms-settings:appsfeatures-app?" + Uri.EscapeDataString(package.Family));
    }

    private async Task OpenSettingsAsync(string uri)
    {
        try { SecurityService.OpenSettings(uri); }
        catch (Win32Exception ex) { await AppDialog.ShowErrorAsync(Window.GetWindow(this), SettingsButton.Content.ToString()!, ex.Message); }
    }

    private async Task ShowProgressAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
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
            _busy = false;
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
