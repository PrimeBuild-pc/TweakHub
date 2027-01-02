using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using TweakHub.Localization;
using TweakHub.Models;
using TweakHub.Services;
using TweakHub.Views.Dialogs;

namespace TweakHub.Views
{
    public partial class ExternalToolsPage : Page
    {
        internal sealed class ToolItem : INotifyPropertyChanged
        {
            private readonly Action<ToolItem> _selectionChanged;
            private bool? _isInstalled;
            private bool _isSelected;

            public ToolItem(ExternalTool tool, Action<ToolItem> selectionChanged, bool? isInstalled, bool isSelected, InstalledTool? local = null)
            {
                Tool = tool;
                _selectionChanged = selectionChanged;
                _isInstalled = isInstalled;
                LocalInstallation = local;
                _isSelected = isSelected && CanSelect;
            }

            public event PropertyChangedEventHandler? PropertyChanged;

            public ExternalTool Tool { get; }
            public ThirdPartyScript? Script => Tool.IsCustom ? null :
                ThirdPartyScriptService.MariusHeier.FirstOrDefault(script => script.PageUrl == Tool.DownloadUrl);
            public bool HasDriverLauncher => !Tool.IsCustom &&
                Tool.WingetId is "lostindark.DriverStoreExplorer" or "GlennDelahoy.SnappyDriverInstallerOrigin";
            public bool HasLauncher => InstalledToolInventory.HasLauncher(Tool);
            private bool CanOpenFolder => HasLauncher && LocalInstallation is { Executable: null, Location: not null };
            public string? SecondaryAction => Script is not null ? L.Get("Devices:ScriptRun")
                : IsManagedSecurityTool ? L.Get("Tools:OpenProject")
                : IsHidusbf ? L.Get("Tools:HidusbfManage")
                : Tool.ReleasesUrl is not null ? L.Get("Tools:OpenReleases")
                : HasLauncher && CanUninstall ? L.Get("Devices:DriverOpenTool") : null;
            public bool CanRunSecondaryAction => SecondaryAction is not null;
            public string SecondaryAutomationName => $"{Tool.Name}. {SecondaryAction}";
            public bool IsManagedSecurityTool => SecurityToolInstaller.CanRunInstallers &&
                (SecurityToolInstaller.IsTorlink(Tool) || SecurityToolInstaller.IsWiretap(Tool));
            public bool HasManagedReleaseLink => IsManagedSecurityTool && Tool.ReleasesUrl is not null;
            public bool IsHidusbf => !Tool.IsCustom && Tool.DownloadUrl == HidusbfService.ProjectUrl;
            public bool IsWinget => !string.IsNullOrWhiteSpace(Tool.WingetId);
            public InstalledTool? LocalInstallation { get; private set; }
            public bool CanSelect => CanUninstall || IsWinget && _isInstalled == false && LocalInstallation is null;
            public bool CanRunAction => !IsWinget || CanSelect || LocalInstallation?.Executable is not null || CanOpenFolder;
            public bool CanUninstall => IsWinget && _isInstalled == true;
            public string ActionText => CanUninstall ? $"{L.Get("Tools:Installed")} · {L.Get("Tools:UpdatePackage")}"
                : CanOpenFolder ? L.Get("Tools:OpenFolder")
                : LocalInstallation is not null ? L.Get(LocalInstallation.Executable is null ? "Tools:Installed" : "Devices:DriverOpenTool")
                : IsManagedSecurityTool ? L.Get("Tools:InstallAndOpen")
                : CanRunAction ? GetActionText(Tool) : L.Get("Maintenance:Unknown");
            public string ActionIcon => !CanUninstall && LocalInstallation is not null
                ? CanOpenFolder ? "\uE838" : LocalInstallation.Executable is null ? "\uE73E" : "\uE8A7"
                : IsManagedSecurityTool ? "\uE896" : CanRunAction ? GetDownloadIcon(Tool) : "\uE9CE";
            public string ToolIcon => ShortcutService.CategoryIcon(Tool.Category);
            public string AutomationName => $"{Tool.Name}. {ActionText}";
            public string SelectAutomationName => L.Format("Tools:SelectToolNamed", Tool.Name);
            public string EditAutomationName => L.Format("Tools:EditToolNamed", Tool.Name);
            public string DeleteAutomationName => L.Format("Tools:DeleteToolNamed", Tool.Name);
            public string UninstallAutomationName => L.Format("Tools:UninstallNamed", Tool.Name);

            /// <summary>Why First setup suggests it on this PC; null when it does not.</summary>
            public string? Reason { get; set; }

            public bool? IsInstalled => _isInstalled;

            internal void UpdateInventory(bool? wingetInstalled, InstalledTool? local)
            {
                if (_isInstalled == wingetInstalled && LocalInstallation == local) return;
                _isInstalled = wingetInstalled;
                LocalInstallation = local;
                if (!CanSelect) IsSelected = false;
                Raise(nameof(IsInstalled), nameof(CanSelect), nameof(CanRunAction), nameof(CanUninstall), nameof(ActionText), nameof(ActionIcon), nameof(AutomationName),
                    nameof(SecondaryAction), nameof(CanRunSecondaryAction), nameof(SecondaryAutomationName));
            }

            public bool IsSelected
            {
                get => _isSelected;
                set
                {
                    if (_isSelected == value || (value && !CanSelect)) return;
                    _isSelected = value;
                    Raise(nameof(IsSelected));
                    _selectionChanged(this);
                }
            }

            private void Raise(params string[] names)
            {
                foreach (var name in names)
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            }
        }

        internal const string GamingPreset = "Tools:PresetGaming";
        /// <summary>The first presets of the list, offered as buttons in First setup.</summary>
        internal const int SetupPresetCount = 3;

        // Winget ids per preset, checked against the catalogue by a test.
        private static readonly string[] EssentialApps =
            ["TheDocumentFoundation.LibreOffice", "SumatraPDF.SumatraPDF", "Notepad++.Notepad++", "M2Team.NanaZip", "VideoLAN.VLC",
             "DuongDieuPhap.ImageGlass", "voidtools.Everything", "Microsoft.PowerToys"];

        internal static readonly (string NameKey, string[] WingetIds)[] Presets =
        [
            ("Tools:PresetEssential", ["Mozilla.Firefox", .. EssentialApps]),
            ("Tools:PresetPrivacy", ["Brave.Brave", .. EssentialApps, "KeePassXCTeam.KeePassXC", "BleachBit.BleachBit", "LocalSend.LocalSend", "OpenWhisperSystems.Signal"]),
            (GamingPreset, ["Mozilla.Firefox", .. EssentialApps, "Valve.Steam", "Discord.Discord", "Guru3D.RTSS", "Guru3D.Afterburner", "REALiX.HWiNFO"]),
            ("Tools:PresetDiagnostics", ["CPUID.CPU-Z", "CPUID.HWMonitor", "TechPowerUp.GPU-Z", "Microsoft.Sysinternals.ProcessExplorer", "Microsoft.Sysinternals.Autoruns"]),
            ("Tools:PresetLatency", ["Resplendence.LatencyMon", "Microsoft.Sysinternals.RAMMap", "Microsoft.Sysinternals.ProcessMonitor", "Intel.PresentMon", "BitSum.ParkControl"]),
            ("Tools:PresetGpu", ["Guru3D.Afterburner", "Guru3D.RTSS", "TechPowerUp.GPU-Z", "Wagnardsoft.DisplayDriverUninstaller"]),
            ("Tools:PresetUtilities", ["Microsoft.PowerToys", "voidtools.Everything", "AntibodySoftware.WizTree", "ShareX.ShareX"]),
        ];

        private sealed record ToolGroup(
            string Name,
            string Icon,
            string CountText,
            IReadOnlyList<ToolItem> Tools)
        {
            public bool IsExpanded { get; set; } = true;
            /// <summary>The first group, with the preset buttons above its tools.</summary>
            public bool IsSetup { get; init; }
        }

        private readonly ShortcutService _shortcutService;
        private readonly ToolDownloadService _downloadService;
        private readonly IProgress<ToolProgress> _progress;
        private SetupHardware? _hardware;
        private bool _gaming;
        private string _searchQuery = string.Empty;
        private bool _favoritesOnly;
        private bool _expanded = true;
        private readonly string? _onlyCategory;
        private readonly Dictionary<string, ToolItem> _items = new();
        private readonly HashSet<string> _selectedKeys = new();
        private HashSet<string>? _installedIds;
        private InstalledToolInventory.Entry[] _localInventory = [];

        /// <param name="onlyCategory">Shows one catalog category, hosted inside a section page that already has its own heading.</param>
        public ExternalToolsPage(string? onlyCategory = null)
        {
            _onlyCategory = onlyCategory;
            InitializeComponent();
            if (_onlyCategory != null)
            {
                // Hosted inside SecurityPage, which already shows the heading.
                RootGrid.Margin = new Thickness(0);
                HeaderText.Visibility = Visibility.Collapsed;
                AddToolButton.Visibility = Visibility.Collapsed;
            }
            _shortcutService = ShortcutService.Instance;
            _downloadService = ToolDownloadService.Instance;
            _progress = new Progress<ToolProgress>(OnDownloadProgress);
            Loaded += ExternalToolsPage_Loaded;
        }

        /// <summary>Opens the catalog on one tool, with no other filter hiding it.</summary>
        internal void ShowTool(string name)
        {
            FavoritesOnlyButton.IsChecked = false;
            InstalledOnlyCheckBox.IsChecked = false;
            SearchBox.Text = name;
        }

        private async void ExternalToolsPage_Loaded(object sender, RoutedEventArgs e)
        {
            if (ToolsControl.ItemsSource is null)
                CatalogLoading.Show(L.Get("UI:ProgressWindowPleaseWait"));
            try
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (!IsLoaded) return;
                _shortcutService.LoadExternalTools();
                if (_onlyCategory is null) _hardware = await Task.Run(() => SetupHardware.Current);
                LoadExternalTools();
                _ = RefreshInstalledAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ExternalToolsPage load failed: {ex}");
                ShowLoadError();
            }
            finally
            {
                CatalogLoading.Hide();
            }
        }

        private void LoadExternalTools()
        {
            var catalogKeys = _shortcutService.ExternalTools.Select(ShortcutService.FavoriteKey).ToHashSet();
            foreach (var key in _items.Keys.Where(key => !catalogKeys.Contains(key)).ToArray())
            {
                _items.Remove(key);
                _selectedKeys.Remove(key);
            }
            LoadErrorText.Visibility = Visibility.Collapsed;
            ToolsControl.ItemsSource = CreateToolGroups();
            UpdateSelectionUi();
        }

        private IReadOnlyList<ToolGroup> CreateToolGroups()
        {
            var groups = new List<ToolGroup>();
            foreach (var item in _items.Values) item.Reason = null;
            var tools = FilterTools(_shortcutService.ExternalTools, _searchQuery, _favoritesOnly, _onlyCategory).ToList();
            if (InstalledOnlyCheckBox.IsChecked == true)
                tools.RemoveAll(tool => IsInstalled(tool) != true && LocalInstallation(tool) is null);
            var favorites = tools
                .Where(tool => tool.IsFavorite)
                .OrderBy(tool => tool.Name)
                .ToList();

            if (_hardware is not null && !_favoritesOnly && InstalledOnlyCheckBox.IsChecked != true && string.IsNullOrWhiteSpace(_searchQuery))
            {
                groups.Add(new(L.Get("Tools:SetupTitle"), "\uE8F1", string.Empty,
                    SetupHardware.Recommend(_hardware, _gaming)
                        .Select(item => (item.ReasonKey, Tool: _shortcutService.ExternalTools.FirstOrDefault(tool => !tool.IsCustom && tool.Name == item.Tool)))
                        .Where(item => item.Tool is not null)
                        .Select(item =>
                        {
                            var row = CreateToolItem(item.Tool!);
                            row.Reason = L.Get(item.ReasonKey);
                            return row;
                        })
                        .ToList()) { IsSetup = true });
            }

            if (!_favoritesOnly && favorites.Count > 0)
            {
                groups.Add(new(
                    L.Get("Tools:Favorites"),
                    "\uE734",
                    $"({favorites.Count})",
                    favorites.Select(CreateToolItem).ToList()));
            }

            groups.AddRange(tools
                .OrderByDescending(tool => tool.IsFavorite)
                .ThenBy(tool => tool.Name)
                .GroupBy(tool => tool.Category)
                .OrderBy(group => ShortcutService.CategoryOrder(group.Key))
                .Select(group => new ToolGroup(
                    ShortcutService.LocalizeCategory(group.Key),
                    ShortcutService.CategoryIcon(group.Key),
                    L.Format("Tools:ToolCount", group.Count()),
                        group.Select(CreateToolItem).ToList())));

            foreach (var group in groups) group.IsExpanded = _expanded;
            return groups;
        }

        // One instance per tool, shared by the Favorites group and its category, so state changes show in both.
        private ToolItem CreateToolItem(ExternalTool tool)
        {
            var key = ShortcutService.FavoriteKey(tool);
            if (!_items.TryGetValue(key, out var item) || !ReferenceEquals(item.Tool, tool))
                _items[key] = item = new ToolItem(tool, OnSelectionChanged, IsInstalled(tool), _selectedKeys.Contains(key), LocalInstallation(tool));
            return item;
        }

        private bool? IsInstalled(ExternalTool tool) => _installedIds?.Contains(tool.WingetId);
        private InstalledTool? LocalInstallation(ExternalTool tool)
        {
            if (SecurityToolInstaller.IsTorlink(tool) && SecurityToolInstaller.CanRunInstallers && SecurityToolInstaller.TorlinkInstalled)
                return new(null, SecurityToolInstaller.FindNode());
            if (SecurityToolInstaller.IsWiretap(tool) && SecurityToolInstaller.CanRunInstallers &&
                SecurityToolInstaller.FindWiretap(_localInventory) is { } path)
                return new(Path.GetDirectoryName(path), path);
            return InstalledToolInventory.Find(tool, _localInventory);
        }

        private int _inventoryRequest;

        private async Task RefreshInstalledAsync()
        {
            var request = ++_inventoryRequest;
            var localTask = InstalledToolInventory.ReadAsync();
            var ids = await _downloadService.GetInstalledWingetIdsAsync();
            var local = await localTask;
            if (request != _inventoryRequest) return;
            _installedIds = ids;
            _localInventory = local;
            foreach (var item in _items.Values)
                item.UpdateInventory(IsInstalled(item.Tool), LocalInstallation(item.Tool));
            if (InstalledOnlyCheckBox.IsChecked == true) LoadExternalTools();
            UpdateSelectionUi();
        }

        private void OnSelectionChanged(ToolItem item)
        {
            var key = ShortcutService.FavoriteKey(item.Tool);
            if (item.IsSelected) _selectedKeys.Add(key); else _selectedKeys.Remove(key);
            UpdateSelectionUi();
        }

        private void UpdateSelectionUi()
        {
            var count = SelectedPackages(_items.Values, uninstall: false).Count();
            InstallSelectedButton.Visibility = ClearSelectionButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            InstallSelectedText.Text = L.Format("Tools:InstallOrUpdateCount", count);
            UninstallSelectedButton.Visibility = _items.Values.Any(i => i.IsSelected && i.CanUninstall) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SelectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in ((IEnumerable<ToolGroup>)ToolsControl.ItemsSource).SelectMany(group => group.Tools))
                item.IsSelected = true;
        }

        private void ClearSelection_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _items.Values.Where(item => item.IsSelected).ToList())
                item.IsSelected = false;
        }

        private void Presets_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
            foreach (var (nameKey, ids) in Presets)
            {
                var entry = new MenuItem { Header = L.Get(nameKey) };
                entry.Click += async (_, _) => await SelectPresetAsync(nameKey, ids);
                menu.Items.Add(entry);
            }
            menu.IsOpen = true;
        }

        private async void SetupPreset_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string index } button) return;
            var (nameKey, ids) = Presets[int.Parse(index)];
            button.IsEnabled = false;
            try { await SelectPresetAsync(nameKey, ids); }
            finally { button.IsEnabled = true; }
        }

        private async Task SelectPresetAsync(string nameKey, string[] ids)
        {
            // Nothing can be selected before WinGet says what is installed.
            if (_installedIds is null) await RefreshInstalledAsync();
            if (_installedIds is null)
            {
                await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get(nameKey), L.Get("Devices:DriverInventoryUnavailable"));
                return;
            }
            ClearSelection_Click(this, new RoutedEventArgs());
            foreach (var tool in _shortcutService.ExternalTools.Where(tool => ids.Contains(tool.WingetId, StringComparer.OrdinalIgnoreCase)))
                CreateToolItem(tool).IsSelected = true;
            if (_gaming == (nameKey == GamingPreset)) return;
            _gaming = !_gaming; // the gaming preset adds suggestions for this PC
            LoadExternalTools();
        }

        private async void InstallSelected_Click(object sender, RoutedEventArgs e) => await ModifySelectedAsync(false);
        private async void UninstallSelected_Click(object sender, RoutedEventArgs e) => await ModifySelectedAsync(true);

        private async Task ModifySelectedAsync(bool uninstall)
        {
            var owner = Window.GetWindow(this);
            await MainWindow.RunPackageOperationAsync(owner, async () =>
            {
                await RefreshInstalledAsync();
                var items = SelectedPackages(_items.Values, uninstall).OrderBy(i => i.Tool.Name).ToList();
                if (items.Count == 0) return false;
                string Action(ToolItem i) => L.Get(uninstall ? "Tools:Uninstall" : i.CanUninstall ? "Tools:UpdatePackage" : "Tools:Install");
                var preview = string.Join("\n", items.Select(i => $"{Action(i)} · {i.Tool.Name} ({i.Tool.WingetId})"));
                if (!await AppDialog.ConfirmAsync(owner, L.Get(uninstall ? "Tools:Uninstall" : "Tools:ApplySelection"), preview)) return false;
                var (failed, summary) = await RunPackageBatchAsync(items, _items.Values,
                    i => uninstall ? _downloadService.UninstallWithWinget(i.Tool, _progress) : InstallOrUpgradeAsync(i),
                    async () =>
                    {
                        if (ToolDownloadService.IsWingetBusy) return false;
                        await RefreshInstalledAsync();
                        return _installedIds is not null;
                    });
                _progress.Report(new("", 100, summary, true, failed.Count == 0));
                return failed.Count == 0;
            });
        }

        internal static async Task<(List<string> Failed, string Summary)> RunPackageBatchAsync(
            IReadOnlyList<ToolItem> items, IEnumerable<ToolItem> rows,
            Func<ToolItem, Task<bool>> run, Func<Task<bool>> refresh)
        {
            var failed = new List<string>();
            var inventoryOk = true;
            try
            {
                foreach (var i in items)
                {
                    var ok = await run(i);
                    if (ok)
                    {
                        foreach (var row in rows.Where(row => row.Tool.WingetId.Equals(i.Tool.WingetId, StringComparison.OrdinalIgnoreCase)))
                            row.IsSelected = false;
                    }
                    else failed.Add(i.Tool.WingetId);
                }
            }
            finally { inventoryOk = await refresh(); }
            var summary = L.Format("Tools:PackageResult", items.Count - failed.Count, items.Count) +
                (failed.Count == 0 ? "" : "\n" + string.Join("\n", failed)) +
                (inventoryOk ? "" : "\n" + L.Get("Devices:DriverInventoryUnavailable"));
            return (failed, summary);
        }

        internal static IEnumerable<ToolItem> SelectedPackages(IEnumerable<ToolItem> rows, bool uninstall) =>
            rows.Where(i => i.IsSelected && (uninstall ? i.CanUninstall : i.CanSelect))
                .DistinctBy(i => i.Tool.WingetId, StringComparer.OrdinalIgnoreCase);

        private Task<bool> InstallOrUpgradeAsync(ToolItem item) => item.CanUninstall
            ? _downloadService.UpgradeWithWinget(item.Tool, _progress) : _downloadService.InstallWithWinget(item.Tool, _progress);

        private async void UpgradeAll_Click(object sender, RoutedEventArgs e)
        {
            var owner = Window.GetWindow(this);
            try
            {
                await RunPackageOperationAsync(async () =>
                {
                    var preview = await ToolDownloadService.PreviewUpgradesAsync();
                    if (preview.Length == 0 || !await AppDialog.ConfirmAsync(owner, L.Get("Tools:UpgradeAll"), preview)) return false;
                    return await _downloadService.UpgradeAllAsync(_progress);
                });
            }
            catch (Exception ex) { await AppDialog.ShowErrorAsync(owner, L.Get("Tools:UpgradeAll"), ex.Message); }
        }

        private void InstalledFilter_Changed(object sender, RoutedEventArgs e) => LoadExternalTools();
        private void Expand_Click(object sender, RoutedEventArgs e)
        {
            _expanded = !_expanded;
            ExpandButton.Content = L.Get(_expanded ? "Tools:CollapseCategories" : "Tools:ExpandCategories");
            LoadExternalTools();
        }

        private Task<bool> RunPackageOperationAsync(Func<Task<bool>> operation) =>
            MainWindow.RunPackageOperationAsync(Window.GetWindow(this), async () =>
            {
                try { return await operation(); }
                finally { if (!ToolDownloadService.IsWingetBusy) await RefreshInstalledAsync(); }
            });

        internal static IEnumerable<ExternalTool> FilterTools(
            IEnumerable<ExternalTool> tools,
            string searchQuery,
            bool favoritesOnly,
            string? onlyCategory = null)
        {
            if (onlyCategory != null)
                tools = tools.Where(tool => tool.Category.Equals(onlyCategory, StringComparison.OrdinalIgnoreCase));

            if (favoritesOnly)
                tools = tools.Where(tool => tool.IsFavorite);

            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                tools = tools.Where(tool =>
                    tool.Name.Contains(searchQuery, StringComparison.OrdinalIgnoreCase)
                    || tool.Description.Contains(searchQuery, StringComparison.OrdinalIgnoreCase)
                    || tool.Category.Contains(searchQuery, StringComparison.OrdinalIgnoreCase)
                    || ShortcutService.LocalizeCategory(tool.Category)
                        .Contains(searchQuery, StringComparison.CurrentCultureIgnoreCase));
            }

            return tools;
        }

        internal static string? UniqueLauncher(IEnumerable<string> appIds)
        {
            var ids = appIds.Where(id => !string.IsNullOrWhiteSpace(id) && !id.Any(char.IsControl) && !id.Contains('"'))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
            return ids.Count == 1 ? ids[0] : null;
        }

        private async void SecondaryAction_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { DataContext: ToolItem item, Tag: Border card }) return;
            e.Handled = true;
            var owner = Window.GetWindow(this);
            card.IsEnabled = false;
            try
            {
                if (item.Script is { } thirdPartyScript)
                    await RunScriptAsync(thirdPartyScript);
                else if (item.IsHidusbf)
                    HidusbfWindow.Open(owner);
                else if (item.IsManagedSecurityTool)
                    Process.Start(new ProcessStartInfo(item.Tool.DownloadUrl) { UseShellExecute = true })?.Dispose();
                else if (item.Tool.ReleasesUrl is { } releasesUrl)
                    Process.Start(new ProcessStartInfo(releasesUrl) { UseShellExecute = true });
                else if (item.HasLauncher)
                    await OpenInstalledToolAsync(item, owner);
            }
            catch (Exception ex) { await AppDialog.ShowErrorAsync(owner, item.Tool.Name, ex.Message); }
            finally { card.IsEnabled = true; }
        }

        private async void ManagedReleases_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { DataContext: ToolItem { Tool.ReleasesUrl: { } url } item }) return;
            e.Handled = true;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
            catch (Win32Exception ex) { await AppDialog.ShowErrorAsync(Window.GetWindow(this), item.Tool.Name, ex.Message); }
        }

        private async Task OpenInstalledToolAsync(ToolItem item, Window? owner)
        {
            var tool = item.Tool;
            var target = item.LocalInstallation?.Executable;
            if (!File.Exists(target))
            {
                target = null;
                if (item.IsInstalled == true)
                {
                    var script = $"ConvertTo-Json -Compress -InputObject @(Get-StartApps | Where-Object Name -eq {PowerShellService.Literal(tool.Name)} | Select-Object -ExpandProperty AppID)" + PowerShellService.AsciiJson;
                    var response = await PowerShellService.Instance.ExecuteScriptAsync(script, timeout: TimeSpan.FromSeconds(30));
                    var id = response.Success ? UniqueLauncher(JsonSerializer.Deserialize<string[]>(response.Output) ?? []) : null;
                    if (id is not null) target = @"shell:AppsFolder\" + id;
                }
                // No launcher identified: show the installation folder so it can be started from there.
                if (target is null && Directory.Exists(item.LocalInstallation?.Location)) target = item.LocalInstallation!.Location;
                if (target is null)
                {
                    await AppDialog.ShowErrorAsync(owner, tool.Name, L.Format("Devices:DriverOpenManually", tool.Name));
                    return;
                }
            }

            var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
            start.ArgumentList.Add(target!);
            Process.Start(start);
        }

        private async Task InstallToolAsync(ToolItem item, Window? owner)
        {
            var tool = item.Tool;
            // The Install button is the consent; only a driver tool has a real choice left, whether to open it afterwards.
            var label = L.Get("Tools:Install");
            bool? open = item.HasDriverLauncher
                ? await AppDialog.ConfirmWithAlternativeAsync(owner, label, $"{tool.Name} · {tool.WingetId}", label, L.Get("Devices:DriverInstallAndOpen"))
                : false;
            if (open is null || !await RunPackageOperationAsync(() => _downloadService.InstallWithWinget(tool, _progress))) return;

            var location = item.LocalInstallation?.Location;
            await AppDialog.ShowAsync(owner, tool.Name, location is null
                ? L.Get("Tools:InstallFolderUnknown") : L.Format("Tools:InstallFolder", location));
            if (open == true) await OpenInstalledToolAsync(item, owner);
        }

        private async Task RunScriptAsync(ThirdPartyScript script)
        {
            string path, hash;
            try
            {
                (path, hash) = await ThirdPartyScriptService.DownloadAsync(script);
            }
            catch (Exception ex)
            {
                await AppDialog.ShowErrorAsync(Window.GetWindow(this), L.Get("Devices:ScriptWarningTitle"), ex.Message);
                return;
            }
            if (!ThirdPartyScriptService.HasConsent(script, hash))
            {
                // Topmost: the warning must not hide behind other windows, it is the last stop before remote code runs elevated.
                if (!await AppDialog.ConfirmAsync(Window.GetWindow(this), L.Get("Devices:ScriptWarningTitle"),
                        L.Format("Devices:ScriptWarningMessage", script.Name, script.Command), L.Get("Devices:ScriptRun"), L.Get("UI:Cancel"),
                        DialogKind.Warning, topmost: true))
                {
                    File.Delete(path);
                    return;
                }
                ThirdPartyScriptService.SaveConsent(script, hash);
            }
            ThirdPartyScriptService.Run(script, path, hash);
        }

        private async void ToolAction_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is not Button { DataContext: ToolItem { CanRunAction: true } item, Tag: Border card } button) return;
            if (item.Tool.Guides.Count > 0) ShowGuides(button, item.Tool);
            else await RunToolAsync(card, item);
        }

        private void ShowGuides(Button button, ExternalTool tool)
        {
            var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
            foreach (var guide in tool.Guides)
            {
                var entry = new MenuItem { Header = guide.Title, ToolTip = guide.Url };
                entry.Click += async (_, _) =>
                {
                    try { Process.Start(new ProcessStartInfo(guide.Url) { UseShellExecute = true })?.Dispose(); }
                    catch (Win32Exception ex) { await AppDialog.ShowErrorAsync(Window.GetWindow(this), tool.Name, ex.Message); }
                };
                menu.Items.Add(entry);
            }
            menu.IsOpen = true;
        }

        private async Task RunToolAsync(Border card, ToolItem item)
        {
            if (!card.IsEnabled) return;
            card.IsEnabled = false;
            card.Opacity = 0.7;
            try
            {
                var tool = item.Tool;
                var owner = Window.GetWindow(this);
                if (!tool.IsCustom && tool.Name == "Driver Booster Free" &&
                    !await AppDialog.ConfirmAsync(owner, tool.Name, L.Get("Devices:BoosterExternal"))) return;
                if (item.IsManagedSecurityTool)
                    await RunManagedSecurityToolAsync(item, owner);
                else if (item.HasLauncher && !item.CanUninstall && item.LocalInstallation is not null)
                    await OpenInstalledToolAsync(item, owner);
                else if (item.IsWinget && string.IsNullOrWhiteSpace(tool.PowerShellCommand))
                {
                    if (item.CanUninstall) await RunPackageOperationAsync(() => InstallOrUpgradeAsync(item));
                    else if (item.LocalInstallation?.Executable is not null) await OpenInstalledToolAsync(item, owner);
                    else await InstallToolAsync(item, owner);
                }
                else if (GitHubToolDownloadService.SourceFor(tool) is { } source)
                    await DownloadGitHubInstallerAsync(tool, source, owner);
                else
                    await _downloadService.DownloadOrOpenTool(tool, _progress);
            }
            catch (Exception ex) { await AppDialog.ShowErrorAsync(Window.GetWindow(this), item.Tool.Name, ex.Message); }
            finally
            {
                card.IsEnabled = true;
                card.Opacity = 1;
            }
        }

        private static readonly SecurityToolInstaller.InstallFlow ManagedToolFlow = new();

        private Task RunManagedSecurityToolAsync(ToolItem item, Window? owner)
        {
            var name = item.Tool.Name;
            var torlink = SecurityToolInstaller.IsTorlink(item.Tool);
            string? node = null;
            return ManagedToolFlow.RunAsync(new(
                FindInstalled,
                Confirm,
                Acquire,
                Install,
                target => item.UpdateInventory(null, new(null, target)),
                torlink ? SecurityToolInstaller.OpenTorlink : SecurityToolInstaller.OpenWiretap,
                torlink ? "ManagedNodeMissing" : "InstallerDownloadFailed",
                ReportCompletion));

            async Task<string?> FindInstalled()
            {
                if (!torlink) return SecurityToolInstaller.FindWiretap(await InstalledToolInventory.ReadAsync());
                node = SecurityToolInstaller.FindNode();
                return node is not null && SecurityToolInstaller.TorlinkInstalled ? node : null;
            }

            Task<bool> Confirm(bool second)
            {
                var details = torlink
                    ? L.Format("Tools:ManagedTorlinkDetails", SecurityToolInstaller.TorlinkPackage,
                        node is null ? L.Get("Tools:ManagedNodeInstall") : L.Get("Tools:ManagedNodePresent"))
                    : L.Format("Tools:ManagedWiretapDetails", SecurityToolInstaller.WiretapRelease.Tag);
                return AppDialog.ConfirmAsync(owner, name, second ? L.Format("Tools:ManagedConfirmDetails", details) : details,
                    L.Get(second ? "Tools:ManagedConfirmInstall" : "Tools:ManagedContinue"), L.Get("UI:Cancel"));
            }

            async Task<string?> Acquire()
            {
                if (!torlink)
                {
                    _progress.Report(new ToolProgress(name, 0, L.Get("Tools:ExternalToolsPageDownloading")));
                    return await GitHubToolDownloadService.Instance.DownloadAsync(SecurityToolInstaller.WiretapRelease);
                }

                if (node is not null) return node;
                ReportInstalling("Node.js LTS");
                var dependency = new ExternalTool { Name = "Node.js LTS", WingetId = SecurityToolInstaller.NodePackage };
                return await _downloadService.InstallWithWinget(dependency) ? SecurityToolInstaller.FindNode() : null;
            }

            async Task<string?> Install(string package)
            {
                ReportInstalling(name);
                if (torlink) return await SecurityToolInstaller.InstallTorlinkAsync(package) ? package : null;
                return await SecurityToolInstaller.InstallWiretapAsync(package) == 0
                    ? SecurityToolInstaller.FindWiretap(await InstalledToolInventory.ReadAsync())
                    : null;
            }

            void ReportInstalling(string component) =>
                _progress.Report(new ToolProgress(component, 0,
                    L.Format("Tools:StartingAction", L.Get("Tools:ActionInstallation"))));

            async Task ReportCompletion(string? key)
            {
                if (key is null)
                {
                    _progress.Report(new ToolProgress(name, 100, L.Format("Tools:ManagedOpened", name), IsCompleted: true, Success: true));
                    return;
                }

                var message = L.Get("Tools:" + key);
                _progress.Report(new ToolProgress(name, 0, message, IsCompleted: true));
                await AppDialog.ShowErrorAsync(owner, name, message);
            }
        }

        private async Task DownloadGitHubInstallerAsync(ExternalTool tool, GitHubToolDownloadService.ReleaseSource source, Window? owner)
        {
            if (source.RunConfirmationKey is { } confirmation && !await AppDialog.ConfirmAsync(owner, tool.Name, L.Format(confirmation, tool.Name),
                    L.Get("Tools:ManagedConfirmInstall"), L.Get("Tools:Cancel")))
                return;
            _progress.Report(new ToolProgress(tool.Name, 0, L.Get("Tools:ExternalToolsPageDownloading")));
            string path;
            try
            {
                path = await GitHubToolDownloadService.Instance.DownloadAsync(source);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or
                JsonException or OperationCanceledException or UnauthorizedAccessException or COMException)
            {
                var failure = L.Get("Tools:InstallerDownloadFailed");
                _progress.Report(new ToolProgress(tool.Name, 0, failure, IsCompleted: true));
                if (await AppDialog.ConfirmAsync(owner, tool.Name, $"{failure}\n\n{L.Get("Tools:OpenGitHubReleaseInstead")}",
                        "GitHub", L.Get("Tools:Cancel")))
                    await _downloadService.DownloadOrOpenTool(tool, _progress);
                return;
            }

            var message = L.Format("Tools:InstallerSaved", Path.GetFileName(path));
            _progress.Report(new ToolProgress(tool.Name, 100, message, IsCompleted: true, Success: true));
            if (source.RunConfirmationKey is not null)
            {
                // The verified installer picks its own components; SmartScreen still checks it (unsigned download).
                try
                {
                    using var installer = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = source.Elevate ? "runas" : string.Empty });
                    if (installer is not null) await installer.WaitForExitAsync();
                    await RefreshInstalledAsync(); // the card turns into Open once the app is registered
                    return;
                }
                catch (Win32Exception ex) { await AppDialog.ShowErrorAsync(owner, tool.Name, $"{ex.Message}\n{path}"); }
            }
            var explorer = new ProcessStartInfo(SystemTools.Explorer) { UseShellExecute = false };
            explorer.ArgumentList.Add(Path.GetDirectoryName(path)!);
            try { Process.Start(explorer)?.Dispose(); }
            catch (Win32Exception)
            {
                await AppDialog.ShowAsync(owner, tool.Name, $"{message}\n{path}");
            }
        }

        private async void FavoriteTool_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if ((sender as FrameworkElement)?.DataContext is not ToolItem item) return;

            item.Tool.IsFavorite = !item.Tool.IsFavorite;
            await PersistFavoritesAsync();
            LoadExternalTools();
        }

        private void EditTool_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if ((sender as FrameworkElement)?.DataContext is ToolItem item)
                EditCustomTool(item.Tool);
        }

        private async void DeleteTool_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if ((sender as FrameworkElement)?.DataContext is not ToolItem item) return;

            var tool = item.Tool;
            if (!await AppDialog.ConfirmAsync(
                    Window.GetWindow(this),
                    L.Get("Tools:DeleteCustomTool"),
                    L.Format("Tools:DeleteToolMessage", tool.Name),
                    L.Get("Tools:Delete"),
                    L.Get("Tools:Cancel")))
                return;

            _shortcutService.DeleteCustomTool(tool);
            await PersistFavoritesAsync();
            LoadExternalTools();
        }

        private async void UninstallTool_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is not Button { DataContext: ToolItem item, Tag: Border card }) return;

            var tool = item.Tool;
            if (!await AppDialog.ConfirmAsync(
                    Window.GetWindow(this),
                    L.Get("Tools:ConfirmUninstall"),
                    L.Format("Tools:ConfirmUninstallMessage", tool.Name),
                    L.Get("Tools:Uninstall"),
                    L.Get("Tools:Cancel")))
                return;

            card.IsEnabled = false;
            card.Opacity = 0.7;
            try
            {
                await RunPackageOperationAsync(() => _downloadService.UninstallWithWinget(tool, _progress));
            }
            finally
            {
                card.IsEnabled = true;
                card.Opacity = 1;
            }
        }

        private async Task PersistFavoritesAsync()
        {
            try
            {
                var favorites = _shortcutService.ExternalTools
                    .Where(tool => tool.IsFavorite)
                    .Select(ShortcutService.FavoriteKey)
                    .ToList();
                UserDataService.Instance.SaveFavoriteTools(favorites);
            }
            catch (Exception ex)
            {
                await AppDialog.ShowWarningAsync(
                    Window.GetWindow(this),
                    L.Get("Tools:UnableSaveFavorites"),
                    ex.Message);
            }
        }

        // Rebuilding every card takes tens of milliseconds: a held Backspace queued one rebuild per repeat and froze the window.
        private System.Windows.Threading.DispatcherTimer? _searchTimer;

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            _searchQuery = (sender as TextBox)?.Text ?? string.Empty;
            if (_searchTimer is null)
            {
                _searchTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); LoadExternalTools(); };
            }
            _searchTimer.Stop();
            _searchTimer.Start();
        }

        private void FavoritesFilter_Changed(object sender, RoutedEventArgs e)
        {
            _favoritesOnly = FavoritesOnlyButton.IsChecked == true;
            LoadExternalTools();
        }

        private void AddTool_Click(object sender, RoutedEventArgs e) => EditCustomTool(null);

        private async void EditCustomTool(ExternalTool? tool)
        {
            var dialog = new CustomToolDialog(_shortcutService.GetToolCategories(), tool)
            {
                Owner = Window.GetWindow(this)
            };
            if (dialog.ShowDialog() != true) return;

            try
            {
                _shortcutService.SaveCustomTool(dialog.Tool);
                LoadExternalTools();
            }
            catch (Exception ex)
            {
                await AppDialog.ShowErrorAsync(
                    Window.GetWindow(this),
                    L.Get("Tools:UnableSaveTool"),
                    ex.Message);
            }
        }

        private static string GetDownloadIcon(ExternalTool tool) =>
            tool.Guides.Count > 0 ? "\uE71B" : !string.IsNullOrWhiteSpace(tool.WingetId) || GitHubToolDownloadService.SourceFor(tool) is not null ? "\uE896" : "\uE774";

        private static string GetActionText(ExternalTool tool)
        {
            if (!string.IsNullOrWhiteSpace(tool.WingetId))
                return L.Get("Tools:Install");
            if (tool.LinkActionKey is { } key)
                return L.Get(key);
            if (GitHubToolDownloadService.SourceFor(tool) is not null)
                return L.Get("Tools:DownloadInstaller");
            if (!string.IsNullOrEmpty(tool.DownloadUrl) && tool.DownloadUrl.Contains("github.com"))
                return "GitHub";
            if (!string.IsNullOrEmpty(tool.DownloadUrl))
                return L.Get("Tools:Website");
            return L.Get("Tools:Run");
        }

        private DispatcherTimer? _progressTimer;

        private void OnDownloadProgress(ToolProgress progress)
        {
            _progressTimer?.Stop();
            ProgressPanel.Visibility = Visibility.Visible;
            ProgressText.Text = progress.IsCompleted ? progress.Message : $"{progress.ToolName}: {progress.Message}";
            ProgressBar.Value = progress.Percentage;
            if (progress.IsCompleted)
                HideProgressAfter(TimeSpan.FromSeconds(progress.Success ? 3 : 5));
        }

        private void HideProgressAfter(TimeSpan delay)
        {
            // One timer: the end of one tool in a batch must not hide the progress of the next.
            _progressTimer?.Stop();
            _progressTimer = new DispatcherTimer { Interval = delay };
            _progressTimer.Tick += (_, _) =>
            {
                _progressTimer.Stop();
                ProgressPanel.Visibility = Visibility.Collapsed;
                ProgressBar.Value = 0;
            };
            _progressTimer.Start();
        }

        private void ShowLoadError() => LoadErrorText.Visibility = Visibility.Visible;
    }
}
