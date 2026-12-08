using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace TweakHub.Services;

/// <summary>Where a browser may force-install extensions from. None: Chromium builds (ungoogled-chromium) without a store updater.</summary>
public enum ExtensionStore { ChromeWebStore, EdgeAddons, None }

public sealed record ChromiumBrowser(string Name, string PolicyKey, string ExePath, ExtensionStore Store)
{
    public bool UsesWebStore => Store != ExtensionStore.None;
}

/// <param name="EdgeId">The Edge Add-ons id: Edge on an unmanaged PC only force-installs from its own store.</param>
/// <param name="Presets">The built-in presets that install it.</param>
public sealed record BrowserExtension(string Id, string EdgeId, string Name, string HomeUrl, params string[] Presets);

public enum ExtensionState { NotInstalled, InstalledByTweakHub, ManagedElsewhere, InstalledByUser }

public sealed record InstalledExtension(string Id, string Name, string? UpdateUrl = null);

public enum ExtensionBlock { None, ByTweakHub, Elsewhere }

/// <summary>Installs recommended extensions through each browser's ExtensionInstallForcelist policy, with backup and removal.</summary>
public static class BrowserHardeningService
{
    // On Windows PCs outside a domain, browsers only force-install from their own store (verified in the VM: Edge blocks Chrome Web Store ids).
    internal const string WebStoreUpdateUrl = "https://clients2.google.com/service/update2/crx";
    internal const string EdgeAddonsUpdateUrl = "https://edge.microsoft.com/extensionwebstorebase/v1/crx";

    // Manifest V3 only: Chromium no longer runs MV2 (uBlock Origin, ClearURLs, Decentraleyes).
    public static IReadOnlyList<BrowserExtension> Extensions { get; } =
    [
        new("ddkjiahejlhfcafbddmgiahcphecmpfh", "cimighlppcgcoapaliogpjjdehbnofhn", "uBlock Origin Lite", "https://github.com/uBlockOrigin/uBOL-home", "privacy", "security"),
        new("pkehgijcmpdhfbdbbnkijodmdjhbjlgp", "mkejgcgkdlddbggjhhflekkondicpnop", "Privacy Badger", "https://privacybadger.org", "privacy"),
        new("nngceckbapebfimnlniiiahkandclblb", "jbkfoedolllekgbhcbcoahefnbanhhlh", "Bitwarden", "https://bitwarden.com"),
        new("oboonakemofpalcgghocfoadofidjkkk", "pdffhmdngciaglkoonimfcmckehcpafo", "KeePassXC-Browser", "https://keepassxc.org"),
        new("eimadpbcbfnmbkopoojfekhnkhdbieeh", "ifoakfbpdcdoeenechcleahebpibofpc", "Dark Reader", "https://darkreader.org"),
        new("mnjggcdmjocbbbhaepdhchncahnbgone", "mbmgnelfcpoecdepckhlhegpcehmpmji", "SponsorBlock", "https://sponsor.ajay.app")
    ];

    private static readonly (string Name, string PolicyKey, string[] RelativeExes, ExtensionStore Store)[] Known =
    [
        ("Google Chrome", @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Google\Chrome", [@"Google\Chrome\Application\chrome.exe"], ExtensionStore.ChromeWebStore),
        ("Microsoft Edge", @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Edge", [@"Microsoft\Edge\Application\msedge.exe"], ExtensionStore.EdgeAddons),
        ("Brave", @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\BraveSoftware\Brave", [@"BraveSoftware\Brave-Browser\Application\brave.exe"], ExtensionStore.ChromeWebStore),
        ("Vivaldi", @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Vivaldi", [@"Vivaldi\Application\vivaldi.exe"], ExtensionStore.ChromeWebStore),
        ("Chromium", @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Chromium", [@"Chromium\Application\chrome.exe"], ExtensionStore.None)
    ];

    public static IReadOnlyList<ChromiumBrowser> Detect() => Detect(File.Exists,
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    internal static IReadOnlyList<ChromiumBrowser> Detect(Func<string, bool> exists, params string[] roots) =>
        Known.Select(browser => (browser, exe: roots.Where(root => root.Length > 0)
                .SelectMany(root => browser.RelativeExes.Select(relative => Path.Combine(root, relative)))
                .FirstOrDefault(exists)))
            .Where(item => item.exe is not null)
            .Select(item => new ChromiumBrowser(item.browser.Name, item.browser.PolicyKey, item.exe!, item.browser.Store))
            .ToList();

    internal static string ForcelistKey(ChromiumBrowser browser) => browser.PolicyKey + @"\ExtensionInstallForcelist";

    internal static string BlocklistKey(ChromiumBrowser browser) => browser.PolicyKey + @"\ExtensionInstallBlocklist";

    internal static string ExtensionId(ChromiumBrowser browser, BrowserExtension extension) =>
        browser.Store == ExtensionStore.EdgeAddons ? extension.EdgeId : extension.Id;

    internal static string Entry(ChromiumBrowser browser, BrowserExtension extension) =>
        $"{ExtensionId(browser, extension)};{(browser.Store == ExtensionStore.EdgeAddons ? EdgeAddonsUpdateUrl : WebStoreUpdateUrl)}";

    public static string StoreUrl(ChromiumBrowser browser, BrowserExtension extension) => browser.Store == ExtensionStore.EdgeAddons
        ? $"https://microsoftedge.microsoft.com/addons/detail/{extension.EdgeId}"
        : $"https://chromewebstore.google.com/detail/{extension.Id}";

    /// <summary>The value holding this extension: entries are "id" or "id;update url".</summary>
    internal static string? FindSlot(IReadOnlyDictionary<string, string?> values, string extensionId) =>
        values.FirstOrDefault(pair => pair.Value?.Split(';')[0].Trim().Equals(extensionId, StringComparison.OrdinalIgnoreCase) == true).Key;

    internal static string NextSlot(IReadOnlyDictionary<string, string?> values)
    {
        var slot = 1;
        while (values.Keys.Any(name => name == slot.ToString(System.Globalization.CultureInfo.InvariantCulture))) slot++;
        return slot.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static IReadOnlyDictionary<string, string?> ReadForcelist(ChromiumBrowser browser) => ReadList(ForcelistKey(browser));

    private static IReadOnlyDictionary<string, string?> ReadList(string path)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path[@"HKEY_LOCAL_MACHINE\".Length..]);
        return key?.GetValueNames().ToDictionary(name => name, name => key.GetValue(name) as string, StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, string?>();
    }

    public static ExtensionState GetState(ChromiumBrowser browser, BrowserExtension extension, IReadOnlyCollection<InstalledExtension> installed)
    {
        var id = ExtensionId(browser, extension);
        var slot = FindSlot(ReadForcelist(browser), id);
        return slot is not null
            ? RegistryService.Instance.HasBackup(ForcelistKey(browser), slot) ? ExtensionState.InstalledByTweakHub : ExtensionState.ManagedElsewhere
            : installed.Any(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ? ExtensionState.InstalledByUser
            : ExtensionState.NotInstalled;
    }

    public static ExtensionBlock GetBlock(ChromiumBrowser browser, string id)
    {
        var slot = FindSlot(ReadList(BlocklistKey(browser)), id);
        return slot is null ? ExtensionBlock.None
            : RegistryService.Instance.HasBackup(BlocklistKey(browser), slot) ? ExtensionBlock.ByTweakHub : ExtensionBlock.Elsewhere;
    }

    internal static RegistryValueChange BlockChange(ChromiumBrowser browser, string slot, string id) =>
        new(BlocklistKey(browser), slot, id, RegistryValueKind.String);

    /// <summary>
    /// Disables an installed extension through ExtensionInstallBlocklist (the browser's own files are protected, so
    /// this is the supported way), or enables it again by removing only the entry TweakHub wrote.
    /// </summary>
    public static Task<bool> SetBlockedAsync(ChromiumBrowser browser, string id, bool block)
    {
        var values = ReadList(BlocklistKey(browser));
        var slot = FindSlot(values, id);
        if (block)
            return slot is not null ? Task.FromResult(false)
                : RegistryService.Instance.ApplyValuesWithBackupAsync([BlockChange(browser, NextSlot(values), id)]);
        return slot is null || !RegistryService.Instance.HasBackup(BlocklistKey(browser), slot)
            ? Task.FromResult(false) : RegistryService.Instance.RestoreValuesAsync([BlockChange(browser, slot, id)]);
    }

    /// <summary>The store page of an installed extension, which has the browser's own remove button.</summary>
    public static string StorePage(string id, string? updateUrl) =>
        updateUrl?.Contains("edge.microsoft.com", StringComparison.OrdinalIgnoreCase) == true
            ? $"https://microsoftedge.microsoft.com/addons/detail/{id}"
            : $"https://chromewebstore.google.com/detail/{id}";

    public static IReadOnlyList<InstalledExtension> InstalledExtensions(ChromiumBrowser browser) =>
        InstalledExtensions(BrowserSettingsService.UserDataPath(BrowserSettingsService.IdOf(browser)));

    /// <summary>Extensions in every profile (Default, Profile 1, ...): User Data\&lt;profile&gt;\Extensions\&lt;id&gt;\&lt;version&gt;\manifest.json.</summary>
    internal static IReadOnlyList<InstalledExtension> InstalledExtensions(string userData)
    {
        if (!Directory.Exists(userData)) return [];
        try
        {
            return Directory.EnumerateDirectories(userData).Select(profile => Path.Combine(profile, "Extensions")).Where(Directory.Exists)
                .SelectMany(Directory.EnumerateDirectories)
                .Select(folder => ReadManifest(folder))
                // Chrome Web Store Payments is part of the browser: it has no row on the extensions page either.
                .Where(item => item.Id.Length == 32 && item.Name.Length > 0 && item.Id != "nmmhkkegccagdldgiimedpiccmgmieda")
                .DistinctBy(item => item.Id).OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static readonly JsonDocumentOptions ManifestOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>The newest version's name; "__MSG_key__" names come from _locales/&lt;default_locale&gt;/messages.json.</summary>
    private static InstalledExtension ReadManifest(string extensionFolder)
    {
        var id = Path.GetFileName(extensionFolder);
        try
        {
            var version = Directory.EnumerateDirectories(extensionFolder).OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault();
            if (version is null) return new(id, string.Empty);
            var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(version, "manifest.json")), documentOptions: ManifestOptions);
            var name = manifest?["name"]?.GetValue<string>();
            var updateUrl = manifest?["update_url"]?.GetValue<string>();
            if (name is not null && name.StartsWith("__MSG_", StringComparison.Ordinal) && name.EndsWith("__", StringComparison.Ordinal))
            {
                var key = name[6..^2];
                var locale = manifest?["default_locale"]?.GetValue<string>() ?? "en";
                var messages = JsonNode.Parse(File.ReadAllText(Path.Combine(version, "_locales", locale, "messages.json")), documentOptions: ManifestOptions)?.AsObject();
                name = messages?.FirstOrDefault(pair => pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value?["message"]?.GetValue<string>();
            }
            return new(id, name ?? string.Empty, updateUrl);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return new(id, string.Empty); }
    }

    /// <summary>Forcelist values that add the extensions the browser does not list yet, each in its own free slot.</summary>
    internal static IReadOnlyList<RegistryValueChange> InstallChanges(ChromiumBrowser browser, IReadOnlyDictionary<string, string?> forcelist,
        IEnumerable<BrowserExtension> extensions)
    {
        var values = new Dictionary<string, string?>(forcelist, StringComparer.OrdinalIgnoreCase);
        var changes = new List<RegistryValueChange>();
        if (!browser.UsesWebStore) return changes;
        foreach (var extension in extensions.Where(extension => FindSlot(values, ExtensionId(browser, extension)) is null))
        {
            var slot = NextSlot(values);
            values[slot] = Entry(browser, extension);
            changes.Add(new RegistryValueChange(ForcelistKey(browser), slot, Entry(browser, extension), RegistryValueKind.String));
        }
        return changes;
    }

    public static Task<bool> InstallAsync(ChromiumBrowser browser, BrowserExtension extension)
    {
        var changes = InstallChanges(browser, ReadForcelist(browser), [extension]);
        return changes.Count == 0 ? Task.FromResult(false) : RegistryService.Instance.ApplyValuesWithBackupAsync(changes);
    }

    /// <summary>Deletes only a slot TweakHub wrote: the backup records that it did not exist before.</summary>
    public static Task<bool> RemoveAsync(ChromiumBrowser browser, BrowserExtension extension)
    {
        var slot = FindSlot(ReadForcelist(browser), ExtensionId(browser, extension));
        if (slot is null || !RegistryService.Instance.HasBackup(ForcelistKey(browser), slot)) return Task.FromResult(false);
        return RegistryService.Instance.RestoreValuesAsync(
            [new RegistryValueChange(ForcelistKey(browser), slot, Entry(browser, extension), RegistryValueKind.String)]);
    }
}
