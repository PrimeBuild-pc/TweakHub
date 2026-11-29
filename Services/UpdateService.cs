using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Windows;
using TweakHub.Localization;
using TweakHub.Views;
using TweakHub.Views.Dialogs;

namespace TweakHub.Services;

public sealed class UpdateService
{
    private const string ReleasesApi = "https://api.github.com/repos/PrimeBuild-pc/TweakHub/releases?per_page=20";
    public static string CurrentVersion { get; } =
        typeof(UpdateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(UpdateService).Assembly.GetName().Version?.ToString(3)
        ?? "0.0.0";
    private static readonly HttpClient HttpClient = CreateClient();
    public static UpdateService Instance { get; } = new();

    private UpdateService() { }

    public async Task CheckAndPromptAsync(Window owner, bool showNoUpdate, CancellationToken cancellationToken = default)
    {
        if (StoreDistribution.IsStoreBuild)
        {
            if (showNoUpdate)
                Process.Start(new ProcessStartInfo("ms-windows-store://pdp/?productid=9P5R2R5TRKL3") { UseShellExecute = true });
            return;
        }

        var accepted = false;
        ProgressWindow? progressWindow = null;
        try
        {
            var update = await FindUpdateAsync(cancellationToken);
            if (update == null)
            {
                if (showNoUpdate) await AppDialog.ShowAsync(owner, L.Get("UI:CheckForUpdates"), L.Get("UI:LatestVersion"));
                return;
            }

            accepted = await AppDialog.ConfirmAsync(owner, L.Get("UI:UpdateAvailable"),
                L.Format("UI:UpdateAvailableMessage", update.Version, CurrentVersion),
                L.Get("UI:Update"), L.Get("UI:Later"));
            if (!accepted) return;

            var package = AppDataPath.IsPortable
                ? update.Assets.FirstOrDefault(asset => asset.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    && asset.Name.Contains("portable", StringComparison.OrdinalIgnoreCase))
                : update.Assets.FirstOrDefault(asset => asset.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    && asset.Name.Contains("Setup", StringComparison.OrdinalIgnoreCase));
            var checksum = package == null ? null : update.Assets.FirstOrDefault(asset =>
                asset.Name.Equals(package.Name + ".sha256", StringComparison.OrdinalIgnoreCase));
            if (package == null || checksum == null)
                throw new InvalidOperationException(L.Get("UI:VerifiedPackageMissing"));

            progressWindow = new ProgressWindow(L.Get("UI:UpdatingTweakHub")) { Owner = owner };
            progressWindow.UpdateStatus(L.Get("UI:DownloadingVerifiedUpdate"));
            progressWindow.Show();
            var progress = new Progress<double>(progressWindow.UpdateProgress);
            // Held open (read sharing only) until the installer runs: nobody can replace the verified file in between.
            await using var verified = await DownloadAndVerifyAsync(HttpClient, package, checksum, progress,
                cancellationToken, AppDataPath.GetTemporaryDirectory());
            var packagePath = verified.Name;
            progressWindow.Close();
            progressWindow = null;

            if (AppDataPath.IsPortable)
                LaunchPortableUpdate(packagePath);
            else
                Process.Start(new ProcessStartInfo(packagePath)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    Arguments = "/SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS"
                });
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            progressWindow?.Close();
            if (showNoUpdate || accepted)
                await AppDialog.ShowAsync(owner, L.Get("UI:UpdateFailed"), L.Format("UI:UpdateFailedMessage", ex.Message));
        }
    }

    private static async Task<AvailableUpdate?> FindUpdateAsync(CancellationToken cancellationToken)
    {
        var json = await HttpClient.GetStringAsync(ReleasesApi, cancellationToken);
        var releases = JsonSerializer.Deserialize<List<GitHubRelease>>(json) ?? [];
        var betaChannel = CurrentVersion.Contains('-');
        var release = releases.FirstOrDefault(item => !item.Draft && (betaChannel || !item.Prerelease)
            && IsNewerVersion(CurrentVersion, item.TagName.TrimStart('v')));
        return release == null ? null : new AvailableUpdate(release.TagName.TrimStart('v'), release.Assets);
    }

    internal static async Task<FileStream> DownloadAndVerifyAsync(HttpClient client,
        GitHubAsset package, GitHubAsset checksum, IProgress<double> progress, CancellationToken cancellationToken,
        string? downloadDirectory = null)
    {
        ValidateGitHubAsset(package);
        ValidateGitHubAsset(checksum);
        var checksumText = await client.GetStringAsync(checksum.DownloadUrl, cancellationToken);
        var expectedHash = Regex.Match(checksumText, "[A-Fa-f0-9]{64}").Value;
        if (expectedHash.Length != 64) throw new InvalidDataException(L.Get("UI:ChecksumMissing"));

        var path = Path.Combine(downloadDirectory ?? Path.GetTempPath(), $"TweakHub-{Guid.NewGuid():N}{Path.GetExtension(package.Name)}");
        FileStream? verified = null;
        try
        {
            using var response = await client.GetAsync(package.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            var total = package.Size > 0 ? package.Size : response.Content.Headers.ContentLength ?? 0;
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            var buffer = new byte[81920];
            long downloaded = 0;
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    downloaded += read;
                    if (total > 0) progress.Report(downloaded * 100d / total);
                }
            }
            if (package.Size > 0 && downloaded != package.Size) throw new InvalidDataException(L.Get("UI:DownloadIncomplete"));

            // Reopen after the exclusive writer has closed. Only the bytes in this read handle are verified.
            verified = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
            var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(verified, cancellationToken));
            if (!actualHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(L.Get("UI:ChecksumMismatch"));
            verified.Position = 0;
            progress.Report(100);
            return verified;
        }
        catch
        {
            if (verified is not null) await verified.DisposeAsync();
            try { File.Delete(path); } catch { }
            throw;
        }
    }

    private static void LaunchPortableUpdate(string zipPath)
    {
        var root = Path.Combine(Path.GetTempPath(), $"TweakHub-update-{Guid.NewGuid():N}");
        var payload = Path.Combine(root, "payload");
        Directory.CreateDirectory(payload);
        ZipFile.ExtractToDirectory(zipPath, payload);
        var executable = Directory.GetFiles(payload, "TweakHub.exe", SearchOption.AllDirectories).SingleOrDefault()
            ?? throw new InvalidDataException(L.Get("UI:PortableExecutableMissing"));
        var source = Path.GetDirectoryName(executable)!;
        var target = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var scriptPath = Path.Combine(root, "update.ps1");
        // BOM: Windows PowerShell reads BOM-less scripts as ANSI and would mangle non-ASCII install paths.
        File.WriteAllText(scriptPath, CreatePortableUpdateScript(source, target, root, zipPath, Environment.ProcessId), new System.Text.UTF8Encoding(true));
        Process.Start(new ProcessStartInfo(SystemTools.PowerShell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath }
        });
    }

    internal static string CreatePortableUpdateScript(string source, string target, string root, string zipPath, int processId)
    {
        static string Quote(string value) => PowerShellService.Literal(value);
        // Encoded so the paths need no second level of quoting inside the -ArgumentList string.
        var cleanup = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(
            $"Start-Sleep 2; Remove-Item -LiteralPath {Quote(root)} -Recurse -Force; Remove-Item -LiteralPath {Quote(zipPath)} -Force"));
        return $$"""
            $ErrorActionPreference = 'Stop'
            Wait-Process -Id {{processId}} -ErrorAction SilentlyContinue
            {{PortableApplyScript}}
            try {
                Update-PortableFiles {{Quote(source)}} {{Quote(target)}}
            } catch {
                Add-Type -AssemblyName PresentationFramework
                [System.Windows.MessageBox]::Show($_.Exception.Message, {{Quote(L.Get("UI:UpdateFailed"))}}) | Out-Null
                exit 1
            }
            Start-Process -FilePath {{Quote(Path.Combine(target, "TweakHub.exe"))}}
            Start-Process powershell.exe -WindowStyle Hidden -ArgumentList '-NoProfile','-EncodedCommand','{{cleanup}}'
            """;
    }

    internal const string PortableApplyScript = """
        function Update-PortableFiles($source, $target) {
            $work = Join-Path $target ('.tweakhub-update-' + [Guid]::NewGuid().ToString('N'))
            $stage = Join-Path $work 'new'
            $backup = Join-Path $work 'old'
            $changes = [Collections.Generic.List[object]]::new()
            $created = [Collections.Generic.List[string]]::new()
            $keepBackup = $false
            try {
                [IO.Directory]::CreateDirectory($stage) | Out-Null
                Get-ChildItem -LiteralPath $source -Force | Where-Object Name -ne 'Data' |
                    Copy-Item -Destination $stage -Recurse -Force
                foreach ($entry in (Get-ChildItem -LiteralPath $stage -Recurse -Force | Sort-Object FullName)) {
                    $relative = $entry.FullName.Substring($stage.Length + 1)
                    $live = Join-Path $target $relative
                    if (Test-Path -LiteralPath $live) {
                        if ((Get-Item -LiteralPath $live -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                            throw "Cannot replace a reparse point: $live"
                        }
                    }
                    if ($entry.PSIsContainer) {
                        if (-not [IO.Directory]::Exists($live)) {
                            [IO.Directory]::CreateDirectory($live) | Out-Null
                            $created.Add($live)
                        }
                        continue
                    }
                    $saved = Join-Path $backup $relative
                    $change = @{ Live = $live; Saved = $saved; BackedUp = $false; Replaced = $false }
                    $changes.Add($change)
                    if ([IO.File]::Exists($live)) {
                        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($saved)) | Out-Null
                        [IO.File]::Move($live, $saved)
                        $change.BackedUp = $true
                    }
                    [IO.File]::Move($entry.FullName, $live)
                    $change.Replaced = $true
                }
            } catch {
                $failure = $_
                for ($i = $changes.Count - 1; $i -ge 0; $i--) {
                    $change = $changes[$i]
                    try {
                        if ($change.Replaced) { [IO.File]::Delete($change.Live) }
                        if ($change.BackedUp) { [IO.File]::Move($change.Saved, $change.Live) }
                    } catch { $keepBackup = $true }
                }
                for ($i = $created.Count - 1; $i -ge 0; $i--) {
                    try { [IO.Directory]::Delete($created[$i]) } catch { }
                }
                if ($keepBackup) { throw "$failure ($work)" }
                throw $failure
            } finally {
                if (-not $keepBackup) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
            }
        }
        """;

    private static void ValidateGitHubAsset(GitHubAsset asset)
    {
        if (!Uri.TryCreate(asset.DownloadUrl, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(L.Get("UI:UntrustedDownloadUrl"));
    }

    public static bool IsNewerVersion(string current, string latest)
    {
        var currentParts = current.TrimStart('v').Split('-', 2);
        var latestParts = latest.TrimStart('v').Split('-', 2);
        if (!Version.TryParse(currentParts[0], out var currentVersion)
            || !Version.TryParse(latestParts[0], out var latestVersion)) return false;

        var comparison = latestVersion.CompareTo(currentVersion);
        if (comparison != 0) return comparison > 0;
        if (currentParts.Length != latestParts.Length) return currentParts.Length == 2;
        if (currentParts.Length == 1) return false;
        return ComparePrerelease(currentParts[1], latestParts[1]) < 0;
    }

    private static int ComparePrerelease(string left, string right)
    {
        var leftParts = Regex.Matches(left, "[A-Za-z]+|[0-9]+").Select(match => match.Value).ToArray();
        var rightParts = Regex.Matches(right, "[A-Za-z]+|[0-9]+").Select(match => match.Value).ToArray();
        for (var index = 0; index < Math.Max(leftParts.Length, rightParts.Length); index++)
        {
            if (index >= leftParts.Length) return -1;
            if (index >= rightParts.Length) return 1;
            var leftNumber = int.TryParse(leftParts[index], out var l);
            var rightNumber = int.TryParse(rightParts[index], out var r);
            var comparison = leftNumber && rightNumber ? l.CompareTo(r)
                : leftNumber ? -1
                : rightNumber ? 1
                : string.Compare(leftParts[index], rightParts[index], StringComparison.OrdinalIgnoreCase);
            if (comparison != 0) return comparison;
        }
        return 0;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"TweakHub/{CurrentVersion}");
        return client;
    }

    private sealed record AvailableUpdate(string Version, List<GitHubAsset> Assets);

    private sealed class GitHubRelease
    {
        [JsonPropertyName("tag_name")] public string TagName { get; set; } = string.Empty;
        [JsonPropertyName("draft")] public bool Draft { get; set; }
        [JsonPropertyName("prerelease")] public bool Prerelease { get; set; }
        [JsonPropertyName("assets")] public List<GitHubAsset> Assets { get; set; } = [];
    }

    internal sealed class GitHubAsset
    {
        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
        [JsonPropertyName("browser_download_url")] public string DownloadUrl { get; set; } = string.Empty;
        [JsonPropertyName("size")] public long Size { get; set; }
    }
}
