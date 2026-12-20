using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using TweakHub.Models;

namespace TweakHub.Services;

internal static class SecurityToolInstaller
{
    internal const string TorlinkUrl = "https://github.com/baairon/torlink";
    internal const string WiretapUrl = "https://github.com/aixisstudio/Wiretap";
    private static readonly Guid WiretapUninstallId = new("2381ebaf-6a15-566f-9673-f44119ead6af");
    internal const string TorlinkPackage = "torlnk@1.12.1";
    internal const string NodePackage = "OpenJS.NodeJS.LTS";
    internal static readonly GitHubToolDownloadService.ReleaseSource WiretapRelease = new(
        "aixisstudio/Wiretap", "Wiretap-Setup-windows.exe", "v1.10.1",
        "sha256:8849db8d6c37f40fa8f68a10a931f854cfbdcdef5a5109d8f725b7ef6038823f");

    private static string TorlinkDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TweakHub", "Tools", TorlinkPackage);
    private static string TorlinkEntry => Path.Combine(TorlinkDirectory, "node_modules", "torlnk", "dist", "cli.cjs");
    private static string TorlinkMarker => Path.Combine(TorlinkDirectory, "installed");

    internal static bool IsTorlink(ExternalTool tool) => !tool.IsCustom && tool.DownloadUrl == TorlinkUrl;
    internal static bool IsWiretap(ExternalTool tool) => !tool.IsCustom && tool.DownloadUrl == WiretapUrl &&
        RuntimeInformation.OSArchitecture == Architecture.X64;

    internal static bool CanRunInstallers
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    internal static string? FindNode()
    {
        var directories = new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs") }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        foreach (var directory in directories)
        {
            var path = directory.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) continue;
            var node = Path.Combine(path, "node.exe");
            if (File.Exists(node) && File.Exists(Path.Combine(path, "node_modules", "npm", "bin", "npm-cli.js")) &&
                Version.TryParse(FileVersionInfo.GetVersionInfo(node).FileVersion, out var version) && version.Major >= 22)
                return node;
        }
        return null;
    }

    internal static bool TorlinkInstalled => File.Exists(TorlinkMarker) && File.Exists(TorlinkEntry) && FindNode() is not null;

    internal static async Task<bool> InstallTorlinkAsync(string node)
    {
        RequireStandardUser();
        Directory.CreateDirectory(TorlinkDirectory);
        File.Delete(TorlinkMarker);
        var npm = Path.Combine(Path.GetDirectoryName(node)!, "node_modules", "npm", "bin", "npm-cli.js");
        var start = new ProcessStartInfo(node) { WorkingDirectory = TorlinkDirectory, CreateNoWindow = true };
        start.Environment["PATH"] = Path.GetDirectoryName(node) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        foreach (var argument in new[] { npm, "install", "--prefix", TorlinkDirectory, "--no-audit", "--no-fund",
                     "--registry=https://registry.npmjs.org/", "--save-exact", TorlinkPackage })
            start.ArgumentList.Add(argument);
        if (await RunInstallerAsync(start) != 0 || !File.Exists(TorlinkEntry)) return false;
        await File.WriteAllTextAsync(TorlinkMarker, TorlinkPackage);
        return true;
    }

    internal static bool OpenTorlink(string node)
    {
        RequireStandardUser();
        var start = new ProcessStartInfo(node) { UseShellExecute = true, WorkingDirectory = TorlinkDirectory };
        start.ArgumentList.Add(TorlinkEntry);
        return Open(start);
    }

    internal static string? FindWiretap(IEnumerable<InstalledToolInventory.Entry> entries)
    {
        var matches = entries.Where(entry => Guid.TryParse(entry.Id, out var id) && id == WiretapUninstallId)
            .SelectMany(entry => new[]
            {
                entry.Location is { } location && InstalledToolInventory.IsLocalPath(location)
                    ? Path.Combine(location, "Wiretap.exe") : null,
                // The official per-user installer provides DisplayIcon and leaves InstallLocation empty.
                entry.DisplayIcon is { } icon && icon.EndsWith(",0", StringComparison.Ordinal)
                    ? icon[..^2].Trim().Trim('"') : null
            })
            .OfType<string>().Where(InstalledToolInventory.IsLocalPath)
            .Where(path => Path.GetFileName(path).Equals("Wiretap.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    internal static Task<int> InstallWiretapAsync(string path)
    {
        RequireStandardUser();
        return RunInstallerAsync(new(path) { UseShellExecute = true });
    }

    internal static bool OpenWiretap(string path)
    {
        RequireStandardUser();
        return Open(new(path) { UseShellExecute = true });
    }

    private static void RequireStandardUser()
    {
        if (!CanRunInstallers) throw new InvalidOperationException("Security tools require a non-elevated session.");
    }

    private static bool Open(ProcessStartInfo start)
    {
        using var process = Process.Start(start);
        return process is not null;
    }

    private static async Task<int> RunInstallerAsync(ProcessStartInfo start)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException();
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    internal static bool IsUserCancellation(Win32Exception error) => error.NativeErrorCode == 1223;

    internal static async Task<bool> ConfirmInstallationAsync(Func<bool, Task<bool>> confirm) =>
        await confirm(false) && await confirm(true);

    internal sealed record InstallSteps(
        Func<Task<string?>> FindInstalled,
        Func<bool, Task<bool>> Confirm,
        Func<Task<string?>> Acquire,
        Func<string, Task<string?>> Install,
        Action<string> UpdateInventory,
        Func<string, bool> Open,
        string AcquisitionError,
        Func<string?, Task> ReportCompletion);

    internal sealed class InstallFlow
    {
        private int _inProgress;

        internal async Task RunAsync(InstallSteps steps)
        {
            if (Interlocked.CompareExchange(ref _inProgress, 1, 0) != 0) return;
            var phase = "ManagedInstallFailed";
            try
            {
                var target = await steps.FindInstalled();
                if (target is null)
                {
                    if (!await ConfirmInstallationAsync(steps.Confirm)) return;
                    phase = steps.AcquisitionError;
                    var package = await steps.Acquire() ?? throw new InvalidOperationException();
                    phase = "ManagedInstallFailed";
                    target = await steps.Install(package) ?? throw new InvalidOperationException();
                }

                steps.UpdateInventory(target);
                phase = "ManagedOpenFailed";
                if (!steps.Open(target)) throw new InvalidOperationException();
                await steps.ReportCompletion(null);
            }
            catch (WingetWaitException ex)
            {
                await steps.ReportCompletion(ex.ResourceKey);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or
                UnauthorizedAccessException or Win32Exception or HttpRequestException or JsonException or
                OperationCanceledException or COMException)
            {
                var key = phase != "ManagedOpenFailed" && ex is Win32Exception error && IsUserCancellation(error)
                    ? "ManagedUacCancelled" : phase;
                await steps.ReportCompletion(key);
            }
            finally { Interlocked.Exchange(ref _inProgress, 0); }
        }
    }
}
