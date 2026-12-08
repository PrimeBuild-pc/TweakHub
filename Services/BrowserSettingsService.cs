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

    // User Data folder under %LOCALAPPDATA%, which holds Local State.
    internal static readonly IReadOnlyDictionary<string, string> FlagHosts = new Dictionary<string, string>
    {
        ["chrome"] = @"Google\Chrome\User Data",
        ["edge"] = @"Microsoft\Edge\User Data",
        ["brave"] = @"BraveSoftware\Brave-Browser\User Data",
        ["vivaldi"] = @"Vivaldi\User Data",
        ["chromium"] = @"Chromium\User Data"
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

    /// <summary>Browsers found on this PC, by catalog id, with their exe.</summary>
    public static IReadOnlyDictionary<string, string> Installed()
    {
        var found = BrowserHardeningService.Detect().ToDictionary(IdOf, browser => browser.ExePath);
        var firefox = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(folder => Path.Combine(Environment.GetFolderPath(folder), @"Mozilla Firefox\firefox.exe"))
            .FirstOrDefault(File.Exists);
        if (firefox is not null) found["firefox"] = firefox;
        return found;
    }

    internal static string IdOf(ChromiumBrowser browser) => PolicyKeys.First(pair => pair.Value == browser.PolicyKey).Key;

    // ---- Policies ----

    /// <summary>Every value of the setting, or only those of the given browsers.</summary>
    public static IReadOnlyList<RegistryValueChange> Changes(BrowserSetting setting, IEnumerable<string>? browsers = null)
    {
        var only = browsers?.ToHashSet();
        return setting.Policies.SelectMany(policy => policy.Browsers.Where(browser => only is null || only.Contains(browser))
            .Select(browser => Change(browser, policy))).ToList();
    }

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

    /// <summary>State in the installed browsers only; Unavailable when none of them is installed.</summary>
    public static BrowserSettingState GetState(BrowserSetting setting, IReadOnlyCollection<string> installed)
    {
        var set = setting.IsFlag
            ? FlagTargetsByBrowser(setting, installed).Select(target => ReadFlags(target.Path).Contains(EnabledEntry(setting.Flag!))).ToList()
            : Changes(setting, installed).Select(change => IsSet(change, Current(change))).ToList();
        return Summarize(set);
    }

    private static object? Current(RegistryValueChange change) => RegistryService.Instance.GetRegistryValue(change.KeyPath, change.ValueName);

    internal static BrowserSettingState Summarize(IReadOnlyCollection<bool> set) =>
        set.Count == 0 ? BrowserSettingState.Unavailable
        : set.All(value => value) ? BrowserSettingState.Applied
        : set.Any(value => value) ? BrowserSettingState.Partial : BrowserSettingState.NotApplied;

    /// <summary>
    /// Turns settings on (writes their values) or off (deletes them) in the installed browsers, in one elevated write
    /// (one UAC prompt), then the flags. The first original of each value is backed up, so Restore puts back even a
    /// value set outside TweakHub that was turned off here. Flags need the browsers closed.
    /// </summary>
    public static async Task<bool> SetAsync(IReadOnlyCollection<BrowserSetting> settings, bool on, IReadOnlyCollection<string> installed,
        IReadOnlyCollection<RegistryValueChange>? extensions = null)
    {
        if (RunningBrowsers(settings, installed).Count > 0) return false;
        var changes = settings.Where(setting => !setting.IsFlag).SelectMany(setting => Changes(setting, installed))
            .Where(change => on || IsSet(change, Current(change)))
            .Select(change => on ? change : change with { Value = null }).Concat(extensions ?? []).ToList();
        if (changes.Count > 0 && !await RegistryService.Instance.ApplyValuesWithBackupAsync(changes)) return false;
        foreach (var setting in settings.Where(setting => setting.IsFlag))
            foreach (var (browser, path) in FlagTargetsByBrowser(setting, installed))
                SetFlag(path, browser, setting.Flag!, on, FlagBackupFile);
        MarkChanged(settings, installed);
        return true;
    }

    /// <summary>Puts back what was there before TweakHub, in every browser; values TweakHub never wrote are left alone.</summary>
    public static async Task<bool> RestoreAsync(IReadOnlyCollection<BrowserSetting> settings)
    {
        var all = PolicyKeys.Keys.ToList();
        if (RunningBrowsers(settings, all).Count > 0) return false;
        var changes = settings.Where(setting => !setting.IsFlag).SelectMany(setting => Changes(setting))
            .Where(change => RegistryService.Instance.HasBackup(change.KeyPath, change.ValueName)).ToList();
        if (changes.Count > 0 && !await RegistryService.Instance.RestoreValuesAsync(changes, changes)) return false;
        foreach (var setting in settings.Where(setting => setting.IsFlag))
            foreach (var (browser, path) in FlagTargetsByBrowser(setting, all))
                RestoreFlag(path, browser, setting.Flag!, FlagBackupFile);
        MarkChanged(settings, all);
        return true;
    }

    // ---- Flags (Local State: browser.enabled_labs_experiments) ----

    internal static string EnabledEntry(string flag) => flag + "@1";

    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string FlagBackupFile => Path.Combine(AppDataPath.UndoPath, "browser-flags.json");

    internal static string UserDataPath(string browser) => Path.Combine(LocalAppData, FlagHosts[browser]);

    private static IEnumerable<(string Browser, string Path)> FlagTargetsByBrowser(BrowserSetting setting, IReadOnlyCollection<string> browsers) =>
        setting.FlagBrowsers.Where(browsers.Contains).Select(browser => (browser, Path.Combine(UserDataPath(browser), "Local State")))
            .Where(target => File.Exists(target.Item2));

    /// <summary>Browsers that must be closed first: Local State is rewritten by the browser on exit.</summary>
    /// <remarks>Matched by exe path: Chrome and Chromium both run as chrome.exe.</remarks>
    public static IReadOnlyList<string> RunningBrowsers(IEnumerable<BrowserSetting> settings, IReadOnlyCollection<string> browsers)
    {
        var targets = settings.Where(setting => setting.IsFlag).SelectMany(setting => FlagTargetsByBrowser(setting, browsers))
            .Select(target => target.Browser).Distinct().ToList();
        if (targets.Count == 0) return [];
        var installed = Installed();
        return targets.Where(browser => installed.TryGetValue(browser, out var exe) && BrowserProcesses(exe).Count > 0)
            .Select(browser => BrowserNames[browser]).ToList();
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
    /// Turns only this flag's entry on (flag@1) or off (no entry). Before the first change the flag's original entry
    /// (or its absence) is saved, and <see cref="RestoreFlag"/> puts exactly that back.
    /// </summary>
    internal static void SetFlag(string localState, string browser, string flag, bool enable, string backupFile)
    {
        var (root, list) = ReadExperiments(localState);
        var current = list.Select(node => node?.GetValue<string>()).FirstOrDefault(entry => entry?.Split('@')[0] == flag);
        var target = enable ? EnabledEntry(flag) : null;
        if (current == target || (!enable && current != EnabledEntry(flag))) return; // off leaves other states (flag@2) alone
        var backups = LoadFlagBackups(backupFile);
        if (backups.TryAdd(browser + "|" + flag, current)) SaveFlagBackups(backupFile, backups); // saved before Local State changes
        WriteExperiments(localState, root, list, flag, target);
    }

    /// <summary>Puts back the entry saved before TweakHub's first change; does nothing for a flag TweakHub never changed.</summary>
    internal static void RestoreFlag(string localState, string browser, string flag, string backupFile)
    {
        var backups = LoadFlagBackups(backupFile);
        var key = browser + "|" + flag;
        if (!backups.TryGetValue(key, out var original)) return;
        var (root, list) = ReadExperiments(localState);
        WriteExperiments(localState, root, list, flag, original);
        backups.Remove(key);
        SaveFlagBackups(backupFile, backups);
    }

    private static (JsonObject Root, JsonArray List) ReadExperiments(string localState)
    {
        var root = JsonNode.Parse(File.ReadAllText(localState))?.AsObject() ?? throw new InvalidDataException(localState);
        var browserNode = root["browser"] as JsonObject ?? (JsonObject)(root["browser"] = new JsonObject());
        return (root, browserNode["enabled_labs_experiments"] as JsonArray ?? (JsonArray)(browserNode["enabled_labs_experiments"] = new JsonArray()));
    }

    private static void WriteExperiments(string localState, JsonObject root, JsonArray list, string flag, string? entry)
    {
        foreach (var node in list.Where(node => node?.GetValue<string>().Split('@')[0] == flag).ToList()) list.Remove(node);
        if (entry is not null) list.Add(entry);
        var temp = localState + ".tweakhub.tmp";
        File.WriteAllText(temp, root.ToJsonString());
        File.Move(temp, localState, overwrite: true);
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

    // ---- Browser restart ----

    // shortcut: kept in memory only, so the restart icon is gone after TweakHub restarts; persist it if users ask.
    private static readonly Dictionary<string, DateTime> ChangedAt = [];

    /// <summary>
    /// Every browser reads registry policies at startup; Chromium otherwise reloads them only every 15 minutes (a value
    /// written outside Group Policy sends no notification), so every change offers a restart.
    /// </summary>
    internal static IEnumerable<string> RestartBrowsers(BrowserSetting setting) => Browsers(setting);

    /// <summary>An extension forcelist or blocklist change, which the browser also reads at startup.</summary>
    public static void MarkChanged(string browser)
    {
        lock (ChangedAt) ChangedAt[browser] = DateTime.Now;
    }

    private static void MarkChanged(IEnumerable<BrowserSetting> settings, IReadOnlyCollection<string> browsers)
    {
        lock (ChangedAt)
            foreach (var browser in settings.SelectMany(RestartBrowsers).Where(browsers.Contains))
                ChangedAt[browser] = DateTime.Now;
    }

    /// <summary>Installed browsers still running a process started before a change that needs a restart.</summary>
    public static IReadOnlyList<string> PendingRestart(IReadOnlyDictionary<string, string> installed)
    {
        lock (ChangedAt)
        {
            foreach (var (browser, changed) in ChangedAt.ToList())
                if (!installed.TryGetValue(browser, out var exe) || !BrowserProcesses(exe).Any(process => process.Started < changed))
                    ChangedAt.Remove(browser);
            return ChangedAt.Keys.ToList();
        }
    }

    private static List<(int Id, DateTime Started)> BrowserProcesses(string exe)
    {
        var found = new List<(int, DateTime)>();
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
        {
            // Sandboxed children may refuse the query; the main browser process never does.
            try { if (string.Equals(process.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) found.Add((process.Id, process.StartTime)); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            finally { process.Dispose(); }
        }
        return found;
    }

    /// <summary>
    /// Closes the browser the way its window close button does (no forced kill, so it saves the session) and opens it
    /// again; with keepTabs a Chromium browser reopens the last session. False when it did not close within 60 seconds.
    /// </summary>
    public static async Task<bool> RestartAsync(string browser, string exe, bool keepTabs)
    {
        var running = BrowserProcesses(exe);
        if (running.Count > 0)
        {
            using (var close = Process.Start(new ProcessStartInfo("taskkill.exe", string.Join(" ", running.Select(process => $"/PID {process.Id}")))
                   { CreateNoWindow = true, UseShellExecute = false }))
                if (close is not null) await close.WaitForExitAsync();
            for (var waited = 0; BrowserProcesses(exe).Count > 0; waited++)
            {
                // Brave, Vivaldi and Edge ask "Close all tabs?" first: bring that window up so the user can answer it.
                if (waited == 3) ShowWindows(exe);
                if (waited == 120) return false;
                await Task.Delay(500);
            }
        }
        // Chromium browsers drop administrator rights on their own; Firefox does not, so explorer starts it as the user.
        Process.Start(browser == "firefox" ? new ProcessStartInfo(SystemTools.Explorer, $"\"{exe}\"")
            : new ProcessStartInfo(exe, keepTabs ? "--restore-last-session" : string.Empty))?.Dispose();
        return true;
    }

    private static void ShowWindows(string exe)
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            using (process)
                if (process.MainWindowHandle != IntPtr.Zero) SetForegroundWindow(process.MainWindowHandle);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);

    // ---- My preset (starred settings and extensions, exported with the profile) ----

    internal static string ExtensionEntry(BrowserExtension extension) => "ext:" + extension.Id;

    /// <summary>The preset's setting ids and "ext:" entries, in catalog order; unknown ones from newer versions are dropped.</summary>
    public static IReadOnlyList<string> Normalize(IEnumerable<string> ids)
    {
        var set = ids.ToHashSet(StringComparer.Ordinal);
        return Catalog.Select(setting => setting.Id).Concat(BrowserHardeningService.Extensions.Select(ExtensionEntry))
            .Where(set.Contains).ToList();
    }
}
