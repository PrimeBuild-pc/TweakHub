using System.IO;
using Microsoft.Win32;

namespace TweakHub.Services;

/// <summary>Where a browser may force-install extensions from. None: Chromium builds (ungoogled-chromium) without a store updater.</summary>
public enum ExtensionStore { ChromeWebStore, EdgeAddons, None }

public sealed record ChromiumBrowser(string Name, string PolicyKey, string ExePath, ExtensionStore Store)
{
    public bool UsesWebStore => Store != ExtensionStore.None;
}

/// <param name="EdgeId">The Edge Add-ons id: Edge on an unmanaged PC only force-installs from its own store.</param>
public sealed record BrowserExtension(string Id, string EdgeId, string Name, string HomeUrl);

public enum ExtensionState { NotInstalled, InstalledByTweakHub, ManagedElsewhere }

/// <summary>Installs recommended extensions through each browser's ExtensionInstallForcelist policy, with backup and removal.</summary>
public static class BrowserHardeningService
{
    // On Windows PCs outside a domain, browsers only force-install from their own store (verified in the VM: Edge blocks Chrome Web Store ids).
    internal const string WebStoreUpdateUrl = "https://clients2.google.com/service/update2/crx";
    internal const string EdgeAddonsUpdateUrl = "https://edge.microsoft.com/extensionwebstorebase/v1/crx";

    // Manifest V3 only: Chromium no longer runs MV2 (uBlock Origin, ClearURLs, Decentraleyes).
    public static IReadOnlyList<BrowserExtension> Extensions { get; } =
    [
        new("ddkjiahejlhfcafbddmgiahcphecmpfh", "cimighlppcgcoapaliogpjjdehbnofhn", "uBlock Origin Lite", "https://github.com/uBlockOrigin/uBOL-home"),
        new("pkehgijcmpdhfbdbbnkijodmdjhbjlgp", "mkejgcgkdlddbggjhhflekkondicpnop", "Privacy Badger", "https://privacybadger.org")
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

    internal static IReadOnlyDictionary<string, string?> ReadForcelist(ChromiumBrowser browser)
    {
        using var key = Registry.LocalMachine.OpenSubKey(ForcelistKey(browser)[@"HKEY_LOCAL_MACHINE\".Length..]);
        return key?.GetValueNames().ToDictionary(name => name, name => key.GetValue(name) as string, StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, string?>();
    }

    public static ExtensionState GetState(ChromiumBrowser browser, BrowserExtension extension)
    {
        var slot = FindSlot(ReadForcelist(browser), ExtensionId(browser, extension));
        return slot is null ? ExtensionState.NotInstalled
            : RegistryService.Instance.HasBackup(ForcelistKey(browser), slot) ? ExtensionState.InstalledByTweakHub
            : ExtensionState.ManagedElsewhere;
    }

    public static Task<bool> InstallAsync(ChromiumBrowser browser, BrowserExtension extension)
    {
        var values = ReadForcelist(browser);
        if (!browser.UsesWebStore || FindSlot(values, ExtensionId(browser, extension)) is not null) return Task.FromResult(false);
        return RegistryService.Instance.ApplyValuesWithBackupAsync(
            [new RegistryValueChange(ForcelistKey(browser), NextSlot(values), Entry(browser, extension), RegistryValueKind.String)]);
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
