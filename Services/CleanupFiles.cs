using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TweakHub.Services;

internal sealed record CleanupFile(string Path, CleanupFileStamp Stamp);
internal readonly record struct CleanupFileStamp(ulong Volume, ulong IdLow, ulong IdHigh, long Created,
    long Modified, long Changed, long Length);

internal enum CleanupReason { Missing, Inaccessible, Unsafe, RecentOrProtected, Locked, Changed, NoRoomInBin, Unexpected }

internal sealed class CleanupCounts
{
    public int Completed { get; set; }
    public Dictionary<CleanupReason, int> Skipped { get; } = [];
    public int Failed { get; set; }
    public long Bytes { get; set; }

    public void Add(CleanupCounts other)
    {
        Completed += other.Completed;
        Failed += other.Failed;
        Bytes += other.Bytes;
        foreach (var (reason, count) in other.Skipped)
            Skipped[reason] = Skipped.GetValueOrDefault(reason) + count;
    }

    public void Skip(CleanupReason reason) => Skipped[reason] = Skipped.GetValueOrDefault(reason) + 1;
    public void Record(CleanupPathException exception)
    {
        if (exception.Reason == CleanupReason.Unexpected) Failed++;
        else Skip(exception.Reason);
    }
}

internal sealed class CleanupPathException(CleanupReason reason) : IOException
{
    public CleanupReason Reason { get; } = reason;
}

internal static class CleanupFiles
{
    private const uint ReadAttributes = 0x80;
    private const uint ListDirectory = 0x1;
    private const uint DeleteAccess = 0x10000;
    private const uint GenericRead = 0x80000000;
    private const uint OpenExisting = 3;
    private const uint NoFollow = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const int FileBasicInfo = 0;
    private const int FileStandardInfo = 1;
    private const int FileDispositionInfo = 4;
    private const int FileIdInfo = 18;
    private const int MaxDepth = 32;

    private const FileAttributes ProtectedAttributes = FileAttributes.ReparsePoint | FileAttributes.Offline |
        FileAttributes.System | FileAttributes.ReadOnly | FileAttributes.Device;

    // Temp also contains crash and installer diagnostics. Preserve the recognizable forms regardless of age.
    private static readonly HashSet<string> DiagnosticExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".log", ".etl", ".evtx", ".dmp", ".mdmp", ".hdmp", ".wer", ".blg", ".pml", ".trace"
    };

    /// <param name="include">Asked for every entry before it is opened; false drops a file or a whole folder.</param>
    internal static IReadOnlyList<CleanupFile> Scan(string root, DateTime cutoff, CleanupCounts counts,
        CancellationToken token, Func<FileSystemInfo, bool>? include = null)
    {
        var candidates = new List<CleanupFile>();
        try
        {
            using var ancestors = LockPath(root);
            Walk(root, 0);
        }
        catch (CleanupPathException ex) { counts.Record(ex); }
        return candidates;

        void Walk(string directory, int depth)
        {
            try
            {
                // The default options would silently skip hidden and system entries instead of counting them.
                var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
                foreach (var info in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", options))
                {
                    token.ThrowIfCancellationRequested();
                    var entry = info.FullName;
                    if (include?.Invoke(info) == false) continue;
                    try
                    {
                        using var handle = Open(entry, ReadAttributes, FileShare.Read);
                        var basic = Read<BasicInformation>(handle, FileBasicInfo);
                        if ((basic.Attributes & ProtectedAttributes) != 0)
                        {
                            counts.Skip((basic.Attributes & FileAttributes.ReparsePoint) != 0
                                ? CleanupReason.Unsafe : CleanupReason.RecentOrProtected);
                        }
                        else if ((basic.Attributes & FileAttributes.Directory) != 0)
                        {
                            if (depth < MaxDepth) Walk(entry, depth + 1);
                            else counts.Skip(CleanupReason.Unsafe);
                        }
                        else if (IsEligible(entry, basic, cutoff))
                        {
                            candidates.Add(new(entry, ReadStamp(handle, basic)));
                        }
                        else counts.Skip(CleanupReason.RecentOrProtected);
                    }
                    catch (CleanupPathException ex) { counts.Record(ex); }
                }
            }
            catch (UnauthorizedAccessException) { counts.Skip(CleanupReason.Inaccessible); }
            catch (DirectoryNotFoundException) { counts.Skip(CleanupReason.Missing); }
            catch (IOException) { counts.Failed++; }
        }
    }

    internal static CleanupCounts Clean(string root, IReadOnlyList<CleanupFile> candidates, DateTime cutoff)
    {
        var counts = new CleanupCounts();
        foreach (var batch in candidates.GroupBy(item => Path.GetDirectoryName(item.Path)!, StringComparer.Ordinal))
        {
            try
            {
                if (!IsWithin(root, batch.Key)) throw new CleanupPathException(CleanupReason.Unsafe);
                using var ancestors = LockPath(batch.Key);
                foreach (var item in batch)
                {
                    try
                    {
                        // Open exclusively, validate the object itself, and delete by the same handle.
                        using var handle = Open(item.Path, ReadAttributes | DeleteAccess, FileShare.None);
                        var basic = Read<BasicInformation>(handle, FileBasicInfo);
                        if ((basic.Attributes & (FileAttributes.Directory | ProtectedAttributes)) != 0)
                            throw new CleanupPathException(CleanupReason.Unsafe);
                        if (!IsEligible(item.Path, basic, cutoff) || ReadStamp(handle, basic) != item.Stamp)
                            throw new CleanupPathException(CleanupReason.Changed);

                        byte delete = 1;
                        if (!SetFileInformationByHandle(handle, FileDispositionInfo, ref delete, sizeof(byte)))
                            throw MapError();
                        counts.Completed++;
                        counts.Bytes += item.Stamp.Length;
                    }
                    catch (CleanupPathException ex) { counts.Record(ex); }
                }
            }
            catch (CleanupPathException ex)
            {
                foreach (var _ in batch) counts.Record(ex);
            }
        }
        return counts;
    }

    internal static bool IsWithin(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(@"..\", StringComparison.Ordinal);
    }

    private static bool IsEligible(string path, BasicInformation basic, DateTime cutoff) =>
        basic.Created < cutoff.ToFileTimeUtc() && basic.Modified < cutoff.ToFileTimeUtc() &&
        !DiagnosticExtensions.Contains(Path.GetExtension(path));

    private static CleanupFileStamp ReadStamp(SafeFileHandle handle, BasicInformation basic)
    {
        var id = Read<FileIdentity>(handle, FileIdInfo);
        var standard = Read<StandardInformation>(handle, FileStandardInfo);
        // Hard links may refer to a file outside the selected root, and cannot be estimated as reclaimed.
        if (standard.LinkCount != 1) throw new CleanupPathException(CleanupReason.Unsafe);
        return new(id.Volume, id.Low, id.High, basic.Created, basic.Modified, basic.Changed, standard.Length);
    }

    /// <summary>The stamp of an ordinary, single-linked local file, read without touching its content.</summary>
    internal static CleanupFileStamp Stamp(string path)
    {
        using var handle = Open(path, ReadAttributes, FileShare.ReadWrite | FileShare.Delete);
        return ReadStamp(handle, Read<BasicInformation>(handle, FileBasicInfo));
    }

    /// <summary>
    /// Keeps an unchanged file from being written while the handle is open, and from being renamed or deleted
    /// unless <paramref name="share"/> allows it.
    /// </summary>
    internal static SafeFileHandle Hold(CleanupFile item, FileShare share = FileShare.Read)
    {
        var handle = Open(item.Path, ReadAttributes | GenericRead, share);
        try
        {
            if (ReadStamp(handle, Read<BasicInformation>(handle, FileBasicInfo)) != item.Stamp)
                throw new CleanupPathException(CleanupReason.Changed);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal static LockedDirectories LockPath(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var volume = Path.GetPathRoot(path);
        if (volume is not { Length: 3 } || volume[1] != ':' || new DriveInfo(volume).DriveType != DriveType.Fixed)
            throw new CleanupPathException(CleanupReason.Unsafe);

        var locks = new LockedDirectories();
        try
        {
            string current = volume;
            // Keep each ancestor open without delete or write sharing until the operation completes.
            locks.Add(GuardDirectory(current));
            foreach (var segment in path[volume.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                locks.Add(GuardDirectory(current));
            }
            return locks;
        }
        catch
        {
            locks.Dispose();
            throw;
        }
    }

    private static SafeFileHandle GuardDirectory(string path)
    {
        // Windows ignores the share mode of handles opened only for attributes, so also ask to list the directory.
        var handle = Open(path, ReadAttributes | ListDirectory, FileShare.Read);
        try
        {
            var attributes = Read<BasicInformation>(handle, FileBasicInfo).Attributes;
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new CleanupPathException(CleanupReason.Unsafe);
            // Reject DOS aliases (e.g. SUBST) even on a fixed drive.
            var finalPath = new char[path.Length + 16];
            var length = GetFinalPathNameByHandle(handle, finalPath, (uint)finalPath.Length, 0);
            if (length == 0) throw MapError();
            if (length >= finalPath.Length || !string.Equals(new string(finalPath, 0, (int)length),
                    @"\\?\" + path, StringComparison.OrdinalIgnoreCase))
                throw new CleanupPathException(CleanupReason.Unsafe);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static SafeFileHandle Open(string path, uint access, FileShare share)
    {
        var handle = CreateFileW(@"\\?\" + path, access, share, IntPtr.Zero, OpenExisting,
            BackupSemantics | NoFollow, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        var error = MapError();
        handle.Dispose();
        throw error;
    }

    private static unsafe T Read<T>(SafeFileHandle handle, int informationClass) where T : unmanaged
    {
        T value;
        if (!GetFileInformationByHandleEx(handle, informationClass, &value, (uint)sizeof(T)))
            throw MapError();
        return value;
    }

    private static CleanupPathException MapError() => new(Marshal.GetLastPInvokeError() switch
    {
        2 or 3 => CleanupReason.Missing,
        5 or 65 or 1314 => CleanupReason.Inaccessible,
        32 or 33 or 303 => CleanupReason.Locked,
        87 or 123 or 1920 or 4390 or 4392 => CleanupReason.Unsafe,
        _ => CleanupReason.Unexpected
    });

    internal sealed class LockedDirectories : List<SafeFileHandle>, IDisposable
    {
        public void Dispose()
        {
            for (int i = Count - 1; i >= 0; i--) this[i].Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInformation
    {
        public long Created, Accessed, Modified, Changed;
        public FileAttributes Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StandardInformation
    {
        public long AllocationSize, Length;
        public uint LinkCount;
        public byte DeletePending, Directory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdentity
    {
        public ulong Volume, Low, High;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, [Out] char[] path, uint capacity, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass,
        void* buffer, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass,
        ref byte value, uint size);
}
