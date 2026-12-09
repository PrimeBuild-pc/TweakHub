using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace TweakHub.Services;

public static class AppDataPath
{
    private static readonly Lazy<string> UndoScope = new(ReadUndoScope);
    internal const string UndoDirectoryName = "Undo";

    public static string RootPath { get; } = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
    public static string AppsPath { get; } = Path.Combine(RootPath, "Apps");
    public static string MachinePath { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TweakHub");
    public static bool IsPortable { get; } = File.Exists(Path.Combine(RootPath, "portable.flag"));
    public static string BasePath { get; } = IsPortable
        ? Path.Combine(RootPath, "Data")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TweakHub");

    internal static string TemporaryFilePrefix => IsPortable ? "TweakHub-" : "TweakHub-Installed-";

    internal static string TemporaryDirectory => IsPortable
        ? Path.GetTempPath()
        : Path.Combine(MachinePath, "Temp");

    internal static string GetTemporaryDirectory() => Directory.CreateDirectory(TemporaryDirectory).FullName;

    internal static string UndoPath => GetUndoPath(BasePath);

    internal static string GetUndoPath(string dataPath) => Path.Combine(dataPath, UndoDirectoryName, UndoScope.Value);

    internal static string ComputeUndoScope(Guid machineId, string userSid) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{machineId:D}:{userSid}")));

    private static string ReadUndoScope()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var cryptography = machine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
        using var identity = WindowsIdentity.GetCurrent();
        if (!Guid.TryParse(cryptography?.GetValue("MachineGuid") as string, out var machineId) || identity.User is null)
            throw new InvalidOperationException("Windows did not provide a machine or user identity for the backup directory.");
        return ComputeUndoScope(machineId, identity.User.Value);
    }

    public static void EnsureAppsDirectory() => Directory.CreateDirectory(AppsPath);
}
