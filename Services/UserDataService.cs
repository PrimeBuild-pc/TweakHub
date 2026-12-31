using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using TweakHub.Localization;
using TweakHub.Models;
using TweakHub.Views;

namespace TweakHub.Services;

public sealed record ProfileSummary(int Scripts, int Tweaks, int Tools, int Playbooks);

public sealed record ProfileImportResult(
    AppearanceSettings Appearance,
    int Scripts,
    int Tweaks,
    int Tools,
    int Playbooks,
    string RecoveryPath);

public sealed record PreviousDataImportResult(ProfileImportResult Profile, int UndoFiles, IReadOnlyList<string> KeptCurrent, int AppFiles);

public sealed class UserDataService
{
    private static readonly string[] ProfileFiles =
        ["favorites.json", "favorite-tweaks.json", "favorite-scripts.json", "custom-scripts.json",
         "custom-tweaks.json", "custom-tools.json", "appearance.json", "playbooks.json", "browser-settings.json", "quick-access.json"];
    // A matching PC and account are required for these files.
    private static readonly string[] UndoDataFiles =
        ["registry-backup.json", "power-backup.json", "dns-backup.json",
         "disabled-devices.json", "disabled-services.json", "third-party-consent.json", "network-adapters.json",
         "hibernation-backup.json", "optional-services.json", "applied-tweaks.json", "outbound-firewall.json", "browser-flags.json", "nvidia-driver-settings.json",
         "nvidia-nip-import.json", "amd-driver-settings.json",
         "battery-saver-backup.json", "charge-limit-backup.json", "gaming-profile.json"];
    private const string LegacyWindowsUpdateBackup = "windows-update-backup.json";
    private const string StartupBackupFolder = "startup-backups";

    private const int ProfileVersion = 3; // 3: browser settings selection
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _favoritesFile;
    private readonly string _favoriteTweaksFile;
    private readonly string _favoriteScriptsFile;
    private readonly string _customScriptsFile;
    private readonly string _customTweaksFile;
    private readonly string _customToolsFile;
    private readonly string _appearanceFile;
    private readonly string _playbooksFile;
    private readonly string _browserSettingsFile;
    private readonly string _pendingRestartsFile;
    private readonly string _quickAccessFile;

    public static UserDataService Instance { get; } = new();
    public string DataDirectory { get; }
    internal string LegacyPendingRestartsFile => _pendingRestartsFile;
    internal string UndoDirectory => AppDataPath.GetUndoPath(DataDirectory);

    private UserDataService() : this(AppDataPath.BasePath, createDirectory: false) { }

    internal UserDataService(string dataDirectory, bool createDirectory = true)
    {
        DataDirectory = dataDirectory;
        if (createDirectory) Directory.CreateDirectory(dataDirectory);
        _favoritesFile = Path.Combine(dataDirectory, "favorites.json");
        _favoriteTweaksFile = Path.Combine(dataDirectory, "favorite-tweaks.json");
        _favoriteScriptsFile = Path.Combine(dataDirectory, "favorite-scripts.json");
        _customScriptsFile = Path.Combine(dataDirectory, "custom-scripts.json");
        _customTweaksFile = Path.Combine(dataDirectory, "custom-tweaks.json");
        _customToolsFile = Path.Combine(dataDirectory, "custom-tools.json");
        _appearanceFile = Path.Combine(dataDirectory, "appearance.json");
        _playbooksFile = Path.Combine(dataDirectory, "playbooks.json");
        _browserSettingsFile = Path.Combine(dataDirectory, "browser-settings.json");
        _pendingRestartsFile = Path.Combine(dataDirectory, "pending-restarts.json");
        _quickAccessFile = Path.Combine(dataDirectory, "quick-access.json");
    }

    public HashSet<string> LoadFavoriteTools() => Load<HashSet<string>>(_favoritesFile).ToHashSet(StringComparer.OrdinalIgnoreCase);
    public void SaveFavoriteTools(IEnumerable<string> favorites) =>
        Save(_favoritesFile, favorites.ToHashSet(StringComparer.OrdinalIgnoreCase));

    public HashSet<string> LoadFavoriteTweaks() => Load<HashSet<string>>(_favoriteTweaksFile).ToHashSet(StringComparer.OrdinalIgnoreCase);
    public void SaveFavoriteTweaks(IEnumerable<string> favorites) =>
        Save(_favoriteTweaksFile, favorites.ToHashSet(StringComparer.OrdinalIgnoreCase));

    public HashSet<string> LoadFavoriteScripts() => Load<HashSet<string>>(_favoriteScriptsFile).ToHashSet(StringComparer.OrdinalIgnoreCase);
    public void SaveFavoriteScripts(IEnumerable<string> favorites) =>
        Save(_favoriteScriptsFile, favorites.ToHashSet(StringComparer.OrdinalIgnoreCase));

    public ObservableCollection<CustomScript> LoadCustomScripts() => new(Load<List<CustomScript>>(_customScriptsFile));
    public void SaveCustomScripts(IEnumerable<CustomScript> scripts) => Save(_customScriptsFile, scripts.ToList());

    public List<CustomRegistryTweak> LoadCustomTweaks() => Load<List<CustomRegistryTweak>>(_customTweaksFile);
    public void SaveCustomTweaks(IEnumerable<CustomRegistryTweak> tweaks) => Save(_customTweaksFile, tweaks.ToList());

    public List<ExternalTool> LoadCustomTools() => Load<List<ExternalTool>>(_customToolsFile);
    public void SaveCustomTools(IEnumerable<ExternalTool> tools) => Save(_customToolsFile, tools.ToList());

    public List<Playbook> LoadPlaybooks() => Load<List<Playbook>>(_playbooksFile);
    public void SavePlaybooks(IEnumerable<Playbook> playbooks) => Save(_playbooksFile, playbooks.ToList());

    public List<string> LoadBrowserSettings() => Load<List<string>>(_browserSettingsFile);
    public void SaveBrowserSettings(IEnumerable<string> ids) => Save(_browserSettingsFile, ids.ToList());

    public AppearanceSettings LoadAppearance() => Load<AppearanceSettings>(_appearanceFile);
    public void SaveAppearance(AppearanceSettings appearance) => Save(_appearanceFile, appearance);

    public void ExportProfile(string path) => Save(path, CollectProfile(strict: false));

    private UserProfile CollectProfile(bool strict, bool backup = false)
    {
        long sourceBytes = 0;
        T Read<T>(string path) where T : new()
        {
            if (!strict) return Load<T>(path);
            try
            {
                using var file = File.OpenRead(path);
                sourceBytes += file.Length;
                if (!backup && sourceBytes > 10 * 1024 * 1024) throw new InvalidDataException(L.Get("UI:ProfileTooLarge"));
                using var reader = new StreamReader(file);
                return JsonSerializer.Deserialize<T>(reader.ReadToEnd())
                    ?? (backup ? new T() : throw new InvalidDataException(L.Get("UI:ProfileInvalid")));
            }
            catch (FileNotFoundException) { return new T(); }
            catch (JsonException) when (backup) { return new T(); }
        }

        return new UserProfile
        {
            Version = ProfileVersion,
            CustomScripts = Read<List<CustomScript>>(_customScriptsFile),
            CustomTweaks = Read<List<CustomRegistryTweak>>(_customTweaksFile),
            CustomTools = Read<List<ExternalTool>>(_customToolsFile),
            Playbooks = Read<List<Playbook>>(_playbooksFile),
            FavoriteTools = Read<HashSet<string>>(_favoritesFile).ToHashSet(StringComparer.OrdinalIgnoreCase),
            FavoriteTweaks = Read<HashSet<string>>(_favoriteTweaksFile).ToHashSet(StringComparer.OrdinalIgnoreCase),
            FavoriteScripts = Read<HashSet<string>>(_favoriteScriptsFile).ToHashSet(StringComparer.OrdinalIgnoreCase),
            Appearance = Read<AppearanceSettings>(_appearanceFile),
            BrowserSettings = Read<List<string>>(_browserSettingsFile),
            // Absent means the default pins: nothing to carry over.
            QuickAccess = File.Exists(_quickAccessFile) ? Read<QuickAccessPage.Preferences>(_quickAccessFile) : null
        };
    }

    public ProfileSummary InspectProfile(string path)
    {
        var profile = ReadProfile(path);
        return new(profile.CustomScripts.Count, profile.CustomTweaks.Count, profile.CustomTools.Count, profile.Playbooks.Count);
    }

    public ProfileImportResult ImportProfile(string path) => ImportProfile(ReadProfile(path), []);

    private ProfileImportResult ImportProfile(UserProfile profile, Dictionary<string, ImportWrite> writes)
    {
        var recoveryDirectory = Path.Combine(DataDirectory, "ProfileBackups");
        var recoveryPath = Path.Combine(recoveryDirectory, $"pre-import-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.tweakhub.json");
        var profileWrites = new Dictionary<string, ImportWrite>(StringComparer.OrdinalIgnoreCase);

        void AddProfileFile<T>(string path, T value, bool replace = true) =>
            profileWrites.Add(path, new(staged => File.WriteAllText(staged, JsonSerializer.Serialize(value, JsonOptions)), replace));
        AddProfileFile(recoveryPath, CollectProfile(strict: true, backup: true), replace: false);
        AddProfileFile(_customScriptsFile, profile.CustomScripts);
        AddProfileFile(_customTweaksFile, profile.CustomTweaks);
        AddProfileFile(_customToolsFile, profile.CustomTools);
        AddProfileFile(_playbooksFile, profile.Playbooks);
        AddProfileFile(_favoritesFile, profile.FavoriteTools);
        AddProfileFile(_favoriteTweaksFile, profile.FavoriteTweaks);
        AddProfileFile(_favoriteScriptsFile, profile.FavoriteScripts);
        AddProfileFile(_appearanceFile, profile.Appearance);
        AddProfileFile(_browserSettingsFile, BrowserSettingsService.Normalize(profile.BrowserSettings));
        if (profile.QuickAccess is not null) AddProfileFile(_quickAccessFile, profile.QuickAccess);
        foreach (var (path, write) in writes) profileWrites.Add(path, write);
        ReplaceAll(profileWrites);

        return new(profile.Appearance, profile.CustomScripts.Count, profile.CustomTweaks.Count,
            profile.CustomTools.Count, profile.Playbooks.Count, recoveryPath);
    }

    /// <summary>The data folder of another TweakHub copy: a portable folder, its Data folder or an installed %AppData%\TweakHub.</summary>
    public static string? FindDataDirectory(string folder) =>
        new[] { Path.Combine(folder, "Data"), folder }.FirstOrDefault(candidate =>
            ProfileFiles.Any(name => File.Exists(Path.Combine(candidate, name))) ||
            Directory.Exists(Path.Combine(candidate, AppDataPath.UndoDirectoryName)) || HasLegacyUndoData(candidate));

    internal static bool HasLegacyUndoData(string directory) =>
        UndoDataFiles.Append(LegacyWindowsUpdateBackup).Any(name => File.Exists(Path.Combine(directory, name))) ||
        Directory.Exists(Path.Combine(directory, StartupBackupFolder));

    internal bool IsCurrentDataDirectory(string directory) => SamePath(directory, DataDirectory);

    /// <summary>
    /// Imports the profile, tools and undo records for the current PC and account.
    /// Older undo records require an explicit confirmation of their origin.
    /// TweakHub must restart afterwards: the running services still hold the data they loaded at startup.
    /// </summary>
    public PreviousDataImportResult ImportPreviousData(string sourceDirectory, string appsPath, bool adoptLegacy = false)
    {
        if (IsCurrentDataDirectory(sourceDirectory)) throw new InvalidOperationException(L.Get("UI:PreviousDataSameFolder"));
        if (!Directory.Exists(sourceDirectory)) throw new DirectoryNotFoundException(sourceDirectory);

        var previous = new UserDataService(sourceDirectory).CollectProfile(strict: true);
        Normalize(previous);
        ValidateProfile(previous);

        var writes = new Dictionary<string, ImportWrite>(StringComparer.OrdinalIgnoreCase);
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var undoFiles = PlanUndoData(AppDataPath.GetUndoPath(sourceDirectory), kept, writes);
        if (adoptLegacy) undoFiles += PlanLegacyUndoData(sourceDirectory, kept, writes);

        // Portable programs live beside the old executable; never overwrite ones this copy already has.
        var root = Path.GetDirectoryName(Path.GetFullPath(sourceDirectory).TrimEnd(Path.DirectorySeparatorChar))!;
        var appsSource = Path.Combine(root, "Apps");
        var appFiles = 0;
        if (File.Exists(Path.Combine(root, "portable.flag")) && Directory.Exists(appsSource) && !SamePath(appsSource, appsPath))
        {
            foreach (var file in Directory.EnumerateFiles(appsSource, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(appsPath, Path.GetRelativePath(appsSource, file));
                if (File.Exists(target)) continue;
                writes.Add(target, CopyFrom(file));
                appFiles++;
            }
        }
        return new(ImportProfile(previous, writes), undoFiles, kept.ToList(), appFiles);
    }

    internal (int Copied, IReadOnlyList<string> Kept) AdoptLegacyUndoData()
    {
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var writes = new Dictionary<string, ImportWrite>(StringComparer.OrdinalIgnoreCase);
        var copied = PlanLegacyUndoData(DataDirectory, kept, writes);
        ReplaceAll(writes);
        return (copied, kept.ToList());
    }

    private int PlanLegacyUndoData(string source, HashSet<string> kept, Dictionary<string, ImportWrite> writes)
    {
        var copied = PlanUndoData(source, kept, writes);
        // Keep the Windows Update handoff file unscoped so the app can flag it for review. It is never replayed.
        var legacyUpdate = Path.Combine(source, LegacyWindowsUpdateBackup);
        var target = Path.Combine(DataDirectory, LegacyWindowsUpdateBackup);
        if (File.Exists(legacyUpdate) && !SamePath(source, DataDirectory))
        {
            if (File.Exists(target)) kept.Add(LegacyWindowsUpdateBackup);
            else writes.Add(target, CopyFrom(legacyUpdate));
        }
        return copied;
    }

    private int PlanUndoData(string source, HashSet<string> kept, Dictionary<string, ImportWrite> writes)
    {
        var targetDirectory = UndoDirectory;
        var copied = 0;
        foreach (var name in UndoDataFiles)
        {
            var file = Path.Combine(source, name);
            if (!File.Exists(file)) continue;
            var target = Path.Combine(targetDirectory, name);
            writes.TryGetValue(target, out var planned);
            var existing = File.Exists(target);
            var current = planned?.CopySource ?? (existing ? target : null);
            if (current is not null && File.ReadAllText(current).Trim() is not ("" or "[]" or "{}"))
            { kept.Add(name); continue; }
            writes[target] = CopyFrom(file, replace: existing);
            if (planned is null) copied++;
        }

        var startupBackups = Path.Combine(source, StartupBackupFolder);
        if (!Directory.Exists(startupBackups)) return copied;
        var targetStartup = Path.Combine(targetDirectory, StartupBackupFolder);
        foreach (var file in Directory.EnumerateFiles(startupBackups, "*.json"))
        {
            var name = Path.GetFileName(file);
            var target = Path.Combine(targetStartup, name);
            if (File.Exists(target) || writes.ContainsKey(target)) { kept.Add(name); continue; }
            writes.Add(target, CopyFrom(file));
            copied++;
        }
        return copied;
    }

    private static bool SamePath(string first, string second) =>
        string.Equals(Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    private static UserProfile ReadProfile(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists) throw new FileNotFoundException(L.Get("UI:ProfileInvalid"), path);
        if (file.Length > 10 * 1024 * 1024) throw new InvalidDataException(L.Get("UI:ProfileTooLarge"));
        var profile = JsonSerializer.Deserialize<UserProfile>(File.ReadAllText(path))
            ?? throw new InvalidDataException(L.Get("UI:ProfileInvalid"));
        Normalize(profile);
        ValidateProfile(profile);
        return profile;
    }

    public static void ValidateCustomTool(ExternalTool tool)
    {
        if (tool is null) throw new InvalidDataException(L.Get("UI:ProfileInvalid"));
        tool.Name = (tool.Name ?? string.Empty).Trim();
        tool.Description = (tool.Description ?? string.Empty).Trim();
        tool.Category = (tool.Category ?? string.Empty).Trim();
        tool.WingetId = (tool.WingetId ?? string.Empty).Trim();
        tool.DownloadUrl = (tool.DownloadUrl ?? string.Empty).Trim();
        tool.PowerShellCommand = (tool.PowerShellCommand ?? string.Empty).Trim();
        if (tool.Name.Length is < 1 or > 100 || tool.Category.Length is < 1 or > 80 || tool.Description.Length > 500)
            throw new InvalidDataException(L.Get("UI:CustomToolFieldsInvalid"));
        var actions = new[] { tool.WingetId, tool.DownloadUrl, tool.PowerShellCommand }.Count(value => value.Length > 0);
        if (actions != 1) throw new InvalidDataException(L.Get("UI:CustomToolActionRequired"));
        if (tool.WingetId.Length > 0) ValidateWingetId(tool.WingetId);
        if (tool.DownloadUrl.Length > 0 && (!Uri.TryCreate(tool.DownloadUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidDataException(L.Get("UI:HttpsRequired"));
        if (tool.PowerShellCommand.Length > 8192) throw new InvalidDataException(L.Get("UI:PowerShellTooLong"));
        tool.Id = string.IsNullOrWhiteSpace(tool.Id) ? Guid.NewGuid().ToString("N") : tool.Id.Trim();
        if (!IsStableId(tool.Id)) throw new InvalidDataException(L.Get("UI:ProfileInvalid"));
        tool.IsCustom = true;
    }

    public static void ValidateCustomScript(CustomScript script)
    {
        if (script is null) throw new InvalidDataException(L.Get("UI:ProfileInvalid"));
        script.Id = (script.Id ?? string.Empty).Trim();
        script.Name = (script.Name ?? string.Empty).Trim();
        script.RunLabel = (script.RunLabel ?? string.Empty).Trim();
        script.Description = (script.Description ?? string.Empty).Trim();
        script.Content ??= string.Empty;
        if (!IsStableId(script.Id) || script.Name.Length is < 1 or > 100 || script.Content.Length > 1024 * 1024
            || script.RunLabel.Length > CustomScript.MaxRunLabelLength || script.RunLabel.Any(char.IsControl)
            || script.Description.Length > CustomScript.MaxDescriptionLength
            || !Enum.IsDefined(script.Language)) throw new InvalidDataException(L.Get("UI:ProfileInvalid"));
    }

    public static void ValidateWingetId(string id)
    {
        if (!Regex.IsMatch(id, "^[A-Za-z0-9][A-Za-z0-9._-]{1,127}$"))
            throw new InvalidDataException(L.Get("UI:WingetIdInvalid"));
    }

    public static readonly string[] CustomRiskClasses = ["Safe", "Cosmetic", "Moderate", "Caution"];

    public static void ValidateCustomTweak(CustomRegistryTweak tweak)
    {
        if (tweak is null) throw new InvalidDataException(L.Get("UI:ProfileInvalid"));
        tweak.Id = (tweak.Id ?? string.Empty).Trim();
        tweak.Name = (tweak.Name ?? string.Empty).Trim();
        tweak.Description = (tweak.Description ?? string.Empty).Trim();
        tweak.RegistryPath = (tweak.RegistryPath ?? string.Empty).Trim();
        tweak.RegistryKey = (tweak.RegistryKey ?? string.Empty).Trim();
        tweak.ValueType = (tweak.ValueType ?? string.Empty).Trim().ToUpperInvariant();
        tweak.Data ??= string.Empty;
        tweak.RiskClass = string.IsNullOrWhiteSpace(tweak.RiskClass) ? "Moderate"
            : CustomRiskClasses.FirstOrDefault(risk => risk.Equals(tweak.RiskClass.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? throw new InvalidDataException(L.Get("UI:ProfileInvalid"));
        if (!IsStableId(tweak.Id) || tweak.Name.Length is < 1 or > 100 || tweak.Description.Length > 500)
            throw new InvalidDataException(L.Get("UI:ProfileInvalid"));
        try
        {
            RegistryService.ValidateLocation(tweak.RegistryPath, tweak.RegistryKey);
            _ = RegistryService.ParseData(tweak.ValueType, tweak.Data, out _);
        }
        // Imports only expect InvalidDataException; anything else would reach the crash handler.
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            throw new InvalidDataException(ex.Message, ex);
        }
    }

    private static void Normalize(UserProfile profile)
    {
        profile.CustomScripts ??= [];
        profile.CustomTweaks ??= [];
        profile.CustomTools ??= [];
        profile.Playbooks ??= [];
        profile.FavoriteTools ??= [];
        profile.FavoriteTweaks ??= [];
        profile.FavoriteScripts ??= [];
        profile.Appearance ??= new();
        profile.BrowserSettings ??= [];
        profile.Appearance.AccentColor ??= string.Empty;
        profile.FavoriteTools = profile.FavoriteTools.ToHashSet(StringComparer.OrdinalIgnoreCase);
        profile.FavoriteTweaks = profile.FavoriteTweaks.ToHashSet(StringComparer.OrdinalIgnoreCase);
        profile.FavoriteScripts = profile.FavoriteScripts.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static void ValidateProfile(UserProfile profile)
    {
        if (profile.Version is not (1 or 2 or ProfileVersion))
            throw new InvalidDataException(L.Format("UI:ProfileVersionUnsupported", profile.Version));
        if (profile.CustomScripts.Count > 500 || profile.CustomTweaks.Count > 500 || profile.CustomTools.Count > 500
            || profile.Playbooks.Count > 100 || profile.FavoriteTools.Count > 1000 || profile.FavoriteTweaks.Count > 1000
            || profile.FavoriteScripts.Count > 1000 || profile.BrowserSettings.Count > 200)
            throw new InvalidDataException(L.Get("UI:ProfileTooManyEntries"));

        foreach (var script in profile.CustomScripts) ValidateCustomScript(script);
        EnsureUnique(profile.CustomScripts.Select(script => script.Id));

        foreach (var tweak in profile.CustomTweaks) ValidateCustomTweak(tweak);
        EnsureUnique(profile.CustomTweaks.Select(tweak => tweak.Id));

        foreach (var tool in profile.CustomTools) ValidateCustomTool(tool);
        EnsureUnique(profile.CustomTools.Select(tool => tool.Id));

        foreach (var playbook in profile.Playbooks) ValidatePlaybook(playbook);
        EnsureUnique(profile.Playbooks.Select(playbook => playbook.Id));

        if (profile.Appearance.Theme is not ("System" or "Light" or "Dark")
            || profile.Appearance.AccentColor.Length > 0 && !Regex.IsMatch(profile.Appearance.AccentColor, "^#[0-9A-Fa-f]{6}$")
            || profile.Appearance.Language is null || L.Normalize(profile.Appearance.Language) != profile.Appearance.Language
            || profile.FavoriteTools.Concat(profile.FavoriteTweaks).Concat(profile.FavoriteScripts)
                .Concat(profile.BrowserSettings).Concat(profile.QuickAccess?.Pinned ?? []).Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 200))
            throw new InvalidDataException(L.Get("UI:ProfileInvalid"));
    }

    public static void ValidatePlaybook(Playbook playbook)
    {
        if (playbook is null) throw new InvalidDataException(L.Get("Scripts:PlaybookInvalid"));
        playbook.Id = (playbook.Id ?? string.Empty).Trim();
        playbook.Name = (playbook.Name ?? string.Empty).Trim();
        playbook.Description = (playbook.Description ?? string.Empty).Trim();
        playbook.Steps ??= [];
        if (!IsStableId(playbook.Id) || playbook.Name.Length is < 1 or > 100 || playbook.Description.Length > 500 || playbook.Steps.Count > 200)
            throw new InvalidDataException(L.Get("Scripts:PlaybookInvalid"));
        foreach (var step in playbook.Steps)
        {
            if (step is null) throw new InvalidDataException(L.Get("Scripts:PlaybookInvalid"));
            step.Id = (step.Id ?? string.Empty).Trim();
            step.ReferenceId = (step.ReferenceId ?? string.Empty).Trim();
            step.Name = (step.Name ?? string.Empty).Trim();
            step.WingetId = (step.WingetId ?? string.Empty).Trim();
            step.Data ??= string.Empty;
            if (!IsStableId(step.Id) || step.Name.Length is < 1 or > 100 || !Enum.IsDefined(step.Type))
                throw new InvalidDataException(L.Get("Scripts:PlaybookInvalid"));
            if (step.Type == PlaybookStepType.Winget)
            {
                ValidateWingetId(step.WingetId);
                if (step.WingetSource is not (null or WingetCatalog.Source))
                    throw new InvalidDataException(L.Get("Scripts:PlaybookInvalid"));
            }
            else if (step.ReferenceId.Length == 0 || step.WingetSource is not null)
                throw new InvalidDataException(L.Get("Scripts:PlaybookInvalid"));
            PlaybookService.ValidateStepData(step);
        }
        EnsureUnique(playbook.Steps.Select(step => step.Id));
    }

    private static bool IsStableId(string id) => Regex.IsMatch(id, "^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$");

    private static void EnsureUnique(IEnumerable<string> ids)
    {
        var values = ids.ToList();
        if (values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != values.Count)
            throw new InvalidDataException(L.Get("UI:ProfileDuplicateIds"));
    }

    private static T Load<T>(string path) where T : new() => JsonStore.Load<T>(path, message => Debug.WriteLine(message));

    private static void Save<T>(string path, T data) => JsonStore.Save(path, data);

    private sealed record ImportWrite(Action<string> Stage, bool ReplaceExisting, string? CopySource = null);

    private static ImportWrite CopyFrom(string source, bool replace = false) =>
        new(staged => File.Copy(source, staged), replace, source);

    private static void ReplaceAll(IReadOnlyDictionary<string, ImportWrite> writes)
    {
        var transaction = Guid.NewGuid().ToString("N");
        var staged = writes.ToDictionary(pair => pair.Key, pair => pair.Key + $".import-{transaction}.tmp");
        var backups = writes.Keys.ToDictionary(path => path, path => path + $".import-{transaction}.bak");
        var committed = new List<string>();
        var backedUp = new List<string>();
        var createdDirectories = new List<string>();
        var succeeded = false;
        void PrepareDirectory(string directory)
        {
            if (Directory.Exists(directory)) return;
            PrepareDirectory(Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException(directory));
            Directory.CreateDirectory(directory);
            createdDirectories.Add(directory);
        }

        try
        {
            foreach (var pair in writes)
            {
                PrepareDirectory(Path.GetDirectoryName(Path.GetFullPath(pair.Key))!);
                pair.Value.Stage(staged[pair.Key]);
            }
            foreach (var path in writes.Keys)
            {
                if (writes[path].ReplaceExisting && File.Exists(path))
                {
                    File.Move(path, backups[path]);
                    backedUp.Add(path);
                }
                File.Move(staged[path], path);
                committed.Add(path);
            }
            succeeded = true;
        }
        catch (Exception importError)
        {
            Exception? rollbackError = null;
            foreach (var path in Enumerable.Reverse(committed))
                try { File.Delete(path); }
                catch (Exception ex) { rollbackError ??= ex; }
            foreach (var path in Enumerable.Reverse(backedUp))
                try
                {
                    File.Move(backups[path], path);
                }
                catch (Exception ex) { rollbackError ??= ex; }
            if (rollbackError != null)
                throw new IOException($"Profile import failed and rollback was incomplete; backup files were retained. Original error: {importError.Message}", rollbackError);
            throw;
        }
        finally
        {
            foreach (var path in staged.Values)
                try { File.Delete(path); } catch { }
            if (succeeded)
                foreach (var path in backedUp)
                    try { File.Delete(backups[path]); } catch { }
            else
                foreach (var directory in Enumerable.Reverse(createdDirectories))
                    try { Directory.Delete(directory); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class UserProfile
    {
        public int Version { get; set; }
        public List<CustomScript> CustomScripts { get; set; } = [];
        public List<CustomRegistryTweak> CustomTweaks { get; set; } = [];
        public List<ExternalTool> CustomTools { get; set; } = [];
        public List<Playbook> Playbooks { get; set; } = [];
        public HashSet<string> FavoriteTools { get; set; } = [];
        public HashSet<string> FavoriteTweaks { get; set; } = [];
        public HashSet<string> FavoriteScripts { get; set; } = [];
        public AppearanceSettings Appearance { get; set; } = new();
        public List<string> BrowserSettings { get; set; } = [];
        public QuickAccessPage.Preferences? QuickAccess { get; set; } // absent in older profiles
    }
}
