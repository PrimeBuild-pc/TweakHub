using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace TweakHub.Services;

public sealed class BrowserPolicyValue
{
    public string[] Browsers { get; set; } = [];
    /// <summary>Value name; a "Sub\Name" form writes under a subkey (Firefox dictionary policies).</summary>
    public string Name { get; set; } = string.Empty;
    public JsonElement Value { get; set; }
}

public sealed class BrowserSetting
{
    public string Id { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public int Risk { get; set; }
    public string[] Presets { get; set; } = [];
    public bool Restart { get; set; }
    public BrowserPolicyValue[] Policies { get; set; } = [];
    /// <summary>A chrome://flags entry, kept in each browser's Local State; only flags that never expire.</summary>
    public string? Flag { get; set; }
    public string[] FlagBrowsers { get; set; } = [];
    [JsonIgnore] public bool IsFlag => Flag is not null;
}

public enum BrowserSettingState { NotApplied, Partial, Applied, Unavailable }

/// <summary>Single browser settings from Resources/BrowserSettings.json: machine policies (with the registry backup) and never-expiring flags.</summary>
public static class BrowserSettingsService
{
    public static readonly string[] Categories = ["privacy", "ai", "performance", "security"];
    public static readonly string[] PresetIds = ["privacy", "performance", "security"];

    internal static readonly IReadOnlyDictionary<string, string> PolicyKeys = new Dictionary<string, string>
    {
        ["chrome"] = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Google\Chrome",
        ["edge"] = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Edge",
        ["brave"] = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\BraveSoftware\Brave",
        ["vivaldi"] = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Vivaldi",
        ["chromium"] = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Chromium",
        ["firefox"] = @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Mozilla\Firefox"
    };

    // User Data folder under %LOCALAPPDATA% and the process that must be closed before Local State is edited.
    internal static readonly IReadOnlyDictionary<string, (string UserData, string Process)> FlagHosts =
        new Dictionary<string, (string, string)>
        {
            ["chrome"] = (@"Google\Chrome\User Data", "chrome"),
            ["edge"] = (@"Microsoft\Edge\User Data", "msedge"),
            ["brave"] = (@"BraveSoftware\Brave-Browser\User Data", "brave"),
            ["vivaldi"] = (@"Vivaldi\User Data", "vivaldi"),
            ["chromium"] = (@"Chromium\User Data", "chrome")
        };

    public static readonly IReadOnlyDictionary<string, string> BrowserNames = new Dictionary<string, string>
    {
        ["chrome"] = "Chrome", ["edge"] = "Edge", ["brave"] = "Brave",
        ["vivaldi"] = "Vivaldi", ["chromium"] = "Chromium", ["firefox"] = "Firefox"
    };

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };

    public static IReadOnlyList<BrowserSetting> Catalog { get; } = LoadCatalog();

    private sealed class CatalogFile { public List<BrowserSetting> Settings { get; set; } = []; }

    private static IReadOnlyList<BrowserSetting> LoadCatalog()
    {
        using var stream = typeof(BrowserSettingsService).Assembly.GetManifestResourceStream("TweakHub.Resources.BrowserSettings.json")
            ?? throw new InvalidOperationException("BrowserSettings.json is missing.");
        return JsonSerializer.Deserialize<CatalogFile>(stream, JsonOptions)!.Settings;
    }

    public static IEnumerable<BrowserSetting> Preset(string preset) => Catalog.Where(setting => setting.Presets.Contains(preset));

    public static IEnumerable<string> Browsers(BrowserSetting setting) => setting.IsFlag ? setting.FlagBrowsers
        : setting.Policies.SelectMany(policy => policy.Browsers).Distinct();

    // ---- Policies ----

    public static IReadOnlyList<RegistryValueChange> Changes(BrowserSetting setting) =>
        setting.Policies.SelectMany(policy => policy.Browsers.Select(browser => Change(browser, policy))).ToList();

    private static RegistryValueChange Change(string browser, BrowserPolicyValue policy)
    {
        var split = policy.Name.LastIndexOf('\\');
        var key = split < 0 ? PolicyKeys[browser] : PolicyKeys[browser] + "\\" + policy.Name[..split];
        var name = policy.Name[(split + 1)..];
        return policy.Value.ValueKind == JsonValueKind.String
            ? new(key, name, policy.Value.GetString(), RegistryValueKind.String)
            : new(key, name, policy.Value.GetInt32());
    }

    internal static bool IsSet(RegistryValueChange change, object? current) => change.Value switch
    {
        string text => current is string value && value == text,
        int number => current is int value && value == number,
        _ => false
    };

    public static bool HasBackup(BrowserSetting setting) => setting.IsFlag
        ? FlagBackups().Keys.Any(key => key.EndsWith("|" + setting.Flag, StringComparison.Ordinal))
        : Changes(setting).Any(change => RegistryService.Instance.HasBackup(change.KeyPath, change.ValueName));

    public static BrowserSettingState GetState(BrowserSetting setting)
    {
        var set = setting.IsFlag
            ? FlagTargets(setting).Select(path => ReadFlags(path).Contains(EnabledEntry(setting.Flag!))).ToList()
            : Changes(setting).Select(change => IsSet(change, RegistryService.Instance.GetRegistryValue(change.KeyPath, change.ValueName))).ToList();
        return Summarize(set);
    }

    internal static BrowserSettingState Summarize(IReadOnlyCollection<bool> set) =>
        set.Count == 0 ? BrowserSettingState.Unavailable
        : set.All(value => value) ? BrowserSettingState.Applied
        : set.Any(value => value) ? BrowserSettingState.Partial : BrowserSettingState.NotApplied;

    /// <summary>Applies every policy in one elevated write (one UAC prompt), then the flags. Flags need the browsers closed.</summary>
    public static async Task<bool> ApplyAsync(IReadOnlyCollection<BrowserSetting> settings)
    {
        if (RunningBrowsers(settings).Count > 0) return false;
        var changes = settings.Where(setting => !setting.IsFlag).SelectMany(Changes).ToList();
        if (changes.Count > 0 && !await RegistryService.Instance.ApplyValuesWithBackupAsync(changes)) return false;
        foreach (var setting in settings.Where(setting => setting.IsFlag))
            foreach (var (browser, path) in FlagTargetsByBrowser(setting))
                SetFlag(path, browser, setting.Flag!, enable: true, FlagBackupFile);
        return true;
    }

    /// <summary>Puts back what was there before TweakHub; values TweakHub never wrote are left alone.</summary>
    public static async Task<bool> RestoreAsync(IReadOnlyCollection<BrowserSetting> settings)
    {
        if (RunningBrowsers(settings).Count > 0) return false;
        var changes = settings.Where(setting => !setting.IsFlag).SelectMany(Changes)
            .Where(change => RegistryService.Instance.HasBackup(change.KeyPath, change.ValueName)).ToList();
        if (changes.Count > 0 && !await RegistryService.Instance.RestoreValuesAsync(changes, changes)) return false;
        foreach (var setting in settings.Where(setting => setting.IsFlag))
            foreach (var (browser, path) in FlagTargetsByBrowser(setting))
                SetFlag(path, browser, setting.Flag!, enable: false, FlagBackupFile);
        return true;
    }

    // ---- Flags (Local State: browser.enabled_labs_experiments) ----

    internal static string EnabledEntry(string flag) => flag + "@1";

    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string FlagBackupFile => Path.Combine(AppDataPath.UndoPath, "browser-flags.json");

    private static IEnumerable<(string Browser, string Path)> FlagTargetsByBrowser(BrowserSetting setting) =>
        setting.FlagBrowsers.Select(browser => (browser, Path.Combine(LocalAppData, FlagHosts[browser].UserData, "Local State")))
            .Where(target => File.Exists(target.Item2));

    private static IEnumerable<string> FlagTargets(BrowserSetting setting) => FlagTargetsByBrowser(setting).Select(target => target.Path);

    /// <summary>Browsers that must be closed first: Local State is rewritten by the browser on exit.</summary>
    public static IReadOnlyList<string> RunningBrowsers(IEnumerable<BrowserSetting> settings) =>
        settings.Where(setting => setting.IsFlag).SelectMany(FlagTargetsByBrowser).Select(target => target.Browser).Distinct()
            .Where(browser => IsRunning(FlagHosts[browser].Process)).Select(browser => BrowserNames[browser]).ToList();

    private static bool IsRunning(string process)
    {
        var found = Process.GetProcessesByName(process);
        foreach (var item in found) item.Dispose();
        return found.Length > 0;
    }

    internal static IReadOnlyList<string> ReadFlags(string localState)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(localState))?["browser"]?["enabled_labs_experiments"]?.AsArray()
                .Select(node => node?.GetValue<string>() ?? string.Empty).ToList() ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// Adds or removes only this flag's entry. Before the first change the flag's original entry (or its absence) is saved,
    /// and restore puts exactly that back.
    /// </summary>
    internal static void SetFlag(string localState, string browser, string flag, bool enable, string backupFile)
    {
        var root = JsonNode.Parse(File.ReadAllText(localState))?.AsObject() ?? throw new InvalidDataException(localState);
        var browserNode = root["browser"] as JsonObject ?? (JsonObject)(root["browser"] = new JsonObject());
        var list = browserNode["enabled_labs_experiments"] as JsonArray ?? (JsonArray)(browserNode["enabled_labs_experiments"] = new JsonArray());
        var current = list.Select(node => node?.GetValue<string>()).FirstOrDefault(entry => entry?.Split('@')[0] == flag);
        var backups = LoadFlagBackups(backupFile);
        var key = browser + "|" + flag;
        string? target;
        if (enable)
        {
            if (current == EnabledEntry(flag)) return;
            if (!backups.ContainsKey(key))
            {
                backups[key] = current;
                SaveFlagBackups(backupFile, backups); // saved before Local State changes
            }
            target = EnabledEntry(flag);
        }
        else
        {
            if (!backups.TryGetValue(key, out target)) return;
        }

        foreach (var node in list.Where(node => node?.GetValue<string>().Split('@')[0] == flag).ToList()) list.Remove(node);
        if (target is not null) list.Add(target);
        var temp = localState + ".tweakhub.tmp";
        File.WriteAllText(temp, root.ToJsonString());
        File.Move(temp, localState, overwrite: true);
        if (!enable)
        {
            backups.Remove(key);
            SaveFlagBackups(backupFile, backups);
        }
    }

    private static Dictionary<string, string?> FlagBackups() => LoadFlagBackups(FlagBackupFile);

    private static Dictionary<string, string?> LoadFlagBackups(string file)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string?>>(File.ReadAllText(file)) ?? []; }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    private static void SaveFlagBackups(string file, Dictionary<string, string?> backups)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (backups.Count == 0) { File.Delete(file); return; }
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(backups, JsonOptions));
        File.Move(file + ".tmp", file, overwrite: true);
    }

    // ---- Saved selection (exported with the profile) ----

    /// <summary>Ids of the settings the user turned on, in catalog order; unknown ids from newer versions are dropped.</summary>
    public static IReadOnlyList<string> Normalize(IEnumerable<string> ids)
    {
        var set = ids.ToHashSet(StringComparer.Ordinal);
        return Catalog.Where(setting => set.Contains(setting.Id)).Select(setting => setting.Id).ToList();
    }

    public static void Remember(IEnumerable<BrowserSetting> settings, bool on)
    {
        var selection = UserDataService.Instance.LoadBrowserSettings().ToHashSet(StringComparer.Ordinal);
        foreach (var setting in settings)
            if (on) selection.Add(setting.Id); else selection.Remove(setting.Id);
        UserDataService.Instance.SaveBrowserSettings(Normalize(selection));
    }
}
