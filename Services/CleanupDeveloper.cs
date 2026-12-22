using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using TweakHub.Localization;

namespace TweakHub.Services;

internal sealed partial class CleanupScanner
{
    // ----- Package caches: the tool's own command when it can run safely, otherwise the files of the cache. -----

    private IReadOnlyList<CleanupItem> DeveloperCaches(CancellationToken token)
    {
        if (scope.UserLocal is not { } local) return [];
        var profile = Path.GetDirectoryName(Path.GetDirectoryName(local))!;
        (string Name, string[] Roots, string? Command)[] caches =
        [
            ("NuGet", [Path.Combine(profile, @".nuget\packages"), Path.Combine(local, @"NuGet\v3-cache")],
                "dotnet nuget locals all --clear"),
            ("npm", [Path.Combine(local, @"npm-cache\_cacache")], "npm cache clean --force"),
            ("pnpm", [Path.Combine(local, @"pnpm\store"), Path.Combine(local, "pnpm-cache")], "pnpm store prune"),
            ("Yarn", [Path.Combine(local, @"Yarn\Cache")], "yarn cache clean"),
            ("pip", [Path.Combine(local, @"pip\cache")], "python -m pip cache purge"),
            ("Gradle", [Path.Combine(profile, @".gradle\caches")], null),
            ("Cargo", [Path.Combine(profile, @".cargo\registry\cache"), Path.Combine(profile, @".cargo\registry\src")], null)
        ];

        var items = new List<CleanupItem>();
        foreach (var (name, roots, command) in caches)
        {
            if (!roots.Any(Directory.Exists)) continue;
            var item = Files("cache:" + name, CleanupGroup.Developer, name, L.Get("Cleanup:PackageCacheHint"), roots, token);
            // An elevated process must not run whatever "npm" means in a user-writable PATH.
            if (command is not null && item.Clean is { } deleteFiles && !Environment.IsPrivilegedProcess &&
                OnPath(command.Split(' ')[0]))
            {
                var bytes = item.Bytes.GetValueOrDefault();
                item = item with
                {
                    Clean = async entries =>
                    {
                        if (CleanupScope.Current() != scope) return await deleteFiles(entries).ConfigureAwait(false);
                        var result = await PowerShellService.Instance.ExecuteScriptAsync(command + "\nexit $LASTEXITCODE",
                            timeout: TimeSpan.FromMinutes(10)).ConfigureAwait(false);
                        if (!result.Success) return await deleteFiles(entries).ConfigureAwait(false);
                        var left = await Task.Run(() => roots.Where(Directory.Exists)
                            .Sum(root => FolderSize(root, CancellationToken.None))).ConfigureAwait(false);
                        return CleanupService.ToResult(new() { Completed = 1, Bytes = Math.Max(0, bytes - left) });
                    }
                };
            }
            items.Add(item);
        }
        return items;
    }

    private static bool OnPath(string tool) => (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
        .Split(';', StringSplitOptions.RemoveEmptyEntries)
        .Any(folder => File.Exists(Path.Combine(folder, tool + ".exe")) || File.Exists(Path.Combine(folder, tool + ".cmd")));

    // ----- Docker: only an engine that is already running, only build cache and dangling images. -----

    // Naming the local pipe keeps a remote "docker context" out of reach.
    private const string DockerHost = "npipe:////./pipe/docker_engine";

    private async Task<IReadOnlyList<CleanupItem>> DockerAsync(CancellationToken token)
    {
        var docker = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            @"Docker\Docker\resources\bin\docker.exe");
        // Asking the CLI cannot start the engine, but without the pipe there is nothing to ask.
        if (!File.Exists(docker) || !File.Exists(@"\\.\pipe\docker_engine")) return [];
        Task<string?> Docker(string arguments, CancellationToken cancel) =>
            RunAsync(docker, ["--host", DockerHost, .. arguments.Split(' ')], cancel);

        var usage = await Docker("system df --format {{.Type}}|{{.Reclaimable}}", token).ConfigureAwait(false);
        var dangling = await Docker("images --filter dangling=true --format {{.Size}}", token).ConfigureAwait(false);
        if (usage is null || dangling is null) return [];
        var cache = DockerSize(usage.Split('\n').FirstOrDefault(line => line.StartsWith("Build Cache|", StringComparison.Ordinal))
            ?.Split('|')[1] ?? string.Empty);
        var images = dangling.Split('\n', StringSplitOptions.RemoveEmptyEntries).Sum(DockerSize);

        return
        [
            new("Docker", CleanupGroup.Developer, "Docker", L.Get("Cleanup:DockerHint"))
            {
                Bytes = cache + images,
                Clean = cache + images == 0 ? null : async _ =>
                {
                    if (CleanupScope.Current() != scope) return new(CleanupActionStatus.Skipped, new(), "IdentityChanged");
                    var pruned = await Docker("builder prune --force", CancellationToken.None).ConfigureAwait(false) is not null &
                        await Docker("image prune --force", CancellationToken.None).ConfigureAwait(false) is not null;
                    return CleanupService.ToResult(pruned
                        ? new() { Completed = 1, Bytes = cache + images } : new() { Failed = 1 });
                }
            }
        ];
    }

    internal static long DockerSize(string text)
    {
        var match = Regex.Match(text, @"^\s*([0-9.]+)\s*([kKMGT]?)B");
        if (!match.Success || !double.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out var value)) return 0;
        // Docker prints decimal units.
        var unit = match.Groups[2].Value.ToUpperInvariant();
        return (long)(value * Math.Pow(1000, unit.Length == 0 ? 0 : "KMGT".IndexOf(unit, StringComparison.Ordinal) + 1));
    }

    /// <summary>Output of a program at a fixed location, or null if it could not run or failed.</summary>
    private static async Task<string?> RunAsync(string program, IEnumerable<string> arguments, CancellationToken token)
    {
        using var process = new Process
        {
            StartInfo = new(program)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            }
        };
        foreach (var argument in arguments) process.StartInfo.ArgumentList.Add(argument);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            process.Start();
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var error = process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            await error.ConfigureAwait(false);
            var text = await output.ConfigureAwait(false);
            return process.ExitCode == 0 ? text : null;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            token.ThrowIfCancellationRequested();
            return null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    // ----- Build folders of projects, under the usual places for source code only. -----

    private static readonly string[] ProjectRootNames =
        [@"source", "repos", "Projects", "dev", "code", @"Documents\Projects", @"Documents\GitHub"];

    private IReadOnlyList<CleanupItem> ProjectFolders(CancellationToken token)
    {
        if (scope.UserLocal is not { } local) return [];
        var profile = Path.GetDirectoryName(Path.GetDirectoryName(local))!;
        var roots = ProjectRootNames.Select(name => Path.Combine(profile, name)).Where(Directory.Exists).ToArray();
        var found = new List<(CleanupEntry Entry, CleanupRoot Root)>();
        foreach (var folder in BuildFolders(roots, token))
        {
            if (!IsDisposable(folder, token)) continue;
            var preview = CleanupService.ScanFiles([folder], DateTime.MaxValue, token);
            if (preview.EstimatedBytes is > 0 and var bytes)
                found.Add((new(folder, bytes, folder), preview.Roots[0]));
        }
        if (found.Count == 0) return [];
        var byFolder = found.ToDictionary(item => item.Entry.Label, item => item.Root, StringComparer.OrdinalIgnoreCase);
        return
        [
            new("Projects", CleanupGroup.Developer, L.Get("Cleanup:ProjectFolders"), L.Get("Cleanup:ProjectFoldersHint"))
            {
                Bytes = found.Sum(item => item.Entry.Bytes),
                Entries = found.Select(item => item.Entry).OrderByDescending(entry => entry.Bytes).ToArray(),
                PickEntries = true,
                Clean = Guarded(entries =>
                {
                    var selected = entries.Select(entry => byFolder[entry.Label]).ToArray();
                    // Asked again: the project file, git or the folder's content may have changed since the scan.
                    var allowed = selected.Select(root => root.Path)
                        .Where(path => IsDisposable(path, CancellationToken.None)).ToArray();
                    return CleanupService.CleanFiles(allowed, selected.Where(root => allowed.Contains(root.Path)).ToArray(),
                        DateTime.MaxValue);
                })
            }
        ];
    }

    /// <summary>bin, obj, node_modules or target sitting next to the project file that recreates it.</summary>
    internal static bool IsBuildFolder(string folder)
    {
        var parent = Path.GetDirectoryName(folder);
        if (parent is null || !Directory.Exists(folder)) return false;
        return Path.GetFileName(folder).ToLowerInvariant() switch
        {
            "node_modules" => File.Exists(Path.Combine(parent, "package.json")),
            "bin" or "obj" => Directory.EnumerateFiles(parent, "*proj").Any(file =>
                Path.GetExtension(file).ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj" or ".vcxproj"),
            "target" => File.Exists(Path.Combine(parent, "Cargo.toml")) || File.Exists(Path.Combine(parent, "pom.xml")),
            _ => false
        };
    }

    /// <summary>A build folder holding neither tracked files nor data the program may have written there.</summary>
    internal static bool IsDisposable(string folder, CancellationToken token) =>
        IsBuildFolder(folder) && !HasDatabase(folder, token) && !HasTrackedFiles(folder, token);

    private static bool HasDatabase(string folder, CancellationToken token)
    {
        // Packages ship their own sample databases; node_modules is always reinstalled whole.
        if (Path.GetFileName(folder).Equals("node_modules", StringComparison.OrdinalIgnoreCase)) return false;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        return Directory.EnumerateFiles(folder, "*", options).Any(file =>
        {
            token.ThrowIfCancellationRequested();
            return Path.GetExtension(file).ToLowerInvariant() is ".db" or ".sqlite" or ".sqlite3" or ".mdf";
        });
    }

    internal static IEnumerable<string> BuildFolders(IEnumerable<string> roots, CancellationToken token)
    {
        var pending = new Stack<(string Folder, int Depth)>(roots.Select(root => (root, 0)));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
        while (pending.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            if (!seen.Add(current.Folder)) continue;
            foreach (var child in Directory.EnumerateDirectories(current.Folder, "*", options))
            {
                if (IsBuildFolder(child)) yield return child;
                else if (current.Depth < 4 && Path.GetFileName(child) is var name && !name.StartsWith('.') &&
                         !name.Equals("node_modules", StringComparison.OrdinalIgnoreCase))
                    pending.Push((child, current.Depth + 1));
            }
        }
    }

    /// <summary>True unless git confirms that nothing inside is tracked, or the folder is in no repository.</summary>
    internal static bool HasTrackedFiles(string folder, CancellationToken token)
    {
        if (Path.Exists(Path.Combine(folder, ".git"))) return true;
        var repository = Path.GetDirectoryName(folder);
        while (repository is not null && !Path.Exists(Path.Combine(repository, ".git")))
            repository = Path.GetDirectoryName(repository);
        if (repository is null) return false;
        var git = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Git\cmd\git.exe");
        if (!File.Exists(git)) return true;
        // A repository's own configuration must not make git run a program.
        var listed = RunAsync(git, ["-c", "core.fsmonitor=false", "-C", Path.GetDirectoryName(folder)!,
            "ls-files", "-z", "--", Path.GetFileName(folder)], token).GetAwaiter().GetResult();
        return listed is not { Length: 0 };
    }
}
