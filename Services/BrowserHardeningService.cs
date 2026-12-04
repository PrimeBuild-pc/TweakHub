using System.IO;
using Microsoft.Win32;

namespace TweakHub.Services;

/// <param name="UsesWebStore">False for Chromium builds (ungoogled-chromium) that cannot reach the Chrome Web Store updater.</param>
public sealed record ChromiumBrowser(string Name, string PolicyKey, string ExePath, bool UsesWebStore);

public sealed record BrowserExtension(string Id, string Name, string HomeUrl)
{
    public string StoreUrl => $"https://chromewebstore.google.com/detail/{Id}";
}

public enum ExtensionState { NotInstalled, InstalledByTweakHub, ManagedElsewhere }

/// <summary>Installs recommended extensions through each browser's ExtensionInstallForcelist policy, with backup and removal.</summary>
public static class BrowserHardeningService
{
    // On Windows PCs outside a domain, browsers only force-install Web Store extensions, so the Web Store updater is the source.
    internal const string WebStoreUpdateUrl = "https://clients2.google.com/service/update2/crx";

    // Manifest V3 only: Chromium no longer runs MV2 (uBlock Origin, ClearURLs, Decentraleyes).
    public static IReadOnlyList<BrowserExtension> Extensions { get; } =
    [
        new("ddkjiahejlhfcafbddmgiahcphecmpfh", "uBlock Origin Lite", "https://github.com/uBlockOrigin/uBOL-home"),
        new("pkehgijcmpdhfbdbbnkijodmdjhbjlgp", "Privacy Badger", "https://privacybadger.org")
    ];

    private static readonly (string Name, string PolicyKey, string[] RelativeExes, bool UsesWebStore)[] Known =
    [
        ("Google Chrome", @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Google\Chrome", [@"Google\Chrome\Application\chrome.exe"], true),
        ("Microsoft Edge", @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Edge", [@"Microsoft\Edge\Application\msedge.exe"], true),
        ("Brave", @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\BraveSoftware\Brave", [@"BraveSoftware\Brave-Browser\Application\brave.exe"], true),
        ("Vivaldi", @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Vivaldi", [@"Vivaldi\Application\vivaldi.exe"], true),
        ("Chromium", @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Chromium", [@"Chromium\Application\chrome.exe"], false)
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
            .Select(item => new ChromiumBrowser(item.browser.Name, item.browser.PolicyKey, item.exe!, item.browser.UsesWebStore))
            .ToList();

    internal static string ForcelistKey(ChromiumBrowser browser) => browser.PolicyKey + @"\ExtensionInstallForcelist";

    internal static string Entry(BrowserExtension extension) => $"{extension.Id};{WebStoreUpdateUrl}";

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
        var slot = FindSlot(ReadForcelist(browser), extension.Id);
        return slot is null ? ExtensionState.NotInstalled
            : RegistryService.Instance.HasBackup(ForcelistKey(browser), slot) ? ExtensionState.InstalledByTweakHub
            : ExtensionState.ManagedElsewhere;
    }

    public static Task<bool> InstallAsync(ChromiumBrowser browser, BrowserExtension extension)
    {
        var values = ReadForcelist(browser);
        if (!browser.UsesWebStore || FindSlot(values, extension.Id) is not null) return Task.FromResult(false);
        return RegistryService.Instance.ApplyValuesWithBackupAsync(
            [new RegistryValueChange(ForcelistKey(browser), NextSlot(values), Entry(extension), RegistryValueKind.String)]);
    }

    /// <summary>Deletes only a slot TweakHub wrote: the backup records that it did not exist before.</summary>
    public static Task<bool> RemoveAsync(ChromiumBrowser browser, BrowserExtension extension)
    {
        var slot = FindSlot(ReadForcelist(browser), extension.Id);
        if (slot is null || !RegistryService.Instance.HasBackup(ForcelistKey(browser), slot)) return Task.FromResult(false);
        return RegistryService.Instance.RestoreValuesAsync(
            [new RegistryValueChange(ForcelistKey(browser), slot, Entry(extension), RegistryValueKind.String)]);
    }
}
