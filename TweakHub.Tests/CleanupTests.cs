using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class CleanupTests
{
    private DirectoryInfo _sandbox = null!;
    private string Root => Path.Combine(_sandbox.FullName, "approved");
    private static DateTime Cutoff => DateTime.UtcNow.AddDays(-1);

    [SetUp]
    public void SetUp()
    {
        _sandbox = Directory.CreateTempSubdirectory("TweakHub-cleanup-tests-");
        Directory.CreateDirectory(Root);
    }

    [TearDown]
    public void TearDown() => _sandbox.Delete(recursive: true);

    [Test]
    public void CleanupPreservesRecentDiagnosticAndAddedFilesAndCanRunAgain()
    {
        var old = CreateAged(Root, "old.tmp");
        var log = CreateAged(Root, "installer.log");
        var fresh = Path.Combine(Root, "new.tmp");
        File.WriteAllText(fresh, "today");

        var candidates = CleanupFiles.Scan(Root, Cutoff, new(), CancellationToken.None);
        var added = CreateAged(Root, "added.tmp");
        var result = CleanupFiles.Clean(Root, candidates, Cutoff);
        var repeat = CleanupFiles.Clean(Root, candidates, Cutoff);

        Assert.Multiple(() =>
        {
            Assert.That(candidates.Select(file => file.Path), Is.EqualTo(new[] { old }));
            Assert.That(result.Completed, Is.EqualTo(1));
            Assert.That(result.Failed, Is.Zero);
            Assert.That(repeat.Skipped.GetValueOrDefault(CleanupReason.Missing), Is.EqualTo(1));
            Assert.That(File.Exists(old), Is.False);
            Assert.That(new[] { log, fresh, added }.All(File.Exists), Is.True);
        });
    }

    [Test]
    public void SameLengthChangesWithRestoredWriteTimeAreSkipped()
    {
        var path = CreateAged(Root, "changed.tmp");
        var before = File.GetLastWriteTimeUtc(path);
        var candidates = CleanupFiles.Scan(Root, Cutoff, new(), CancellationToken.None);
        // Two writes in the same system clock tick (about 16 ms) get the same change time.
        Thread.Sleep(50);
        File.WriteAllText(path, "new");
        File.SetLastWriteTimeUtc(path, before);

        var result = CleanupFiles.Clean(Root, candidates, Cutoff);

        Assert.Multiple(() =>
        {
            Assert.That(candidates, Has.Count.EqualTo(1));
            Assert.That(result.Skipped.GetValueOrDefault(CleanupReason.Changed), Is.EqualTo(1));
            Assert.That(File.ReadAllText(path), Is.EqualTo("new"));
        });
    }

    [Test]
    public void ReplacingDirectoryWithJunctionCannotDeleteOutsideTheApprovedScope()
    {
        var directory = Directory.CreateDirectory(Path.Combine(Root, "nested")).FullName;
        var target = Directory.CreateDirectory(Path.Combine(_sandbox.FullName, "external")).FullName;
        var inside = CreateAged(directory, "same.tmp");
        var external = CreateAged(target, "same.tmp");
        var preview = CleanupFiles.Scan(Root, Cutoff, new(), CancellationToken.None);
        File.Delete(inside);
        Directory.Delete(directory);
        CreateJunction(directory, target);
        try
        {
            var scan = new CleanupCounts();
            Assert.That(CleanupFiles.Scan(Root, Cutoff, scan, CancellationToken.None), Is.Empty);
            var result = CleanupFiles.Clean(Root, preview, Cutoff);

            Assert.Multiple(() =>
            {
                Assert.That(preview, Has.Count.EqualTo(1));
                Assert.That(scan.Skipped.GetValueOrDefault(CleanupReason.Unsafe), Is.EqualTo(1));
                Assert.That(result.Skipped.GetValueOrDefault(CleanupReason.Unsafe), Is.EqualTo(1));
                Assert.That(File.Exists(external), Is.True);
            });
        }
        finally { Directory.Delete(directory); }
    }

    [Test]
    public void ApprovedDirectoryCannotBeReplacedWhileItIsLocked()
    {
        using (CleanupFiles.LockPath(Root))
            Assert.That(() => Directory.Move(Root, Root + "-moved"), Throws.InstanceOf<IOException>());
        Assert.That(() => Directory.Move(Root, Root + "-moved"), Throws.Nothing);
    }

    [Test]
    public void LinkedRootCannotBeScanned()
    {
        var external = CreateAged(Root, "foreign.tmp");
        var junction = Path.Combine(_sandbox.FullName, "redirect");
        CreateJunction(junction, Root);
        try
        {
            var counts = new CleanupCounts();
            Assert.That(CleanupFiles.Scan(junction, Cutoff, counts, CancellationToken.None), Is.Empty);
            Assert.That(counts.Skipped.GetValueOrDefault(CleanupReason.Unsafe), Is.EqualTo(1));
            Assert.That(File.Exists(external), Is.True);
        }
        finally { Directory.Delete(junction); }
    }

    [Test]
    public void FileSymlinkCannotReplacePreviewCandidate()
    {
        var old = CreateAged(Root, "old.tmp");
        var target = CreateAged(_sandbox.FullName, "target.tmp");
        var preview = CleanupFiles.Scan(Root, Cutoff, new(), CancellationToken.None);
        File.Delete(old);
        try { File.CreateSymbolicLink(old, target); }
        catch (IOException ex) when (ex.HResult == unchecked((int)0x80070522))
        {
            Assert.Ignore("Windows requires Developer Mode or the create-symbolic-link privilege.");
        }

        var result = CleanupFiles.Clean(Root, preview, Cutoff);

        Assert.Multiple(() =>
        {
            Assert.That(preview, Has.Count.EqualTo(1));
            Assert.That(result.Skipped.GetValueOrDefault(CleanupReason.Unsafe), Is.EqualTo(1));
            Assert.That(File.Exists(target), Is.True);
            Assert.That(File.GetAttributes(old).HasFlag(FileAttributes.ReparsePoint), Is.True);
        });
    }

    [Test]
    public void LockedFileDoesNotPreventTheRestOfTheCategoryFromBeingCleaned()
    {
        var locked = CreateAged(Root, "locked.tmp");
        var available = CreateAged(Root, "available.tmp");
        var preview = CleanupFiles.Scan(Root, Cutoff, new(), CancellationToken.None);
        using var handle = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read);

        var result = CleanupFiles.Clean(Root, preview, Cutoff);

        Assert.Multiple(() =>
        {
            Assert.That(result.Completed, Is.EqualTo(1));
            Assert.That(result.Skipped.GetValueOrDefault(CleanupReason.Locked), Is.EqualTo(1));
            Assert.That(File.Exists(locked), Is.True);
            Assert.That(File.Exists(available), Is.False);
        });
    }

    [Test]
    public void RedirectedLocalDataIsExcluded()
    {
        var scope = CleanupScope.FromPaths("original-sid", @"C:\Users\original",
            @"D:\redirected", @"C:\Windows");

        Assert.Multiple(() =>
        {
            Assert.That(scope.Roots(CleanupCategory.UserTemp), Is.Empty);
            Assert.That(scope.Roots(CleanupCategory.ShaderCache), Is.Empty);
            Assert.That(scope.Roots(CleanupCategory.WindowsTemp), Is.EqualTo(new[] { @"C:\Windows\Temp" }));
        });
    }

    [Test]
    public async Task ChangedCallerSkipsBeforeRequestingElevation()
    {
        var scope = CleanupScope.Current() with { Identity = "different-sid" };
        var service = new CleanupService((_, _, _) => throw new AssertionException("unexpected elevation"));
        var result = await service.CleanAsync(scope, CleanupCategory.DeliveryOptimization, new([], new()));

        Assert.That(result.Status, Is.EqualTo(CleanupActionStatus.Skipped));
        Assert.That(result.Detail, Is.EqualTo("IdentityChanged"));
    }

    [Test]
    public async Task DeliveryCleanupUsesOnlyPreviewedIdsAndReportsDeclinedElevation()
    {
        var service = new CleanupService((script, elevated, token) =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(script, Does.Contain("Delete-DeliveryOptimizationCache -FileId $entry.Id -Force"));
                Assert.That(script, Does.Not.Contain("IncludePinnedFiles"));
                Assert.That(script, Does.Contain("previewed-id"));
                Assert.That(script, Does.Contain("$entry.Signature -cne $now.Signature"));
                Assert.That(elevated, Is.True);
                Assert.That(token.CanBeCanceled, Is.False);
            });
            return Task.FromResult(new PowerShellResult { ExitCode = 1223 });
        });
        var result = await service.CleanAsync(CleanupScope.Current(), CleanupCategory.DeliveryOptimization,
            new([], new(), Cache: [new("previewed-id", 20, "Caching:20:20")]));

        Assert.That(result.Status, Is.EqualTo(CleanupActionStatus.Skipped));
        Assert.That(result.Detail, Is.EqualTo("ElevationDeclined"));
    }

    [Test]
    public async Task ComponentAnalysisRequestsDocumentedEnglishAndPreservesOutput()
    {
        const string output = "Nombre du système\nNumber of Reclaimable Packages : 3\nComponent Store Cleanup Recommended : Yes\r\n";
        var service = new CleanupService((script, elevated, token) =>
        {
            Assert.That(script, Does.Contain("/AnalyzeComponentStore /English /NoRestart"));
            Assert.That(elevated, Is.True);
            Assert.That(token.CanBeCanceled, Is.False);
            return Task.FromResult(new PowerShellResult { ExitCode = 0, Success = true, Output = output });
        });

        var result = await service.RunComponentsAsync(clean: false);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CleanupActionStatus.Completed));
            Assert.That(result.Packages, Is.EqualTo(3));
            Assert.That(result.Recommended, Is.True);
            Assert.That(result.Output, Is.EqualTo(output.Trim()));
        });
    }

    [Test]
    public async Task ComponentOutputDropsDismProgressBars()
    {
        var service = new CleanupService((_, _, _) => Task.FromResult(new PowerShellResult
        {
            ExitCode = 0, Success = true,
            Output = "Image Version: 10.0\r\n\r\n\r\n[=                          3.4%                           ] \r\n\r\n" +
                     "[===========================59.5%==                        ] \r\n\r\n[==========================100.0%==========================] \r\n\r\n" +
                     "Component Store (WinSxS) information:\r\n"
        }));

        Assert.That((await service.RunComponentsAsync(clean: false)).Output,
            Is.EqualTo("Image Version: 10.0\r\n\r\n\r\nComponent Store (WinSxS) information:"));
    }

    [TestCase(3010, true)]
    [TestCase(1618, false)]
    public async Task ComponentCleanupDoesNotRequestResetBaseAndHandlesPendingServicing(int exitCode, bool restart)
    {
        var service = new CleanupService((script, elevated, token) =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(script, Does.Contain("/StartComponentCleanup /English /NoRestart"));
                Assert.That(script, Does.Contain("/AnalyzeComponentStore /English /NoRestart"));
                Assert.That(script, Does.Not.Contain("/ResetBase"));
                Assert.That(script, Does.Contain("PackagesPending"));
                Assert.That(elevated, Is.True);
                Assert.That(token.CanBeCanceled, Is.False);
            });
            return Task.FromResult(new PowerShellResult { ExitCode = exitCode });
        });

        Assert.That((await service.RunComponentsAsync(clean: true)).Status,
            Is.EqualTo(restart ? CleanupActionStatus.RestartRequired : CleanupActionStatus.Skipped));
    }

    [TestCase(0, null)]
    [TestCase(5, "ComponentVerificationFailed")]
    public async Task PostCleanupAnalysisReportsVerificationSeparately(int verificationExitCode, string? detail)
    {
        var stub = Path.Combine(_sandbox.FullName, "dism.cmd");
        File.WriteAllText(stub, $$"""
            @echo off
            if "%3"=="/AnalyzeComponentStore" (
                echo Number of Reclaimable Packages : 2
                exit /b {{verificationExitCode}}
            )
            echo Cleanup completed
            exit /b 0
            """);
        var service = new CleanupService((script, _, _) =>
        {
            var operation = script[script.IndexOf("$dism = ", StringComparison.Ordinal)..];
            var commands = operation[(operation.IndexOf('\n') + 1)..];
            return PowerShellService.Instance.ExecuteScriptAsync(
                "$dism = " + PowerShellService.Literal(stub) + "\n" + commands);
        });

        var result = await service.RunComponentsAsync(clean: true);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CleanupActionStatus.Completed));
            Assert.That(result.Detail, Is.EqualTo(detail));
            Assert.That(result.Packages, Is.EqualTo(verificationExitCode == 0 ? (int?)2 : null));
            Assert.That(result.Output, Does.Contain("Cleanup completed").And.Contain("Number of Reclaimable Packages : 2"));
            Assert.That(result.Output, Does.Not.Contain("TWEAKHUB_VERIFY_EXIT"));
        });
    }

    private static string CreateAged(string folder, string name)
    {
        var file = Path.Combine(folder, name);
        File.WriteAllText(file, "old");
        File.SetCreationTimeUtc(file, DateTime.UtcNow.AddDays(-3));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-2));
        return file;
    }

    private static void CreateJunction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            $"/d /c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.Zero, process.StandardError.ReadToEnd());
    }
}
