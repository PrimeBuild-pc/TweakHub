using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using TweakHub.Models;

namespace TweakHub.Services;

internal sealed class GitHubToolDownloadService(HttpClient client, Func<string> getDownloadsDirectory)
{
    private const int MaxInstallerSize = 512 * 1024 * 1024;
    private const int MaxMetadataSize = 1024 * 1024;
    private static readonly Guid DownloadsFolderId = new("374DE290-123F-4565-9164-39C4925E467B");
    private static readonly ReleaseSource OpenMouse = new("OpenMouse-Project/Desktop", "OpenMouseDesktopSetup.exe");
    private static readonly ReleaseSource TestMemory = new("jlpetz/Test-Memory-R", null);
    private static readonly ReleaseSource Stuttometer = new("xdr0p/stuttometer", "stuttometer_gui.exe");
    private static readonly ReleaseSource MemtestVulkan = new("GpuZelenograd/memtest_vulkan", "memtest_vulkan-{tag}.exe");
    private static readonly ReleaseSource HpChargeLimit = new("kralonur/hp-charge-limit-rs", "hp-charge-limit-desktop-{tag}-x86_64-setup.exe");
    private static readonly ReleaseSource WinRust = new("HuhDept/WinRust", "WinRust.exe",
        RunConfirmationKey: "Tools:WinRustInstallDetails", Elevate: true);
    // Inno Setup installers: their own manifest asks for the rights they need.
    private static readonly ReleaseSource MfgSuperMotion = new("NODIX-TECH/MFG-SUPER-MOTION", "MFG-SUPER-MOTION-Setup-{tag}.exe",
        TagPattern: @"[0-9]+\.[0-9]+\.[0-9]+", RunConfirmationKey: "Tools:InstallerRunDetails");
    private static readonly ReleaseSource Rhi = new("RankFTW/RHI", "RHI-Setup.exe",
        TagPattern: @"RHI-[0-9]+(?:\.[0-9]+){2,3}", RunConfirmationKey: "Tools:InstallerRunDetails");

    internal static GitHubToolDownloadService Instance { get; } =
        new(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            MaxResponseContentBufferSize = MaxMetadataSize,
            Timeout = TimeSpan.FromMinutes(2)
        }, GetWindowsDownloadsDirectory);

    private const string VersionTag = @"v[0-9]+\.[0-9]+\.[0-9]+(?:[.-][a-zA-Z0-9_-]+)*";

    /// <param name="RunConfirmationKey">Set when TweakHub offers to start the installer after verifying it.</param>
    internal sealed record ReleaseSource(string Repository, string? InstallerName, string? Tag = null, string? Digest = null,
        string TagPattern = VersionTag, string? RunConfirmationKey = null, bool Elevate = false)
    {
        internal Uri LatestRelease => new($"https://github.com/{Repository}/releases/latest");
    }

    private sealed record Release(
        [property: JsonPropertyName("tag_name")] string? Tag,
        [property: JsonPropertyName("assets")] Asset[]? Assets);

    private sealed record Asset(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("state")] string? State,
        [property: JsonPropertyName("browser_download_url")] string? DownloadUrl,
        [property: JsonPropertyName("size")] long Size,
        [property: JsonPropertyName("digest")] string? Digest);

    internal static ReleaseSource? SourceFor(ExternalTool tool, Architecture? architecture = null)
    {
        if (tool.IsCustom || !string.IsNullOrWhiteSpace(tool.WingetId) ||
            !string.IsNullOrWhiteSpace(tool.PowerShellCommand) ||
            (architecture ?? RuntimeInformation.OSArchitecture) != Architecture.X64)
            return null;

        if (tool.DownloadUrl == OpenMouse.LatestRelease.AbsoluteUri) return OpenMouse;
        if (tool.DownloadUrl == TestMemory.LatestRelease.AbsoluteUri) return TestMemory;
        if (tool.DownloadUrl == Stuttometer.LatestRelease.AbsoluteUri) return Stuttometer;
        if (tool.DownloadUrl == MemtestVulkan.LatestRelease.AbsoluteUri) return MemtestVulkan;
        if (tool.DownloadUrl == HpChargeLimit.LatestRelease.AbsoluteUri) return HpChargeLimit;
        if (tool.DownloadUrl == WinRust.LatestRelease.AbsoluteUri) return WinRust;
        if (tool.DownloadUrl == MfgSuperMotion.LatestRelease.AbsoluteUri) return MfgSuperMotion;
        if (tool.DownloadUrl == Rhi.LatestRelease.AbsoluteUri) return Rhi;
        return null;
    }

    internal async Task<string> DownloadAsync(ReleaseSource source, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var token = timeout.Token;

        var releaseEndpoint = source.Tag is null ? "latest" : $"tags/{source.Tag}";
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{source.Repository}/releases/{releaseEndpoint}");
        request.Headers.UserAgent.ParseAdd("TweakHub");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var metadata = await client.SendAsync(request, token).ConfigureAwait(false);
        metadata.EnsureSuccessStatusCode();
        await using var metadataStream = await metadata.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var release = await JsonSerializer.DeserializeAsync<Release>(metadataStream, cancellationToken: token).ConfigureAwait(false);

        if (release?.Assets is null || release.Tag is not { Length: > 0 and <= 80 } tag ||
            source.Tag is not null && tag != source.Tag ||
            !Regex.IsMatch(tag, $@"\A(?:{source.TagPattern})\z"))
            throw new InvalidDataException("Invalid GitHub release.");

        var name = source.InstallerName?.Replace("{tag}", tag) ?? $"tmr-{tag[1..]}-setup.exe";
        var url = $"https://github.com/{source.Repository}/releases/download/{tag}/{name}";
        var matches = release.Assets.Where(asset => asset?.Name == name).ToArray();
        if (matches.Length != 1 || matches[0] is not { State: "uploaded", Size: > 0 and <= MaxInstallerSize } asset ||
            asset.DownloadUrl != url || asset.Digest is not { Length: 71 } digest ||
            !Regex.IsMatch(digest, @"\Asha256:[0-9a-fA-F]{64}\z") ||
            source.Digest is not null && !digest.Equals(source.Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid GitHub installer metadata.");

        using var download = await GetAssetAsync(new Uri(url), token).ConfigureAwait(false);
        var directory = getDownloadsDirectory();
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".tweakhub-{Guid.NewGuid():N}.part");
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var input = await download.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long total = 0;
                int count;
                while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
                {
                    total += count;
                    if (total > asset.Size) throw new InvalidDataException("Unexpected installer size.");
                    hash.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                }

                if (total != asset.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(digest[7..], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Installer checksum or size did not match.");
            }

            // Preserve Windows zone checks when revealing the verified installer in Explorer.
            await File.WriteAllTextAsync(temporary + ":Zone.Identifier", $"[ZoneTransfer]\r\nZoneId=3\r\nHostUrl={url}\r\n", token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return MoveIntoPlace(temporary, directory, name);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private async Task<HttpResponseMessage> GetAssetAsync(Uri url, CancellationToken token)
    {
        for (var hop = 0; hop <= 3; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("TweakHub");
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                var redirect = response.Headers.Location;
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) ||
                    redirect is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo: "", Fragment: "" } ||
                    redirect.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new HttpRequestException("GitHub installer download failed.");
                url = redirect;
            }
        }
        throw new HttpRequestException("Too many redirects for the GitHub installer.");
    }

    private static string MoveIntoPlace(string temporary, string directory, string name)
    {
        var path = Path.Combine(directory, name);
        try
        {
            File.Move(temporary, path);
            return path;
        }
        catch (IOException) when (File.Exists(path))
        {
            var newPath = Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(name)}-{Guid.NewGuid():N}.exe");
            File.Move(temporary, newPath);
            return newPath;
        }
    }

    private static string GetWindowsDownloadsDirectory()
    {
        const uint dontVerify = 0x4000;
        Marshal.ThrowExceptionForHR(SHGetKnownFolderPath(DownloadsFolderId, dontVerify, IntPtr.Zero, out var path));
        try
        {
            return Marshal.PtrToStringUni(path) ?? throw new IOException("Windows Downloads folder unavailable.");
        }
        finally
        {
            Marshal.FreeCoTaskMem(path);
        }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(in Guid folderId, uint flags, IntPtr token, out IntPtr path);
}
