using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text;

namespace TweakHub.Services;

/// <summary>
/// Moves one file to the Recycle Bin, or does nothing. The progress sink refuses a deletion that Windows does not
/// announce as recycling, but a file over the bin's quota is announced the same way, so the room is checked first.
/// </summary>
internal static class RecycleBin
{
    // Silent, no confirmation, allow undo, no error UI, recycle on delete, stop at the first error. 0x4000 makes
    // Windows ask before deleting for good, in case its limit differs from the one Fits reads (a policy, for one).
    private const uint Flags = 0x4 | 0x10 | 0x40 | 0x400 | 0x4000 | 0x80000 | 0x100000;

    /// <summary>
    /// Whether the bin of the file's volume is on and has room left. Without room Windows deletes for good: the file
    /// itself when it is over the quota, or else the oldest items already in the bin.
    /// </summary>
    internal static bool Fits(string path, long length)
    {
        var mount = new StringBuilder(260);
        var volume = new StringBuilder(64);
        if (!GetVolumePathName(path, mount, mount.Capacity)
            || !GetVolumeNameForVolumeMountPoint(mount.ToString(), volume, volume.Capacity)) return false;
        var guid = volume.ToString();
        var start = guid.IndexOf('{');
        if (start < 0) return false;
        using var key = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + guid[start..(guid.IndexOf('}') + 1)]);
        if (key?.GetValue("NukeOnDelete") is 1) return false;
        // Without a stored quota, stay below the smallest one Windows picks by default (5% of the drive).
        var capacity = key?.GetValue("MaxCapacity") is int megabytes
            ? megabytes * 1048576L : new System.IO.DriveInfo(mount.ToString()).TotalSize / 20;
        // Asked for every file, so a batch stops at the quota.
        var bin = new QueryInfo { Size = Marshal.SizeOf<QueryInfo>() };
        return HasRoom(length, capacity, SHQueryRecycleBin(mount.ToString(), ref bin) == 0 ? bin.Held : null);
    }

    /// <summary>Unknown contents count as no room.</summary>
    internal static bool HasRoom(long length, long capacity, long? held) => held is { } used && length < capacity - used;

    // SHQUERYRBINFO with the 8-byte alignment of 64-bit Windows.
    [StructLayout(LayoutKind.Sequential)]
    private struct QueryInfo { public int Size; public long Held; public long Items; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHQueryRecycleBinW")]
    private static extern int SHQueryRecycleBin(string root, ref QueryInfo info);

    internal static bool Send(string path, Func<bool>? stillSame = null)
    {
        var file = new System.IO.FileInfo(path);
        if (!file.Exists || !Fits(path, file.Length)) return false;
        var sent = false;
        // The shell's file operations need a single-threaded apartment.
        var thread = new Thread(() =>
        {
            object? operation = null;
            try
            {
                operation = Activator.CreateInstance(Type.GetTypeFromCLSID(new("3ad05575-8857-4850-9277-11b85bdb8e09"))!);
                var files = (IFileOperation)operation!;
                var id = typeof(IShellItem).GUID;
                SHCreateItemFromParsingName(path, IntPtr.Zero, ref id, out var item);
                var sink = new Sink(stillSame);
                files.SetOperationFlags(Flags);
                files.DeleteItem(item, sink);
                files.PerformOperations();
                sent = sink.Recycled;
                Marshal.ReleaseComObject(item);
            }
            catch (COMException) { }
            catch (System.IO.IOException) { }
            finally
            {
                if (operation is not null) Marshal.ReleaseComObject(operation);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return sent;
    }

    private sealed class Sink(Func<bool>? stillSame) : IFileOperationProgressSink
    {
        private const uint RecycleIfPossible = 0x80;
        public bool Recycled { get; private set; }

        public int PreDeleteItem(uint flags, IShellItem item) =>
            (flags & RecycleIfPossible) != 0 && stillSame?.Invoke() != false ? 0 : unchecked((int)0x80004004); // E_ABORT

        public int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? inRecycleBin)
        {
            Recycled = result >= 0 && inRecycleBin is not null;
            return 0;
        }

        public int StartOperations() => 0;
        public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint flags, IShellItem item, string name) => 0;
        public int PostRenameItem(uint flags, IShellItem item, string name, int result, IShellItem? created) => 0;
        public int PreMoveItem(uint flags, IShellItem item, IShellItem folder, string name) => 0;
        public int PostMoveItem(uint flags, IShellItem item, IShellItem folder, string name, int result, IShellItem? created) => 0;
        public int PreCopyItem(uint flags, IShellItem item, IShellItem folder, string name) => 0;
        public int PostCopyItem(uint flags, IShellItem item, IShellItem folder, string name, int result, IShellItem? created) => 0;
        public int PreNewItem(uint flags, IShellItem folder, string name) => 0;
        public int PostNewItem(uint flags, IShellItem folder, string name, string template, uint attributes, int result,
            IShellItem? created) => 0;
        public int UpdateProgress(uint total, uint done) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr context, ref Guid id, out IShellItem item);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", CharSet = CharSet.Unicode)]
    private static extern bool GetVolumePathName(string path, StringBuilder mount, int length);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", CharSet = CharSet.Unicode)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string mount, StringBuilder volume, int length);

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem { }

    // Only the slots up to PerformOperations are declared; the ones never called keep their place in the table.
    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise();
        void Unadvise();
        void SetOperationFlags(uint flags);
        void SetProgressMessage();
        void SetProgressDialog();
        void SetProperties();
        void SetOwnerWindow();
        void ApplyPropertiesToItem();
        void ApplyPropertiesToItems();
        void RenameItem();
        void RenameItems();
        void MoveItem();
        void MoveItems();
        void CopyItem();
        void CopyItems();
        void DeleteItem(IShellItem item, IFileOperationProgressSink sink);
        void DeleteItems();
        void NewItem();
        void PerformOperations();
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name,
            int result, IShellItem? created);
        [PreserveSig] int PreMoveItem(uint flags, IShellItem item, IShellItem folder,
            [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int PostMoveItem(uint flags, IShellItem item, IShellItem folder,
            [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
        [PreserveSig] int PreCopyItem(uint flags, IShellItem item, IShellItem folder,
            [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int PostCopyItem(uint flags, IShellItem item, IShellItem folder,
            [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
        [PreserveSig] int PreDeleteItem(uint flags, IShellItem item);
        [PreserveSig] int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? inRecycleBin);
        [PreserveSig] int PreNewItem(uint flags, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int PostNewItem(uint flags, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string template, uint attributes, int result, IShellItem? created);
        [PreserveSig] int UpdateProgress(uint total, uint done);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }
}
