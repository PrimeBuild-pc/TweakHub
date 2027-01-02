using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using NUnit.Framework;
using TweakHub.Models;
using TweakHub.Services;
using TweakHub.Views;

namespace TweakHub.Tests;

public class GitHubToolDownloadServiceTests
{
    private const string Repository = "OpenMouse-Project/Desktop";
    private const string ReleasePage = $"https://github.com/{Repository}/releases/latest";
    private const string Api = $"https://api.github.com/repos/{Repository}/releases/latest";
    private const string Name = "OpenMouseDesktopSetup.exe";
    private const string AssetUrl = $"https://github.com/{Repository}/releases/download/v1.2.3/{Name}";
    private const string CdnUrl = "https://release-assets.githubusercontent.com/download?sig=test";
    private static readonly byte[] Installer = [10, 20, 30, 40];
    private static readonly string Digest = "sha256:" + Convert.ToHexString(SHA256.HashData(Installer));

    [Test]
    public void SourceRequiresCuratedToolOnX64WithoutAnotherInstallMethod()
    {
        Assert.That(Source(), Is.Not.Null);
        Assert.That(GitHubToolDownloadService.SourceFor(new ExternalTool { DownloadUrl = ReleasePage }, Architecture.Arm64), Is.Null);
        Assert.That(GitHubToolDownloadService.SourceFor(new ExternalTool { DownloadUrl = ReleasePage, IsCustom = true }, Architecture.X64), Is.Null);
        Assert.That(GitHubToolDownloadService.SourceFor(new ExternalTool { DownloadUrl = ReleasePage, WingetId = "Example.Package" }, Architecture.X64), Is.Null);
        Assert.That(GitHubToolDownloadService.SourceFor(new ExternalTool { DownloadUrl = ReleasePage + "?lookalike" }, Architecture.X64), Is.Null);
    }

    [Test]
    public async Task VerifiedInstallerRetainsZoneAndDoesNotOverwriteExistingFile()
    {
        using var directory = new TestDirectory();
        await File.WriteAllTextAsync(Path.Combine(directory.Path, Name), "existing");
        using var client = Client((Api, Metadata()),
            (AssetUrl, Redirect(CdnUrl)),
            (CdnUrl, Binary(Installer)));

        var saved = await new GitHubToolDownloadService(client, () => directory.Path).DownloadAsync(Source());

        Assert.That(await File.ReadAllBytesAsync(saved), Is.EqualTo(Installer));
        Assert.That(Path.GetExtension(saved), Is.EqualTo(".exe"));
        Assert.That(await File.ReadAllTextAsync(saved + ":Zone.Identifier"), Does.Contain("ZoneId=3"));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(directory.Path, Name)), Is.EqualTo("existing"));
        Assert.That(Directory.EnumerateFiles(directory.Path, "*.part"), Is.Empty);
    }

    [Test]
    public async Task TmrSelectsOnlyTheInstallerForTheExactReleaseTag()
    {
        const string repository = "jlpetz/Test-Memory-R";
        const string api = $"https://api.github.com/repos/{repository}/releases/latest";
        const string tag = "v0.1.4";
        const string name = "tmr-0.1.4-setup.exe";
        const string assetUrl = $"https://github.com/{repository}/releases/download/{tag}/{name}";
        using var directory = new TestDirectory();
        using var client = Client((api, Metadata(assetUrl, name, tag)), (assetUrl, Binary(Installer)));
        var tool = new ExternalTool { DownloadUrl = $"https://github.com/{repository}/releases/latest" };
        var source = GitHubToolDownloadService.SourceFor(tool, Architecture.X64)!;

        var saved = await new GitHubToolDownloadService(client, () => directory.Path).DownloadAsync(source);

        Assert.That(Path.GetFileName(saved), Is.EqualTo(name));
    }

    [Test]
    public void StuttometerDownloadsThePortableApp()
    {
        ShortcutService.Instance.Initialize();
        var tool = ShortcutService.Instance.ExternalTools.Single(entry => entry.Name == "Stuttometer");

        Assert.That(GitHubToolDownloadService.SourceFor(tool, Architecture.X64)?.InstallerName, Is.EqualTo("stuttometer_gui.exe"));
        Assert.That(new ExternalToolsPage.ToolItem(tool, _ => { }, null, false).ActionText, Is.EqualTo(TweakHub.Localization.L.Get("Tools:DownloadFromPublisher")));
    }

    [Test]
    public void OnlyInstallersAskToRunAndOnlyWinRustElevates()
    {
        var tool = new ExternalTool { DownloadUrl = "https://github.com/HuhDept/WinRust/releases/latest" };
        var source = GitHubToolDownloadService.SourceFor(tool, Architecture.X64);
        Assert.That(source?.InstallerName, Is.EqualTo("WinRust.exe"));
        Assert.That(source?.RunConfirmationKey, Is.Not.Null);
        Assert.That(source?.Elevate, Is.True);
        Assert.That(GitHubToolDownloadService.SourceFor(new ExternalTool { DownloadUrl = ReleasePage }, Architecture.X64)!.RunConfirmationKey, Is.Null);
    }

    [TestCase("RHI", "RankFTW/RHI", "RHI-2.9.7.9", "RHI-Setup.exe")]
    [TestCase("MFG SUPER MOTION", "NODIX-TECH/MFG-SUPER-MOTION", "1.1.6", "MFG-SUPER-MOTION-Setup-1.1.6.exe")]
    public async Task UpscalingInstallersAreVerifiedForTheirOwnTagFormat(string card, string repository, string tag, string name)
    {
        var api = $"https://api.github.com/repos/{repository}/releases/latest";
        var assetUrl = $"https://github.com/{repository}/releases/download/{tag}/{name}";
        ShortcutService.Instance.Initialize();
        var tool = ShortcutService.Instance.ExternalTools.Single(entry => entry.Name == card);
        var source = GitHubToolDownloadService.SourceFor(tool, Architecture.X64)!;
        using var directory = new TestDirectory();
        using var client = Client((api, Metadata(assetUrl, name, tag)), (assetUrl, Binary(Installer)));

        var saved = await new GitHubToolDownloadService(client, () => directory.Path).DownloadAsync(source);

        Assert.That(Path.GetFileName(saved), Is.EqualTo(name));
        Assert.That(source.RunConfirmationKey, Is.Not.Null);
        Assert.That(source.Elevate, Is.False);
        Assert.That(GitHubToolDownloadService.SourceFor(tool, Architecture.Arm64), Is.Null);
    }

    [Test]
    public void HpChargeLimitDownloadsTheDesktopInstallerOfTheLatestRelease()
    {
        var tool = ShortcutService.Instance.ExternalTools.Single(entry => entry.Name == "HP Charge Limit");
        var source = GitHubToolDownloadService.SourceFor(tool, Architecture.X64);
        Assert.That(source?.Repository, Is.EqualTo("kralonur/hp-charge-limit-rs"));
        Assert.That(source?.InstallerName, Is.EqualTo("hp-charge-limit-desktop-{tag}-x86_64-setup.exe"));
    }

    [Test]
    public async Task MemtestVulkanSelectsTheWindowsExecutableForTheExactReleaseTag()
    {
        const string repository = "GpuZelenograd/memtest_vulkan";
        const string api = $"https://api.github.com/repos/{repository}/releases/latest";
        const string tag = "v0.5.0";
        const string name = "memtest_vulkan-v0.5.0.exe";
        const string assetUrl = $"https://github.com/{repository}/releases/download/{tag}/{name}";
        using var directory = new TestDirectory();
        using var client = Client((api, Metadata(assetUrl, name, tag)), (assetUrl, Binary(Installer)));
        var tool = new ExternalTool { DownloadUrl = $"https://github.com/{repository}/releases/latest" };
        var source = GitHubToolDownloadService.SourceFor(tool, Architecture.X64)!;

        var saved = await new GitHubToolDownloadService(client, () => directory.Path).DownloadAsync(source);

        Assert.That(Path.GetFileName(saved), Is.EqualTo(name));
    }

    [TestCase("memtest_vulkan")]
    [TestCase("Video Memory Stress Test")]
    [TestCase("MemtestCL")]
    [TestCase("FlexBV Free")]
    public void DirectDownloadsAreLabelledAsDownloads(string name)
    {
        ShortcutService.Instance.Initialize();
        var tool = ShortcutService.Instance.ExternalTools.Single(entry => entry.Name == name);

        Assert.That(new ExternalToolsPage.ToolItem(tool, _ => { }, null, false).ActionText, Is.EqualTo(TweakHub.Localization.L.Get("Tools:DownloadFromPublisher")));
    }

    [TestCase("https://example.test/installer.exe")]
    [TestCase("https://github.com/fork/Desktop/releases/download/v1.2.3/OpenMouseDesktopSetup.exe")]
    [TestCase(AssetUrl + "?extra")]
    public void RejectsAssetUrlOutsideTheExpectedRelease(string url)
    {
        using var directory = new TestDirectory();
        using var client = Client((Api, Metadata(url)));
        var service = new GitHubToolDownloadService(client, () => directory.Path);

        Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(Source()));
        Assert.That(Directory.EnumerateFiles(directory.Path), Is.Empty);
    }

    [TestCase("sha256:bad")]
    [TestCase("")]
    public void RejectsMissingOrMalformedDigest(string digest)
    {
        using var directory = new TestDirectory();
        using var client = Client((Api, Metadata(digest: digest)));
        var service = new GitHubToolDownloadService(client, () => directory.Path);

        Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(Source()));
        Assert.That(Directory.EnumerateFiles(directory.Path), Is.Empty);
    }

    [Test]
    public void RejectsAValidButUnexpectedDigestForThePinnedRelease()
    {
        var source = Source() with { Tag = "v1.2.3", Digest = "sha256:" + new string('0', 64) };
        var tagged = Api.Replace("/latest", "/tags/v1.2.3", StringComparison.Ordinal);
        using var directory = new TestDirectory();
        using var client = Client((tagged, Metadata()));
        var service = new GitHubToolDownloadService(client, () => directory.Path);

        Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(source));
        Assert.That(Directory.EnumerateFiles(directory.Path), Is.Empty);
    }

    [TestCase("https://release-assets.githubusercontent.com.evil.example/download")]
    [TestCase("http://release-assets.githubusercontent.com/download")]
    [TestCase("https://release-assets.githubusercontent.com:8443/download")]
    [TestCase("https://user@release-assets.githubusercontent.com/download")]
    public void RejectsUnsafeRedirectBeforeSendingNextRequest(string target)
    {
        using var directory = new TestDirectory();
        using var client = Client((Api, Metadata()), (AssetUrl, Redirect(target)));
        var service = new GitHubToolDownloadService(client, () => directory.Path);

        Assert.ThrowsAsync<HttpRequestException>(() => service.DownloadAsync(Source()));
        Assert.That(Directory.EnumerateFiles(directory.Path), Is.Empty);
    }

    [TestCase(3)]
    [TestCase(4)]
    [TestCase(5)]
    public void RejectsShortLongOrAlteredDownloadAndDiscardsPartialFile(int receivedLength)
    {
        using var directory = new TestDirectory();
        using var client = Client((Api, Metadata()), (AssetUrl, Binary(new byte[receivedLength])));
        var service = new GitHubToolDownloadService(client, () => directory.Path);

        Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(Source()));
        Assert.That(Directory.EnumerateFiles(directory.Path), Is.Empty);
    }

    private static GitHubToolDownloadService.ReleaseSource Source() =>
        GitHubToolDownloadService.SourceFor(new ExternalTool { DownloadUrl = ReleasePage }, Architecture.X64)!;

    private static HttpResponseMessage Metadata(string url = AssetUrl, string name = Name, string tag = "v1.2.3", string? digest = null) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                tag_name = tag,
                assets = new[] { new { name, state = "uploaded", browser_download_url = url, size = Installer.Length, digest = digest ?? Digest } }
            }))
        };

    private static HttpResponseMessage Redirect(string url) =>
        new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(url) } };

    private static HttpResponseMessage Binary(byte[] value) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(value) };

    private static HttpClient Client(params (string Url, HttpResponseMessage Response)[] requests) => new(new TestHandler(requests));

    private sealed class TestHandler((string Url, HttpResponseMessage Response)[] requests) : HttpMessageHandler
    {
        private readonly Queue<(string Url, HttpResponseMessage Response)> _requests = new(requests);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.That(_requests, Is.Not.Empty, $"Unexpected request to {request.RequestUri}");
            var (url, response) = _requests.Dequeue();
            Assert.That(request.RequestUri!.AbsoluteUri, Is.EqualTo(url));
            Assert.That(request.Headers.UserAgent.ToString(), Is.EqualTo("TweakHub"));
            return Task.FromResult(response);
        }
    }

    private sealed class TestDirectory : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("tweakhub-download-tests-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
