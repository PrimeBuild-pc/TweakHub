using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TweakHub.Services;

internal enum CleanupCategory { UserTemp, WindowsTemp, WindowsUpdate, DeliveryOptimization, ShaderCache }
internal enum CleanupActionStatus { Completed, Skipped, Failed, RestartRequired }

internal sealed record CleanupPreview(IReadOnlyList<CleanupRoot> Roots, CleanupCounts Counts,
    long? EstimatedBytes = null, IReadOnlyList<DeliveryCacheEntry>? Cache = null)
{
    internal int CandidateCount => Cache?.Count ?? Roots.Sum(root => root.Files.Count);
}

internal sealed record CleanupRoot(string Path, IReadOnlyList<CleanupFile> Files);
internal sealed record DeliveryCacheEntry(string Id, long Bytes, string Signature);
internal sealed record CleanupResult(CleanupActionStatus Status, CleanupCounts Counts, string? Detail = null);
internal sealed record ComponentReport(CleanupActionStatus Status, string Output, bool? Recommended, int? Packages,
    string? Detail = null);
internal sealed record CleanupVolume(string Name, long Capacity, long Free);

internal sealed partial class CleanupService
{
    internal static readonly CleanupCategory[] Categories = Enum.GetValues<CleanupCategory>();
    internal const string DeliveryDeleteCommand = "Delete-DeliveryOptimizationCache";
    internal const string ComponentCleanupArguments = "/Online /Cleanup-Image /StartComponentCleanup";
    private const string ComponentAnalysisArguments = "/Online /Cleanup-Image /AnalyzeComponentStore";

    private readonly Func<string, bool, CancellationToken, Task<PowerShellResult>> _run;

    internal CleanupService(Func<string, bool, CancellationToken, Task<PowerShellResult>>? run = null)
    {
        _run = run ?? ((script, administrator, token) => PowerShellService.Instance.ExecuteScriptAsync(
            script, requireAdministrator: administrator, timeout: administrator ? null : TimeSpan.FromSeconds(15),
            cancellationToken: token));
    }

    private const string DeliverySnapshot = """
        function Get-CleanupCache {
            foreach ($job in Get-DeliveryOptimizationStatus -ErrorAction Stop) {
                if ($job.IsPinned -eq $false -and $job.Status.ToString() -in @('Complete', 'Caching') -and $job.FileSizeInCache -gt 0) {
                    [pscustomobject]@{
                        Id = [string]$job.FileId
                        Bytes = [long]$job.FileSizeInCache
                        Signature = "$($job.Status):$($job.FileSize):$($job.TotalBytesDownloaded):$($job.ExpireOn)"
                    }
                }
            }
        }
        """;

    private const string PendingServicing = """
        $pending = (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') -or
                   (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\PackagesPending') -or
                   (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired')
        if ($pending) { exit 3010 }
        if (Get-Process -Name dism,dismhost -ErrorAction SilentlyContinue) { exit 1618 }
        """;

    // Temporary and update files may still be in use by an installer for a while; caches are rebuilt on demand.
    internal static DateTime CutoffFor(CleanupCategory category) =>
        category is CleanupCategory.ShaderCache ? DateTime.MaxValue : DateTime.UtcNow.AddDays(-1);

    internal async Task<CleanupPreview> ScanAsync(CleanupScope scope, CleanupCategory category, CancellationToken token)
    {
        if (category == CleanupCategory.DeliveryOptimization) return await ScanDeliveryAsync(token).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var roots = scope.Roots(category);
            var preview = ScanFiles(roots, CutoffFor(category), token);
            if (roots.Length == 0) preview.Counts.Skip(CleanupReason.Unsafe);
            return preview;
        }, token).ConfigureAwait(false);
    }

    internal static IReadOnlyList<CleanupVolume> ReadVolumes()
    {
        var volumes = new List<CleanupVolume>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed) continue;
                var capacity = drive.TotalSize;
                if (capacity > 0) volumes.Add(new(drive.Name, capacity, Math.Clamp(drive.TotalFreeSpace, 0, capacity)));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return volumes;
    }

    internal async Task<CleanupResult> CleanAsync(CleanupScope original, CleanupCategory category, CleanupPreview preview)
    {
        // File cleanup always runs under the process identity and never crosses the UAC boundary.
        var current = CleanupScope.Current();
        if (current != original)
            return new(CleanupActionStatus.Skipped, new(), "IdentityChanged");
        if (category == CleanupCategory.DeliveryOptimization) return await CleanDeliveryAsync(preview).ConfigureAwait(false);

        return await Task.Run(() => CleanFiles(current.Roots(category), preview.Roots, CutoffFor(category)))
            .ConfigureAwait(false);
    }

    internal static CleanupPreview ScanFiles(IEnumerable<string> roots, DateTime cutoff, CancellationToken token)
    {
        var counts = new CleanupCounts();
        // A folder that was never created (another GPU vendor, an unused tool) is not something that was skipped.
        var scanned = roots.Where(Path.Exists)
            .Select(root => new CleanupRoot(root, CleanupFiles.Scan(root, cutoff, counts, token))).ToArray();
        long? total = scanned.SelectMany(root => root.Files).Sum(file => file.Stamp.Length);
        if (total == 0 && (counts.Failed > 0 || counts.Skipped.Keys.Any(reason =>
                reason is CleanupReason.Unsafe or CleanupReason.Inaccessible or CleanupReason.Locked)))
            total = null;
        return new(scanned, counts, total);
    }

    /// <summary>The only way a scanned file is deleted: nothing outside <paramref name="allowed"/> is touched.</summary>
    internal static CleanupResult CleanFiles(IEnumerable<string> allowed, IReadOnlyList<CleanupRoot> roots, DateTime cutoff)
    {
        var allowedRoots = allowed.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var total = new CleanupCounts();
        foreach (var root in roots)
        {
            if (!allowedRoots.Contains(root.Path))
                return new CleanupResult(CleanupActionStatus.Skipped, total, "IdentityChanged");
            total.Add(CleanupFiles.Clean(root.Path, root.Files, cutoff));
        }
        return ToResult(total);
    }

    private async Task<CleanupPreview> ScanDeliveryAsync(CancellationToken token)
    {
        var result = await _run(DeliverySnapshot + "\n" +
            "ConvertTo-Json -InputObject @(Get-CleanupCache) -Compress" + PowerShellService.AsciiJson, false, token)
            .ConfigureAwait(false);
        var counts = new CleanupCounts();
        if (result.Success)
        {
            try
            {
                var entries = JsonSerializer.Deserialize<DeliveryCacheEntry[]>(result.Output);
                if (entries is not null && entries.All(IsValidEntry))
                    return new([], counts, null, entries.DistinctBy(entry => entry.Id, StringComparer.OrdinalIgnoreCase).ToArray());
            }
            catch (JsonException) { }
        }
        counts.Skip(CleanupReason.Inaccessible);
        return new([], counts);
    }

    private static bool IsValidEntry(DeliveryCacheEntry entry) =>
        entry is { Bytes: > 0, Signature.Length: > 0, Id.Length: > 0 and <= 256 } && CacheId().IsMatch(entry.Id);

    private async Task<CleanupResult> CleanDeliveryAsync(CleanupPreview preview)
    {
        if (preview.Cache is not { Count: > 0 } entries || !entries.All(IsValidEntry))
            return new(CleanupActionStatus.Skipped, new(), "NoPreview");

        var json = PowerShellService.Literal(JsonSerializer.Serialize(entries));
        var result = await _run($$"""
            {{DeliverySnapshot}}
            $expected = @(ConvertFrom-Json -InputObject {{json}})
            $actual = @{}
            foreach ($entry in @(Get-CleanupCache)) { $actual[$entry.Id] = $entry }
            $attempted = [System.Collections.Generic.List[string]]::new()
            $counts = @{ Completed = 0; Changed = 0; Failed = 0 }
            foreach ($entry in $expected) {
                $now = $actual[$entry.Id]
                if ($null -eq $now -or $entry.Bytes -ne $now.Bytes -or $entry.Signature -cne $now.Signature) {
                    $counts.Changed++
                    continue
                }
                try {
                    {{DeliveryDeleteCommand}} -FileId $entry.Id -Force -ErrorAction Stop | Out-Null
                    $attempted.Add($entry.Id)
                } catch { $counts.Failed++ }
            }
            $remaining = @{}
            foreach ($entry in Get-DeliveryOptimizationStatus -ErrorAction Stop) {
                if ($entry.FileSizeInCache -gt 0) { $remaining[[string]$entry.FileId] = $true }
            }
            foreach ($id in $attempted) {
                if ($remaining.ContainsKey($id)) { $counts.Failed++ } else { $counts.Completed++ }
            }
            $counts | ConvertTo-Json -Compress
            """, true, CancellationToken.None).ConfigureAwait(false);
        if (result.ExitCode == 1223) return new(CleanupActionStatus.Skipped, new(), "ElevationDeclined");
        if (result.Success)
        {
            try
            {
                var summary = JsonSerializer.Deserialize<DeliveryResult>(result.Output);
                if (summary is { Completed: >= 0, Failed: >= 0, Changed: >= 0 } &&
                    (long)summary.Completed + summary.Failed + summary.Changed == entries.Count)
                {
                    var counts = new CleanupCounts { Completed = summary.Completed, Failed = summary.Failed };
                    if (summary.Changed > 0) counts.Skipped[CleanupReason.Changed] = summary.Changed;
                    return ToResult(counts);
                }
            }
            catch (JsonException) { }
        }
        return new(CleanupActionStatus.Failed, new() { Failed = 1 }, "CacheFailed");
    }

    internal static CleanupResult ToResult(CleanupCounts counts) => new(
        counts.Failed > 0 ? CleanupActionStatus.Failed :
        counts.Completed > 0 ? CleanupActionStatus.Completed : CleanupActionStatus.Skipped, counts);

    internal async Task<ComponentReport> RunComponentsAsync(bool clean)
    {
        var args = clean ? ComponentCleanupArguments : ComponentAnalysisArguments;
        var verify = clean ? $$"""
            if ($operationExitCode -eq 0) {
                Write-Output 'Post-cleanup component store analysis:'
                & $dism {{ComponentAnalysisArguments}} /English /NoRestart
                Write-Output "TWEAKHUB_VERIFY_EXIT=$LASTEXITCODE"
            }
            """ : string.Empty;
        var script = $$"""
            {{PendingServicing}}
            $dism = Join-Path $env:windir 'System32\dism.exe'
            & $dism {{args}} /English /NoRestart
            $operationExitCode = $LASTEXITCODE
            {{verify}}
            exit $operationExitCode
            """;
        // Once started, allow DISM to finish. A PowerShell timeout or cancellation would terminate its process tree.
        var result = await _run(script, true, CancellationToken.None).ConfigureAwait(false);
        var status = result.ExitCode switch
        {
            3010 or 1641 => CleanupActionStatus.RestartRequired,
            1618 or 1223 => CleanupActionStatus.Skipped,
            _ when result.Success && !string.IsNullOrWhiteSpace(result.Output) => CleanupActionStatus.Completed,
            _ => CleanupActionStatus.Failed
        };
        bool? recommended = null;
        int? packages = null;
        var verification = ComponentVerification().Match(result.Output);
        var verified = verification.Success && verification.Groups[1].Value == "0";
        var detail = result.ExitCode switch
        {
            1618 => "ServicingBusy",
            1223 => "ElevationDeclined",
            _ when clean && status == CleanupActionStatus.Completed && !verified => "ComponentVerificationFailed",
            _ => null
        };
        var originalOutput = DismProgress().Replace(ComponentVerification().Replace(result.Output, string.Empty), string.Empty);
        var output = string.Join(Environment.NewLine, new[] { originalOutput, result.Error }.Where(value => value.Length > 0)).Trim();
        if (status == CleanupActionStatus.Completed && (!clean || verified))
        {
            var flag = DismRecommendation().Match(output);
            if (flag.Success) recommended = string.Equals(flag.Groups[1].Value, "yes", StringComparison.OrdinalIgnoreCase);
            var count = DismPackages().Match(output);
            if (count.Success && int.TryParse(count.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value)) packages = value;
        }
        return new(status, output, recommended, packages, detail);
    }

    [GeneratedRegex(@"\A[A-Za-z0-9._{}-]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex CacheId();

    [GeneratedRegex(@"^[ \t]*Component Store Cleanup Recommended[ \t]*:[ \t]*(yes|no)[ \t]*\r?$",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DismRecommendation();

    [GeneratedRegex(@"^[ \t]*Number of Reclaimable Packages[ \t]*:[ \t]*([0-9]+)[ \t]*\r?$",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DismPackages();

    // Redirected, DISM prints every step of its progress bar on a new line: "[=====   49.1%   ]".
    [GeneratedRegex(@"^[ \t]*\[[= ]*[0-9.]+%[= ]*\][ \t]*[\r\n]*", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex DismProgress();

    [GeneratedRegex(@"^TWEAKHUB_VERIFY_EXIT=(-?[0-9]+)\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ComponentVerification();

    private sealed record DeliveryResult(int Completed, int Failed, int Changed);
}

internal sealed record CleanupScope(string Identity, string? UserLocal, string Windows)
{
    internal static CleanupScope Current()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return FromPaths(identity.User?.Value ?? string.Empty, profile, local, windows);
    }

    internal static CleanupScope FromPaths(string sid, string profile, string local, string windows)
    {
        var expected = Path.Combine(profile, "AppData", "Local");
        var verified = sid.Length > 0 && Path.IsPathFullyQualified(profile) &&
            string.Equals(Path.TrimEndingDirectorySeparator(local), expected, StringComparison.OrdinalIgnoreCase);
        return new(sid, verified ? expected : null, windows);
    }

    internal string[] Roots(CleanupCategory category) => category switch
    {
        CleanupCategory.UserTemp when UserLocal is not null => [Path.Combine(UserLocal, "Temp")],
        CleanupCategory.WindowsTemp when Path.IsPathFullyQualified(Windows) => [Path.Combine(Windows, "Temp")],
        CleanupCategory.WindowsUpdate when Path.IsPathFullyQualified(Windows) =>
            [Path.Combine(Windows, @"SoftwareDistribution\Download")],
        CleanupCategory.ShaderCache when UserLocal is not null =>
        [
            Path.Combine(UserLocal, "D3DSCache"),
            Path.Combine(UserLocal, @"AMD\DxCache"),
            Path.Combine(UserLocal, @"AMD\DxcCache"),
            Path.Combine(UserLocal, @"AMD\DX9Cache"),
            Path.Combine(UserLocal, @"AMD\VkCache"),
            Path.Combine(UserLocal, @"AMD\GLCache"),
            Path.Combine(UserLocal, @"AMD\OglCache"),
            Path.Combine(UserLocal, @"NVIDIA\DXCache"),
            Path.Combine(UserLocal, @"NVIDIA\GLCache"),
            Path.Combine(UserLocal, @"Intel\ShaderCache"),
            .. SteamShaderCaches()
        ],
        _ => []
    };

    /// <summary>steamapps\shadercache of every Steam library. Steam writes the list in libraryfolders.vdf.</summary>
    private static IEnumerable<string> SteamShaderCaches()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        if (key?.GetValue("SteamPath") is not string steam || !Path.IsPathFullyQualified(steam)) return [];
        string[] libraries = [steam];
        try { libraries = [steam, .. SteamLibraries(File.ReadAllText(Path.Combine(steam, @"steamapps\libraryfolders.vdf")))]; }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return libraries.Select(library => Path.GetFullPath(Path.Combine(library, @"steamapps\shadercache")))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    internal static IEnumerable<string> SteamLibraries(string vdf) => Regex.Matches(vdf, "\"path\"\\s+\"([^\"]+)\"")
        .Select(match => match.Groups[1].Value.Replace(@"\\", @"\")).Where(Path.IsPathFullyQualified);

    internal Dictionary<string, long> FreeSpace(bool includeAllFixedVolumes = false)
    {
        var affected = CleanupService.Categories.SelectMany(Roots).Select(Path.GetPathRoot).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return CleanupService.ReadVolumes().Where(volume => includeAllFixedVolumes || affected.Contains(volume.Name))
            .ToDictionary(volume => volume.Name, volume => volume.Free, StringComparer.OrdinalIgnoreCase);
    }

    internal Dictionary<string, long> FreeSpaceForComponents()
    {
        var root = Path.GetPathRoot(Windows);
        return FreeSpace().Where(item => string.Equals(item.Key, root, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(StringComparer.OrdinalIgnoreCase);
    }
}
