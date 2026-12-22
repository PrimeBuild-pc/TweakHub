using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using TweakHub.Localization;

namespace TweakHub.Services;

internal enum CleanupGroup { Safe, Games, Browsers, Developer, Review }

/// <summary>A line of an item's list. <paramref name="Tag"/> is what the item needs to remove it.</summary>
internal sealed record CleanupEntry(string Label, long Bytes, object? Tag = null);

/// <summary>One selectable row of the Cleanup page. Without <see cref="Clean"/> it is information only.</summary>
internal sealed record CleanupItem(string Id, CleanupGroup Group, string Name, string Hint)
{
    /// <summary>Null when the size could not be read.</summary>
    public long? Bytes { get; init; }
    /// <summary>Bytes per drive root; empty when everything is on the system drive.</summary>
    public IReadOnlyDictionary<string, long> Drives { get; init; } = new Dictionary<string, long>();
    public IReadOnlyList<CleanupEntry> Entries { get; init; } = [];
    /// <summary>Files removed with the row beyond the ones in <see cref="Entries"/>.</summary>
    public int Unlisted { get; init; }
    /// <summary>The user picks single entries; otherwise the item is all or nothing.</summary>
    public bool PickEntries { get; init; }
    public bool Preselected { get; init; }
    /// <summary>Goes to the Recycle Bin: nothing is freed until the bin is emptied.</summary>
    public bool Recycles { get; init; }
    public string? Note { get; init; }
    public string? SettingsUri { get; init; }
    public Func<IReadOnlyList<CleanupEntry>, Task<CleanupResult>>? Clean { get; init; }
}

/// <summary>Builds the items of the quick scan. Every scan is independent, so results appear as they arrive.</summary>
internal sealed partial class CleanupScanner(CleanupService service, CleanupScope scope)
{
    private const int ListedPaths = 200;

    internal IEnumerable<Func<CancellationToken, Task<IReadOnlyList<CleanupItem>>>> Scans()
    {
        foreach (var category in CleanupService.Categories)
            yield return async token => [await CategoryAsync(category, token).ConfigureAwait(false)];
        yield return token => Task.Run(() => Browsers(token), token);
        yield return token => Task.Run(() => RecycleBinAndWindowsOld(token), token);
        yield return token => Task.Run(() => DeveloperCaches(token), token);
        yield return DockerAsync;
        yield return token => Task.Run(() => ProjectFolders(token), token);
        yield return token => Task.Run(() => Installers(token), token);
    }

    /// <summary>Same guard for every removal: the account that scanned must be the account that removes.</summary>
    private Func<IReadOnlyList<CleanupEntry>, Task<CleanupResult>> Guarded(Func<IReadOnlyList<CleanupEntry>, CleanupResult> clean) =>
        entries => Task.Run(() => CleanupScope.Current() == scope
            ? clean(entries)
            : new CleanupResult(CleanupActionStatus.Skipped, new(), "IdentityChanged"));

    private async Task<CleanupItem> CategoryAsync(CleanupCategory category, CancellationToken token)
    {
        var preview = await service.ScanAsync(scope, category, token).ConfigureAwait(false);
        var games = category == CleanupCategory.ShaderCache;
        var pendingRestart = category == CleanupCategory.WindowsUpdate && UpdateRestartPending();
        var entries = preview.Cache is { } cache
            ? cache.Select(entry => new CleanupEntry(entry.Id, entry.Bytes)).ToArray()
            : Listed(preview.Roots);
        return new(category.ToString(), games ? CleanupGroup.Games : CleanupGroup.Safe,
            L.Get("Cleanup:" + category), L.Get("Cleanup:" + category + "Hint"))
        {
            Bytes = preview.Cache?.Sum(entry => entry.Bytes) ?? preview.EstimatedBytes,
            Drives = ByDrive(preview.Roots),
            Entries = entries,
            Unlisted = preview.Cache is null ? Unlisted(preview.Roots) : 0,
            Preselected = !games && !pendingRestart,
            Note = pendingRestart ? L.Get("Cleanup:UpdatePending") : Explain(preview.Counts),
            Clean = pendingRestart || preview.CandidateCount == 0 ? null
                : _ => service.CleanAsync(scope, category, preview)
        };
    }

    /// <summary>A row that deletes the files found under folders the service itself listed.</summary>
    private CleanupItem Files(string id, CleanupGroup group, string name, string hint, string[] roots, CancellationToken token,
        string? blocked = null, Func<string?>? stillBlocked = null)
    {
        var preview = CleanupService.ScanFiles(roots, DateTime.MaxValue, token);
        return new(id, group, name, hint)
        {
            Bytes = preview.EstimatedBytes,
            Drives = ByDrive(preview.Roots),
            Entries = Listed(preview.Roots),
            Unlisted = Unlisted(preview.Roots),
            Note = blocked ?? Explain(preview.Counts),
            Clean = blocked is not null || preview.CandidateCount == 0 ? null : Guarded(_ =>
                stillBlocked?.Invoke() is null
                    ? CleanupService.CleanFiles(roots, preview.Roots, DateTime.MaxValue)
                    : new(CleanupActionStatus.Skipped, new(), "StillRunning"))
        };
    }

    private static Dictionary<string, long> ByDrive(IReadOnlyList<CleanupRoot> roots) => roots
        .GroupBy(root => Path.GetPathRoot(root.Path)!, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(group => group.Key, group => group.SelectMany(root => root.Files).Sum(file => file.Stamp.Length),
            StringComparer.OrdinalIgnoreCase);

    private static CleanupEntry[] Listed(IReadOnlyList<CleanupRoot> roots) => roots.SelectMany(root => root.Files)
        .OrderByDescending(file => file.Stamp.Length).Take(ListedPaths)
        .Select(file => new CleanupEntry(file.Path, file.Stamp.Length)).ToArray();

    private static int Unlisted(IReadOnlyList<CleanupRoot> roots) =>
        Math.Max(0, roots.Sum(root => root.Files.Count) - ListedPaths);

    /// <summary>Only what the user can act on: files too recent to touch are normal and not listed.</summary>
    private static string? Explain(CleanupCounts counts)
    {
        var reasons = counts.Skipped.Where(item => item.Key is CleanupReason.Inaccessible or CleanupReason.Locked)
            .Select(item => L.Format("Cleanup:Reason", item.Value, L.Get("Cleanup:" + item.Key))).ToArray();
        return reasons.Length == 0 ? null : string.Join(" · ", reasons);
    }

    private static bool UpdateRestartPending()
    {
        using var key = Registry.LocalMachine.OpenSubKey(
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        return key is not null;
    }

    // ----- Browsers: rebuildable cache folders only, never cookies, history, passwords or site storage. -----

    private static readonly string[] ChromiumCaches =
        ["Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache"];
    private static readonly string[] ChromiumSharedCaches = ["ShaderCache", "GrShaderCache", "GraphiteDawnCache"];
    private static readonly string[] FirefoxCaches = ["cache2", "startupCache", "thumbnails", "shader-cache"];

    internal static readonly (string Name, string Folder, string Process)[] ChromiumBrowsers =
    [
        ("Microsoft Edge", @"Microsoft\Edge\User Data", "msedge"),
        ("Google Chrome", @"Google\Chrome\User Data", "chrome"),
        ("Brave", @"BraveSoftware\Brave-Browser\User Data", "brave"),
        ("Vivaldi", @"Vivaldi\User Data", "vivaldi"),
        ("Chromium", @"Chromium\User Data", "chrome"),
        ("Opera", @"Opera Software\Opera Stable", "opera"),
        ("Opera GX", @"Opera Software\Opera GX Stable", "opera")
    ];

    private static readonly (string Name, string Folder, string Process)[] FirefoxBrowsers =
    [
        ("Mozilla Firefox", @"Mozilla\Firefox\Profiles", "firefox"),
        ("LibreWolf", @"librewolf\Profiles", "librewolf"),
        ("Waterfox", @"Waterfox\Profiles", "waterfox")
    ];

    /// <summary>The cache folders of every profile under a Chromium "User Data" folder (Opera keeps one there).</summary>
    internal static string[] ChromiumCacheRoots(string userData)
    {
        if (!Directory.Exists(userData)) return [];
        var profiles = Directory.EnumerateDirectories(userData).Where(folder =>
        {
            var name = Path.GetFileName(folder);
            return name is "Default" or "Guest Profile" || name.StartsWith("Profile ", StringComparison.Ordinal);
        }).Append(userData);
        return profiles.SelectMany(profile => ChromiumCaches.Select(cache => Path.Combine(profile, cache)))
            .Concat(ChromiumSharedCaches.Select(cache => Path.Combine(userData, cache)))
            .Where(Directory.Exists).ToArray();
    }

    internal static string[] FirefoxCacheRoots(string profiles) => !Directory.Exists(profiles) ? [] :
        Directory.EnumerateDirectories(profiles)
            .SelectMany(profile => FirefoxCaches.Select(cache => Path.Combine(profile, cache)))
            .Where(Directory.Exists).ToArray();

    private IReadOnlyList<CleanupItem> Browsers(CancellationToken token)
    {
        if (scope.UserLocal is not { } local) return [];
        var found = ChromiumBrowsers.Select(browser => (browser.Name, browser.Process,
                Roots: ChromiumCacheRoots(Path.Combine(local, browser.Folder))))
            .Concat(FirefoxBrowsers.Select(browser => (browser.Name, browser.Process,
                Roots: FirefoxCacheRoots(Path.Combine(local, browser.Folder)))));
        return found.Where(browser => browser.Roots.Length > 0).Select(browser =>
        {
            string? Running() => IsRunning(browser.Process) ? L.Format("Cleanup:BrowserRunning", browser.Name) : null;
            return Files("browser:" + browser.Name, CleanupGroup.Browsers, browser.Name, L.Get("Cleanup:BrowserHint"),
                browser.Roots, token, Running(), Running);
        }).ToArray();
    }

    private static bool IsRunning(string name)
    {
        var processes = Process.GetProcessesByName(name);
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }

    // ----- Recycle Bin (Windows empties it) and Windows.old (Windows removes it). -----

    private IReadOnlyList<CleanupItem> RecycleBinAndWindowsOld(CancellationToken token)
    {
        var items = new List<CleanupItem>();
        var bin = new RecycleBinInfo { Size = Marshal.SizeOf<RecycleBinInfo>() };
        if (SHQueryRecycleBin(null, ref bin) == 0)
            items.Add(new("RecycleBin", CleanupGroup.Safe, L.Get("Cleanup:RecycleBin"), L.Get("Cleanup:RecycleBinHint"))
            {
                Bytes = bin.Bytes,
                Clean = bin.Count == 0 ? null : Guarded(_ =>
                {
                    // No confirmation, progress window or sound: the page has already asked.
                    var result = SHEmptyRecycleBin(IntPtr.Zero, null, 0x7);
                    return CleanupService.ToResult(result == 0
                        ? new() { Completed = (int)Math.Min(bin.Count, int.MaxValue), Bytes = bin.Bytes }
                        : new() { Failed = 1 });
                })
            });

        var old = Path.Combine(Path.GetPathRoot(scope.Windows) ?? @"C:\", "Windows.old");
        if (Directory.Exists(old))
            items.Add(new("WindowsOld", CleanupGroup.Safe, "Windows.old", L.Get("Cleanup:WindowsOldHint"))
            {
                Bytes = FolderSize(old, token),
                SettingsUri = "ms-settings:storagesense"
            });
        return items;
    }

    /// <summary>A size for display only: links are not followed and unreadable folders are left out.</summary>
    internal static long FolderSize(string folder, CancellationToken token)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
        };
        long total = 0;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", options))
        {
            token.ThrowIfCancellationRequested();
            total += file.Length;
        }
        return total;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RecycleBinInfo
    {
        public int Size;
        public long Bytes, Count;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHQueryRecycleBinW")]
    private static extern int SHQueryRecycleBin(string? root, ref RecycleBinInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHEmptyRecycleBinW")]
    private static extern int SHEmptyRecycleBin(IntPtr window, string? root, uint flags);
}
