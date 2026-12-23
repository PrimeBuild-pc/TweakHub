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

    [Test]
    public void CleanFilesRefusesARootOutsideTheAllowedList()
    {
        var old = CreateAged(Root, "old.tmp");
        var preview = CleanupService.ScanFiles([Root], Cutoff, CancellationToken.None);

        var result = CleanupService.CleanFiles([Path.Combine(_sandbox.FullName, "other")], preview.Roots, Cutoff);

        Assert.That(result.Detail, Is.EqualTo("IdentityChanged"));
        Assert.That(File.Exists(old), Is.True);
    }

    [Test]
    public void AFileTheBinCannotHoldDoesNotFit() =>
        Assert.That(RecycleBin.Fits(CreateAged(Root, "huge.bin"), long.MaxValue), Is.False);

    [TestCase(40, 100, 0L, true)]
    [TestCase(40, 100, 59L, true)]
    [TestCase(40, 100, 60L, false, Description = "Would reach the quota together with what the bin holds")]
    [TestCase(40, 100, 500L, false)]
    [TestCase(100, 100, 0L, false)]
    [TestCase(1, 100, null, false, Description = "The bin's contents could not be read")]
    public void TheBinHasRoomOnlyForWhatItsContentsLeave(long length, long capacity, long? held, bool room) =>
        Assert.That(RecycleBin.HasRoom(length, capacity, held), Is.EqualTo(room));

    [Test]
    public void RecycleRefusesAFileReplacedAfterTheCheck()
    {
        var file = Candidate(CreateAged(Root, "picked.txt"));
        // Outside the folders the cleanup keeps locked, which block renames within them.
        var elsewhere = Directory.CreateDirectory(Path.Combine(_sandbox.FullName, "elsewhere")).FullName;

        var result = CleanupScanner.Recycle([file], [Root], (path, stillSame) =>
        {
            Assert.That(() => File.WriteAllText(path, "other"), Throws.InstanceOf<IOException>());
            File.Move(path, Path.Combine(elsewhere, "moved.txt"));
            File.WriteAllText(path, "replacement");
            return stillSame();
        });

        Assert.That(result.Counts.Completed, Is.Zero);
        Assert.That(result.Counts.Skipped.GetValueOrDefault(CleanupReason.Changed), Is.EqualTo(1));
    }

    [Test]
    public void RecycleSkipsChangedFilesAndFilesOutsideTheRoots()
    {
        var changed = Candidate(CreateAged(Root, "changed.txt"));
        var outside = Candidate(CreateAged(_sandbox.FullName, "outside.txt"));
        Thread.Sleep(50);
        File.WriteAllText(changed.Path, "new content");
        var sent = new List<string>();

        var result = CleanupScanner.Recycle([changed, outside], [Root], (path, _) => { sent.Add(path); return true; });

        Assert.Multiple(() =>
        {
            Assert.That(sent, Is.Empty);
            Assert.That(result.Counts.Skipped.GetValueOrDefault(CleanupReason.Changed), Is.EqualTo(1));
            Assert.That(result.Counts.Skipped.GetValueOrDefault(CleanupReason.Unsafe), Is.EqualTo(1));
        });
    }

    [Test]
    public void DuplicateRemovalAlwaysLeavesOneCopy()
    {
        var copies = new[] { "a.txt", "b.txt", "c.txt" }.Select(name => Candidate(CreateAged(Root, name))).ToArray();
        bool Delete(string path, Func<bool> _) { File.Delete(path); return true; }

        var all = CleanupScanner.RecycleDuplicates(copies, copies, [Root], Delete);
        Assert.That(all.Detail, Is.EqualTo("KeepOneCopy"));
        Assert.That(copies.All(copy => File.Exists(copy.Path)), Is.True);

        // The copy that was going to stay has disappeared: the next untouched one is held instead.
        File.Delete(copies[0].Path);
        var rest = CleanupScanner.RecycleDuplicates(copies, [copies[2]], [Root], Delete);
        Assert.That(rest.Counts.Completed, Is.EqualTo(1));
        Assert.That(File.Exists(copies[1].Path), Is.True);

        var last = CleanupScanner.RecycleDuplicates(copies, [copies[1]], [Root], Delete);
        Assert.That(last.Detail, Is.EqualTo("KeepOneCopy"));
        Assert.That(File.Exists(copies[1].Path), Is.True);
    }

    [Test]
    public void DuplicatesNeedTheSameContentAndSkipLinkedHiddenAndProjectFiles()
    {
        var first = CreateAged(Root, "first.txt");
        var third = CreateAged(Root, "third.txt");
        CreateAged(Root, "second.txt");
        File.WriteAllText(Path.Combine(Root, "same-size.txt"), "new");
        File.SetAttributes(CreateAged(Root, "hidden.txt"), FileAttributes.Hidden);
        Assert.That(CreateHardLink(Path.Combine(Root, "hard.txt"), first, IntPtr.Zero), Is.True);
        var project = Directory.CreateDirectory(Path.Combine(Root, "project")).FullName;
        Directory.CreateDirectory(Path.Combine(project, ".git"));
        CreateAged(project, "copy.txt");
        var outside = Directory.CreateDirectory(Path.Combine(_sandbox.FullName, "outside")).FullName;
        CreateAged(outside, "copy.txt");
        CreateJunction(Path.Combine(Root, "link"), outside);

        var files = CleanupScanner.PersonalFiles([Root], extension => extension == ".txt", CancellationToken.None);
        var groups = CleanupScanner.FindDuplicates(files, 1, CancellationToken.None);

        Assert.That(groups, Has.Count.EqualTo(1));
        var names = groups[0].Select(file => Path.GetFileName(file.Path)).ToArray();
        // A file with a second name elsewhere is never offered: removing one name frees nothing.
        Assert.That(names, Is.EquivalentTo(new[] { "second.txt", "third.txt" }));
        Directory.Delete(Path.Combine(Root, "link"));
    }

    [Test]
    public void AProgramIsAnInstallerOnlyWithEvidence()
    {
        var installed = new HashSet<string>();
        var portable = CreateAged(Root, "setup-portable.exe");
        var package = CreateAged(Root, "tool.msi");
        var built = Path.Combine(Root, "game.exe");
        File.WriteAllText(built, "MZ Nullsoft.NSIS");

        Assert.Multiple(() =>
        {
            Assert.That(CleanupScanner.InstallerEvidence(portable, installed), Is.Null);
            Assert.That(CleanupScanner.InstallerEvidence(package, installed), Is.Not.Null);
            Assert.That(CleanupScanner.InstallerEvidence(built, installed), Does.Contain("NSIS"));
        });
    }

    [Test]
    public void BrowserCleanupTargetsOnlyCacheFolders()
    {
        foreach (var folder in new[] { @"Default\Cache", @"Default\Code Cache", @"Default\Network", @"Default\Local Storage",
                     @"Default\Service Worker", @"Default\Extensions", @"Profile 2\GPUCache", "ShaderCache" })
            Directory.CreateDirectory(Path.Combine(Root, folder));
        var firefox = Path.Combine(_sandbox.FullName, "firefox");
        Directory.CreateDirectory(Path.Combine(firefox, "abc.default", "cache2"));
        Directory.CreateDirectory(Path.Combine(firefox, "abc.default", "storage"));

        Assert.That(CleanupScanner.ChromiumCacheRoots(Root).Select(path => Path.GetRelativePath(Root, path)),
            Is.EquivalentTo(new[] { @"Default\Cache", @"Default\Code Cache", @"Profile 2\GPUCache", "ShaderCache" }));
        Assert.That(CleanupScanner.FirefoxCacheRoots(firefox).Select(path => Path.GetRelativePath(firefox, path)),
            Is.EqualTo(new[] { @"abc.default\cache2" }));
    }

    [Test]
    public void BuildFoldersNeedTheirProjectFile()
    {
        foreach (var folder in new[] { @"web\node_modules\inner", @"app\bin", @"app\obj", @"rust\target", @"tools\bin", "node_modules" })
            Directory.CreateDirectory(Path.Combine(Root, folder));
        File.WriteAllText(Path.Combine(Root, "web", "package.json"), "{}");
        File.WriteAllText(Path.Combine(Root, "app", "app.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(Root, "rust", "Cargo.toml"), "");

        Assert.That(CleanupScanner.BuildFolders([Root], CancellationToken.None).Select(path => Path.GetRelativePath(Root, path)),
            Is.EquivalentTo(new[] { @"web\node_modules", @"app\bin", @"app\obj", @"rust\target" }));
    }

    [TestCase(@"bin\Debug\app.db")]
    [TestCase(@"bin\data.SQLITE")]
    [TestCase(@"bin\data.sqlite3")]
    [TestCase(@"bin\data.mdf")]
    public void BuildFoldersHoldingADatabaseAreKept(string database)
    {
        var bin = Directory.CreateDirectory(Path.Combine(Root, "bin")).FullName;
        File.WriteAllText(Path.Combine(Root, "app.csproj"), "<Project />");
        Assert.That(CleanupScanner.IsDisposable(bin, CancellationToken.None), Is.True);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Root, database))!);
        File.WriteAllText(Path.Combine(Root, database), "data");

        Assert.That(CleanupScanner.IsDisposable(bin, CancellationToken.None), Is.False);
    }

    [Test]
    public void DatabasesInsideNodeModulesDoNotKeepIt()
    {
        var modules = Directory.CreateDirectory(Path.Combine(Root, "node_modules")).FullName;
        File.WriteAllText(Path.Combine(Root, "package.json"), "{}");
        File.WriteAllText(Path.Combine(modules, "sample.db"), "data");

        Assert.That(CleanupScanner.IsDisposable(modules, CancellationToken.None), Is.True);
    }

    [Test]
    public void BuildFoldersWithFilesTrackedByGitAreKept()
    {
        var tracked = Directory.CreateDirectory(Path.Combine(Root, "bin")).FullName;
        var untracked = Directory.CreateDirectory(Path.Combine(Root, "obj")).FullName;
        CreateAged(tracked, "script.cmd");
        CreateAged(untracked, "output.dll");
        Run("git.exe", $"-C \"{Root}\" init -q");
        Run("git.exe", $"-C \"{Root}\" add bin");

        Assert.That(CleanupScanner.HasTrackedFiles(tracked, CancellationToken.None), Is.True);
        Assert.That(CleanupScanner.HasTrackedFiles(untracked, CancellationToken.None), Is.False);
        // Git marks its objects read-only, which would stop the sandbox from being deleted.
        foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
    }

    [Test]
    public void SteamLibraryAndDockerOutputAreParsed()
    {
        Assert.That(CleanupScope.SteamLibraries("\"path\"\t\t\"D:\\\\Games\"\n\"path\" \"relative\""),
            Is.EqualTo(new[] { @"D:\Games" }));
        Assert.That(CleanupScanner.DockerSize("1.5GB (30%)"), Is.EqualTo(1_500_000_000));
        Assert.That(CleanupScanner.DockerSize("12kB"), Is.EqualTo(12_000));
        Assert.That(CleanupScanner.DockerSize("nothing"), Is.Zero);
    }

    [Test]
    public void RecycleBinReceivesTheFile()
    {
        if (Environment.GetEnvironmentVariable("CI") is null) Assert.Ignore("Writes to the real Recycle Bin: CI only.");
        var file = CreateAged(Root, "recycled.txt");

        Assert.That(RecycleBin.Send(file, () => false), Is.False);
        Assert.That(File.Exists(file), Is.True);
        // The whole path, so the shell is seen to move a file that is held open.
        Assert.That(CleanupScanner.Recycle([Candidate(file)], [Root]).Counts.Completed, Is.EqualTo(1));
        Assert.That(File.Exists(file), Is.False);
    }

    private static CleanupFile Candidate(string path) => new(path, CleanupFiles.Stamp(path));

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool CreateHardLink(string link, string existing, IntPtr security);

    private static void Run(string program, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { CreateNoWindow = true, UseShellExecute = false })!;
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.Zero);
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
