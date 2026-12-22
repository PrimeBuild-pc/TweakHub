using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using TweakHub.Localization;

namespace TweakHub.Services;

/// <summary>Personal files the user reviews one by one. They only ever go to the Recycle Bin.</summary>
internal sealed partial class CleanupScanner
{
    private const int DuplicateGroupsShown = 100;
    private const long SmallestDuplicate = 100 * 1024;
    private const int PartialLength = 64 * 1024;

    // Cloud placeholders (recall on open or on data access) are never read: that would download them.
    private const FileAttributes Personal = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint |
        FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    private static readonly HashSet<string> PackageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle", ".iso" };

    private static readonly HashSet<string> DuplicateExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp", ".txt", ".rtf", ".epub",
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".heic", ".raw", ".cr2", ".nef", ".psd",
        ".mp4", ".mkv", ".mov", ".avi", ".wmv", ".webm", ".m4v"
    };

    private static string Folder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);

    private static string[] DownloadsAndDesktop() =>
        [Path.Combine(Folder(Environment.SpecialFolder.UserProfile), "Downloads"), Folder(Environment.SpecialFolder.DesktopDirectory)];

    /// <summary>Ordinary personal files under the roots, never inside git repositories or build folders.</summary>
    internal static IReadOnlyList<CleanupFile> PersonalFiles(IEnumerable<string> roots, Func<string, bool> extension,
        CancellationToken token, int depth = 32)
    {
        var files = new List<CleanupFile>();
        foreach (var root in roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var level = Path.TrimEndingDirectorySeparator(root).Count(c => c == '\\');
            files.AddRange(CleanupFiles.Scan(root, DateTime.MaxValue, new(), token, entry =>
                (entry.Attributes & Personal) == 0 && (entry is DirectoryInfo folder
                    ? folder.Name is not ("node_modules" or "bin" or "obj" or "target") &&
                      !Path.Exists(Path.Combine(folder.FullName, ".git")) &&
                      folder.FullName.Count(c => c == '\\') - level <= depth
                    : extension(entry.Extension))));
        }
        // Desktop can sit inside Documents and similar: the same file must not look like two copies.
        return files.DistinctBy(file => (file.Stamp.Volume, file.Stamp.IdLow, file.Stamp.IdHigh)).ToArray();
    }

    // ----- Installers -----

    private IReadOnlyList<CleanupItem> Installers(CancellationToken token)
    {
        if (scope.UserLocal is null) return [];
        var installed = InstalledNames();
        var found = new List<CleanupEntry>();
        foreach (var file in PersonalFiles(DownloadsAndDesktop(),
                     extension => PackageExtensions.Contains(extension) || extension.Equals(".exe", StringComparison.OrdinalIgnoreCase),
                     token, depth: 2))
        {
            token.ThrowIfCancellationRequested();
            if (InstallerEvidence(file.Path, installed) is not { } evidence) continue;
            var days = Math.Max(0, (DateTime.UtcNow - DateTime.FromFileTimeUtc(file.Stamp.Modified)).Days);
            found.Add(new($"{file.Path}\n{evidence} · {L.Format("Cleanup:AgeDays", days)}", file.Stamp.Length, file));
        }
        if (found.Count == 0) return [];
        return
        [
            new("Installers", CleanupGroup.Review, L.Get("Cleanup:Installers"), L.Get("Cleanup:InstallersHint"))
            {
                Bytes = found.Sum(entry => entry.Bytes),
                Entries = found.OrderByDescending(entry => entry.Bytes).ToArray(),
                PickEntries = true,
                Recycles = true,
                Clean = Guarded(entries => Recycle(entries.Select(entry => (CleanupFile)entry.Tag!), DownloadsAndDesktop()))
            }
        ];
    }

    /// <summary>Why a file looks like an installer, or null. A name alone is never enough for a program.</summary>
    internal static string? InstallerEvidence(string path, IReadOnlySet<string> installed)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".iso") return L.Get("Cleanup:EvidenceDiscImage");
        if (PackageExtensions.Contains(extension)) return L.Get("Cleanup:EvidencePackage");
        if (extension != ".exe") return null;
        try
        {
            var version = FileVersionInfo.GetVersionInfo(path);
            var described = $"{version.FileDescription} {version.ProductName}";
            if (described.Contains("setup", StringComparison.OrdinalIgnoreCase) ||
                described.Contains("install", StringComparison.OrdinalIgnoreCase))
                return L.Get("Cleanup:EvidenceDescription");

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var head = new byte[(int)Math.Min(stream.Length, 2 << 20)];
            stream.ReadExactly(head);
            var text = Encoding.Latin1.GetString(head);
            foreach (var (marker, builder) in InstallerMarkers)
                if (text.Contains(marker, StringComparison.Ordinal))
                    return L.Format("Cleanup:EvidenceBuilder", builder);

            var product = version.ProductName?.Trim();
            return product is { Length: > 3 } && installed.Contains(product) ? L.Format("Cleanup:EvidenceInstalled", product) : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static readonly (string Marker, string Builder)[] InstallerMarkers =
    [
        ("Nullsoft.NSIS", "NSIS"), ("Inno Setup", "Inno Setup"), ("InstallShield", "InstallShield"), (".wixburn", "WiX")
    ];

    private static HashSet<string> InstalledNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64),
                     (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var uninstall = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            foreach (var name in uninstall?.GetSubKeyNames() ?? [])
            {
                using var app = uninstall!.OpenSubKey(name);
                if (app?.GetValue("DisplayName") is string display) names.Add(display.Trim());
            }
        }
        return names;
    }

    // ----- Duplicates -----

    private static string[] DuplicateRoots() =>
    [
        Folder(Environment.SpecialFolder.MyDocuments), Folder(Environment.SpecialFolder.MyPictures),
        Folder(Environment.SpecialFolder.MyVideos), .. DownloadsAndDesktop()
    ];

    internal Task<IReadOnlyList<CleanupItem>> DuplicatesAsync(CancellationToken token) => Task.Run<IReadOnlyList<CleanupItem>>(() =>
    {
        if (scope.UserLocal is null) return [];
        var groups = FindDuplicates(PersonalFiles(DuplicateRoots(), DuplicateExtensions.Contains, token), SmallestDuplicate, token);
        return groups.Take(DuplicateGroupsShown).Select((copies, index) => new CleanupItem("duplicate:" + index,
            CleanupGroup.Review, Path.GetFileName(copies[0].Path), L.Format("Cleanup:DuplicateHint", copies.Count))
        {
            // What can go: every copy but the one that stays.
            Bytes = copies[0].Stamp.Length * (copies.Count - 1),
            Entries = copies.Select(file => new CleanupEntry(file.Path, file.Stamp.Length, file)).ToArray(),
            PickEntries = true,
            Recycles = true,
            Clean = Guarded(entries => RecycleDuplicates(copies, entries.Select(entry => (CleanupFile)entry.Tag!).ToArray(),
                DuplicateRoots()))
        }).ToArray();
    }, token);

    /// <summary>Same size, then same first 64 KiB, then same SHA-256. Largest reclaimable groups first.</summary>
    internal static IReadOnlyList<IReadOnlyList<CleanupFile>> FindDuplicates(IEnumerable<CleanupFile> files, long smallest,
        CancellationToken token)
    {
        return files.Where(file => file.Stamp.Length >= smallest).GroupBy(file => file.Stamp.Length)
            .Where(group => group.Count() > 1)
            .SelectMany(group => SameHash(group, PartialLength))
            .SelectMany(group => SameHash(group, long.MaxValue))
            .Select(group => (IReadOnlyList<CleanupFile>)group.OrderBy(file => file.Stamp.Created).ToArray())
            .OrderByDescending(group => group[0].Stamp.Length * (group.Count - 1))
            .ToArray();

        IEnumerable<IEnumerable<CleanupFile>> SameHash(IEnumerable<CleanupFile> group, long length) => group
            .Select(file => (File: file, Hash: Hash(file.Path, length, token)))
            .Where(item => item.Hash is not null)
            .GroupBy(item => item.Hash!, item => item.File)
            .Where(same => same.Count() > 1);
    }

    private static string? Hash(string path, long length, CancellationToken token)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1 << 20];
            int read;
            while (length > 0 && (read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, length))) > 0)
            {
                token.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
                length -= read;
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    // ----- Removal -----

    /// <summary>Recycles the chosen copies while holding one that stays, so a group can never lose every copy.</summary>
    internal static CleanupResult RecycleDuplicates(IReadOnlyList<CleanupFile> copies, IReadOnlyList<CleanupFile> chosen,
        IReadOnlyList<string> roots, Func<string, Func<bool>, bool>? recycle = null)
    {
        var counts = new CleanupCounts();
        SafeFileHandle? keeper = null;
        try
        {
            foreach (var copy in copies.Where(copy => !chosen.Contains(copy)))
            {
                try
                {
                    keeper = CleanupFiles.Hold(copy);
                    break;
                }
                catch (CleanupPathException) { }
            }
            if (keeper is null)
            {
                foreach (var _ in chosen) counts.Skip(CleanupReason.RecentOrProtected);
                return new(CleanupActionStatus.Skipped, counts, "KeepOneCopy");
            }
            return Recycle(chosen.Where(copies.Contains), roots, recycle);
        }
        finally { keeper?.Dispose(); }
    }

    /// <summary>Sends unchanged files under the roots to the Recycle Bin. Nothing is ever deleted outright.</summary>
    internal static CleanupResult Recycle(IEnumerable<CleanupFile> files, IReadOnlyList<string> roots,
        Func<string, Func<bool>, bool>? recycle = null)
    {
        var counts = new CleanupCounts();
        foreach (var file in files)
        {
            try
            {
                if (!roots.Any(root => root.Length > 0 && CleanupFiles.IsWithin(root, file.Path)))
                    throw new CleanupPathException(CleanupReason.Unsafe);
                using var ancestors = CleanupFiles.LockPath(Path.GetDirectoryName(file.Path)!);
                // Held until the shell is done: no writes, and renaming stays possible for the move to the bin.
                using var held = CleanupFiles.Hold(file, FileShare.Read | FileShare.Delete);
                var replaced = false;
                // Asked again as the shell is about to move it, since the path could name another file by then.
                bool StillSame()
                {
                    try { replaced = CleanupFiles.Stamp(file.Path) != file.Stamp; }
                    catch (CleanupPathException) { replaced = true; }
                    return !replaced;
                }
                if ((recycle ?? RecycleBin.Send)(file.Path, StillSame))
                {
                    counts.Completed++;
                    counts.Bytes += file.Stamp.Length;
                }
                else if (replaced) counts.Skip(CleanupReason.Changed);
                else if (!RecycleBin.Fits(file.Path, file.Stamp.Length)) counts.Skip(CleanupReason.NoRoomInBin);
                else counts.Failed++;
            }
            catch (CleanupPathException ex) { counts.Record(ex); }
        }
        return CleanupService.ToResult(counts);
    }
}
