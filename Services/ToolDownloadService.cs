using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using TweakHub.Localization;
using TweakHub.Models;
using TweakHub.Views.Dialogs;

namespace TweakHub.Services
{
    public sealed record ToolProgress(string ToolName, int Percentage, string Message, bool IsCompleted = false, bool Success = false);
    internal sealed class WingetWaitException(string resourceKey) : Exception(L.Get("Tools:" + resourceKey))
    {
        internal string ResourceKey { get; } = resourceKey;
    }
    internal sealed class WingetInventory
    {
        private readonly Dictionary<string, HashSet<string>> _bySource = new(StringComparer.OrdinalIgnoreCase);
        internal HashSet<string> Ids { get; } = new(StringComparer.OrdinalIgnoreCase);

        internal void Add(string id, string? source)
        {
            Ids.Add(id);
            if (string.IsNullOrEmpty(source)) return;
            if (!_bySource.TryGetValue(source, out var ids))
                _bySource.Add(source, ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            ids.Add(id);
        }

        public bool Contains(string id, string? source = null) =>
            source is null ? Ids.Contains(id) : _bySource.TryGetValue(source, out var ids) && ids.Contains(id);
    }

    public class ToolDownloadService
    {
        public static ToolDownloadService Instance { get; } = new();

        private ToolDownloadService() { }

        public Task<bool> InstallWithWinget(ExternalTool tool, IProgress<ToolProgress>? progress = null, string? source = null) =>
            !SafeWingetId.IsMatch(tool.WingetId) || source is not (null or WingetCatalog.Source)
                ? Task.FromResult(false)
                : RunWinget(tool, $"install --id \"{tool.WingetId}\" --exact --accept-source-agreements --accept-package-agreements"
                    + (source is null ? string.Empty : $" --source {WingetCatalog.Source}"), "installation", progress);

        public Task<bool> UninstallWithWinget(ExternalTool tool, IProgress<ToolProgress>? progress = null) =>
            !SafeWingetId.IsMatch(tool.WingetId) ? Task.FromResult(false) : RunWinget(
                tool,
                $"uninstall --id \"{tool.WingetId}\" --exact --accept-source-agreements",
                "uninstall",
                progress);

        public Task<bool> UpgradeWithWinget(ExternalTool tool, IProgress<ToolProgress> progress) =>
            !SafeWingetId.IsMatch(tool.WingetId) ? Task.FromResult(false) :
                RunWinget(tool, $"upgrade --id \"{tool.WingetId}\" --exact --accept-source-agreements --accept-package-agreements", "upgrade", progress);

        public Task<bool> UpgradeAllAsync(IProgress<ToolProgress> progress) =>
            RunWinget(new ExternalTool { Name = "WinGet" }, "upgrade --all --accept-source-agreements --accept-package-agreements", "upgrade", progress);

        public static async Task<string> PreviewUpgradesAsync()
        {
            using var process = Process.Start(new ProcessStartInfo(SystemTools.Winget, "upgrade --accept-source-agreements --disable-interactivity")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8
            }) ?? throw new InvalidOperationException(L.Get("Devices:DriverInventoryUnavailable"));
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { if (!process.HasExited) process.Kill(true); throw; }
            var listing = (await output).Trim();
            if (process.ExitCode != 0) throw new InvalidOperationException($"{listing}\n{await error}".Trim());
            return listing;
        }

        /// <summary>
        /// Winget package ids installed on this PC, or null when winget cannot answer. `winget export` maps what is
        /// installed (including apps installed by hand) to catalog ids in one call, instead of one `winget list` per tool.
        /// </summary>
        public async Task<HashSet<string>?> GetInstalledWingetIdsAsync() =>
            (await GetInstalledWingetInventoryAsync())?.Ids;

        internal async Task<WingetInventory?> GetInstalledWingetInventoryAsync(bool acceptSourceAgreements = true)
        {
            var file = Path.Combine(AppDataPath.TemporaryDirectory, $"tweakhub-winget-{Guid.NewGuid():N}.json");
            try
            {
                Directory.CreateDirectory(AppDataPath.TemporaryDirectory);
                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = SystemTools.Winget,
                    Arguments = $"export -o \"{file}\" --disable-interactivity"
                        + (acceptSourceAgreements ? " --accept-source-agreements" : string.Empty),
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                });
                if (process is null) return null;
                process.OutputDataReceived += (_, _) => { };
                process.ErrorDataReceived += (_, _) => { };
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                try { await process.WaitForExitAsync(timeout.Token); }
                catch (OperationCanceledException)
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                    return null;
                }
                return process.ExitCode == 0 && File.Exists(file) ? ParseInventory(await File.ReadAllTextAsync(file)) : null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"winget export failed: {ex.Message}");
                return null;
            }
            finally
            {
                try { File.Delete(file); } catch (IOException) { }
            }
        }

        internal static HashSet<string> ParseExport(string json) => ParseInventory(json).Ids;

        internal static WingetInventory ParseInventory(string json)
        {
            var inventory = new WingetInventory();
            using var document = JsonDocument.Parse(json);
            var sources = document.RootElement.GetProperty("Sources");
            foreach (var source in sources.EnumerateArray())
            {
                if (!source.TryGetProperty("Packages", out var packages)) continue;
                var name = source.TryGetProperty("SourceDetails", out var details) &&
                           details.ValueKind == JsonValueKind.Object &&
                           details.TryGetProperty("Name", out var nameElement) &&
                           nameElement.ValueKind == JsonValueKind.String ? nameElement.GetString() : null;
                foreach (var package in packages.EnumerateArray())
                    if (package.TryGetProperty("PackageIdentifier", out var id) && id.GetString() is { Length: > 0 } value)
                        inventory.Add(value, name);
            }
            return inventory;
        }

        public async Task<bool> DownloadOrOpenTool(ExternalTool tool, IProgress<ToolProgress>? progress = null)
        {
            if (!string.IsNullOrWhiteSpace(tool.PowerShellCommand))
            {
                var preview = tool.PowerShellCommand.Length > 1200 ? tool.PowerShellCommand[..1200] + "…" : tool.PowerShellCommand;
                if (!await AppDialog.ConfirmAsync(Application.Current.MainWindow, L.Get("Tools:RunPowerShellTitle"),
                        L.Format("Tools:RunPowerShellMessage", preview), L.Get("Tools:Run"), L.Get("Tools:Cancel")))
                    return false;

                Report(progress, tool.Name, 0, L.Get("Tools:RunningPowerShell"));
                var result = await PowerShellService.Instance.ExecuteScriptAsync(
                    tool.PowerShellCommand, tool.RequiresAdministrator, TimeSpan.FromMinutes(15));
                var details = result.Success ? result.Output : result.Error;
                if (details.Length > 3000) details = details[^3000..];
                Complete(progress, tool.Name, result.Success, L.Get(result.Success ? "Tools:CommandCompleted" : "Tools:CommandFailed"));
                await AppDialog.ShowAsync(Application.Current.MainWindow,
                    L.Get(result.Success ? "Tools:CommandCompletedTitle" : "Tools:CommandFailedTitle"),
                    L.Format("Tools:CommandFinishedMessage", tool.Name, result.Duration.TotalSeconds, details).Trim());
                return result.Success;
            }

            if (!string.IsNullOrWhiteSpace(tool.WingetId))
                return await InstallWithWinget(tool, progress);

            if (Uri.TryCreate(tool.DownloadUrl, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                    return true;
                }
                catch (Exception ex)
                {
                    Complete(progress, tool.Name, false, ex.Message);
                }
            }

            return false;
        }

        private async Task<bool> RunWinget(ExternalTool tool, string arguments, string action, IProgress<ToolProgress>? progress)
        {
            var actionText = L.Get(action switch { "installation" => "Tools:ActionInstallation", "upgrade" => "Tools:UpdatePackage", _ => "Tools:ActionUninstall" });
            using var stop = new CancellationTokenSource();
            Views.ProgressWindow? window = null;
            try
            {
                return await WaitForWingetAsync(token =>
                {
                    if (Application.Current?.MainWindow is { IsVisible: true } owner && owner.Dispatcher.CheckAccess())
                    {
                        window = new Views.ProgressWindow(tool.Name);
                        window.EnableStopWaiting(stop.Cancel);
                        window.Show();
                    }
                    return RunWingetProcessAsync(tool, arguments, action, actionText, progress, token);
                }, TimeSpan.FromMinutes(15), stop.Token);
            }
            finally { if (window is { IsVisible: true }) window.Close(); }
        }

        private static readonly SemaphoreSlim WingetGate = new(1, 1);
        internal static bool IsWingetBusy => WingetGate.CurrentCount == 0;

        internal static async Task<bool> WaitForWingetAsync(Func<CancellationToken, Task<bool>> operation,
            TimeSpan timeout, CancellationToken stop)
        {
            if (!WingetGate.Wait(0)) throw new WingetWaitException("WingetStillRunning");
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop);
            wait.CancelAfter(timeout);
            var worker = RunAndReleaseAsync(wait.Token);
            try { return await worker.WaitAsync(wait.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (wait.IsCancellationRequested)
            {
                throw new WingetWaitException(IsWingetBusy ? "WingetStillRunning" : "WingetWaitStopped");
            }

            async Task<bool> RunAndReleaseAsync(CancellationToken token)
            {
                try { return await operation(token).ConfigureAwait(false); }
                catch (Exception ex) when (token.IsCancellationRequested)
                {
                    Debug.WriteLine(ex);
                    return false;
                }
                finally { WingetGate.Release(); }
            }
        }

        private async Task<bool> RunWingetProcessAsync(ExternalTool tool, string arguments, string action, string actionText,
            IProgress<ToolProgress>? progress, CancellationToken wait)
        {
            Report(progress, tool.Name, 0, L.Format("Tools:StartingAction", actionText));

            try
            {
                using var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = SystemTools.Winget,
                        Arguments = arguments,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    }
                };

                process.OutputDataReceived += (_, e) => { if (!wait.IsCancellationRequested) ReportWingetOutput(progress, tool.Name, e.Data); };
                process.ErrorDataReceived += (_, e) => { if (!wait.IsCancellationRequested) ReportWingetOutput(progress, tool.Name, e.Data); };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                await process.WaitForExitAsync().ConfigureAwait(false);

                var success = process.ExitCode == 0;
                if (!success && action == "uninstall" && process.ExitCode == WingetUserScopeWhileElevated)
                    success = await UninstallWithoutElevationAsync(tool).ConfigureAwait(false);
                if (!wait.IsCancellationRequested) Complete(
                    progress,
                    tool.Name,
                    success,
                    L.Format(success ? "Tools:ActionCompleted" : "Tools:ActionFailed", actionText, tool.Name));
                return success;
            }
            catch (Exception ex)
            {
                if (!wait.IsCancellationRequested) Complete(progress, tool.Name, false, ex.Message);
                return false;
            }
        }

        // winget refuses to remove a user-scope package (every portable one) from an elevated process, and TweakHub always is.
        private const int WingetUserScopeWhileElevated = -1978335107;
        private static readonly Regex SafeWingetId = new(@"\A[A-Za-z0-9][A-Za-z0-9._+-]*\z");

        /// <summary>Runs the same uninstall in a limited-rights scheduled task, then checks winget no longer lists the package.</summary>
        private async Task<bool> UninstallWithoutElevationAsync(ExternalTool tool)
        {
            if (!SafeWingetId.IsMatch(tool.WingetId)) return false;

            var script = $$"""
                $name = 'TweakHub-{{Guid.NewGuid():N}}'
                $action = New-ScheduledTaskAction -Execute '{{SystemTools.Winget}}' -Argument 'uninstall --id {{tool.WingetId}} --exact --accept-source-agreements --disable-interactivity'
                $principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Limited
                try {
                    Register-ScheduledTask -TaskName $name -Action $action -Principal $principal -Force | Out-Null
                    Start-ScheduledTask -TaskName $name
                    do { Start-Sleep -Seconds 2 } while ((Get-ScheduledTask -TaskName $name).State -in @('Running', 'Queued'))
                } finally {
                    Unregister-ScheduledTask -TaskName $name -Confirm:$false -ErrorAction SilentlyContinue
                }
                """;
            var result = await PowerShellService.Instance.ExecuteScriptAsync(script, false);
            if (!result.Success) return false;
            var installed = await GetInstalledWingetIdsAsync();
            return installed is not null && !installed.Contains(tool.WingetId);
        }

        private static void ReportWingetOutput(IProgress<ToolProgress>? progress, string toolName, string? data)
        {
            if (string.IsNullOrWhiteSpace(data)) return;
            var percentage = TryParsePercent(data);
            Report(progress, toolName, percentage < 0 ? 0 : percentage, data);
        }

        internal static int TryParsePercent(string data)
        {
            var match = Regex.Match(data, @"(\d+)%");
            return match.Success && int.TryParse(match.Groups[1].Value, out var value) ? Math.Clamp(value, 0, 100) : -1;
        }

        private static void Report(IProgress<ToolProgress>? progress, string toolName, int percentage, string message) =>
            progress?.Report(new(toolName, percentage, message));

        private static void Complete(IProgress<ToolProgress>? progress, string toolName, bool success, string message) =>
            progress?.Report(new(toolName, success ? 100 : 0, message, IsCompleted: true, Success: success));
    }
}
