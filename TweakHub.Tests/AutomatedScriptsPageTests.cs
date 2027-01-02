using NUnit.Framework;
using System.Diagnostics;
using System.IO;
using TweakHub.Models;
using TweakHub.Services;
using TweakHub.Views;

namespace TweakHub.Tests;

public class AutomatedScriptsPageTests
{
    // netsh always ends with this one refusal on current Windows; anything else is a real failure.
    [TestCase("'Resetting Global, OK!'; $refused", 1, true)]
    [TestCase("$refused; $refused", 1, false)]
    [TestCase("'The requested operation requires elevation.'", 1, false)]
    [TestCase("'Resetting Global, OK!'", 0, true)]
    public async Task NetworkResetToleratesOnlyTheOneProtectedSetting(string output, int exitCode, bool succeeds)
    {
        var body = BuiltInScripts.Body("network-reset").Replace("ipconfig.exe", "Fake-Ipconfig").Replace("netsh.exe", "Fake-Netsh");
        Assert.That(body, Does.Not.Contain(".exe"), "Nothing may touch the real network");
        var fakes = "function Fake-Ipconfig { $global:LASTEXITCODE = 0 }\n"
            + "function Fake-Netsh { if ($args -contains 'winsock') { $global:LASTEXITCODE = 0; return }\n"
            + "  $refused = (New-Object ComponentModel.Win32Exception 5).Message + '.'\n"
            + $"  {output}; $global:LASTEXITCODE = {exitCode} }}\n";

        var result = await PowerShellService.Instance.ExecuteScriptAsync(fakes + body);

        Assert.That(result.Success, Is.EqualTo(succeeds), result.Output + result.Error);
    }

    [Test]
    public async Task RejectsOverlappingPlaybooksAndReleasesAfterFailure()
    {
        var work = new TaskCompletionSource();
        var active = AutomatedScriptsPage.RunExclusivePlaybookAsync(() => work.Task, () => throw new AssertionException("first run was blocked"));
        var rejected = false;
        await AutomatedScriptsPage.RunExclusivePlaybookAsync(() => throw new AssertionException("second run started"), () =>
        {
            rejected = true;
            return Task.CompletedTask;
        });
        Assert.That(rejected, Is.True);
        work.SetException(new IOException("step failed"));
        try
        {
            await active;
            Assert.Fail("Expected the first run to fail");
        }
        catch (IOException ex) { Assert.That(ex.Message, Is.EqualTo("step failed")); }
        await AutomatedScriptsPage.RunExclusivePlaybookAsync(() => Task.CompletedTask, () => throw new AssertionException("guard was not released"));
    }

    [Test]
    public async Task LogFailurePreservesCompletedSteps()
    {
        var data = Directory.CreateTempSubdirectory("TweakHubPlaybookLog-");
        try
        {
            File.WriteAllText(Path.Combine(data.FullName, "Logs"), "blocks directory creation");
            var result = await PlaybookService.SaveRunResultAsync(data.FullName, "Setup", 2, 2, ["[OK] first", "[OK] second"]);
            Assert.That(result.Success, Is.True);
            Assert.That(result.Completed, Is.EqualTo(2));
            Assert.That(result.LogPath, Is.Empty);
            Assert.That(result.LogError, Is.Not.Null.And.Not.Empty);
        }
        finally { data.Delete(true); }
    }

    [Test]
    public void BuiltInScriptPreviewRemovesExplanatoryCommentsWithoutChangingTheBody()
    {
        var body = BuiltInScripts.Body("temp-cleanup");
        var preview = BuiltInScripts.Preview("temp-cleanup");

        Assert.Multiple(() =>
        {
            Assert.That(body, Does.Contain("# Only files untouched"));
            Assert.That(preview, Does.Not.Contain("# Only files untouched").And.Not.Contain("# Never follow junctions"));
            Assert.That(preview, Does.Contain("ReparsePoint").And.Contain("Delete-DeliveryOptimizationCache"));
            Assert.That(BuiltInScripts.Body("temp-cleanup"), Is.EqualTo(body));
        });
    }

    [Test]
    public void BuiltInScriptsContainRequestedCommands()
    {
        Assert.Multiple(() =>
        {
            Assert.That(BuiltInScripts.Body("ctt-winutil"),
                Is.EqualTo("irm https://christitus.com/win | iex"));
            Assert.That(ThirdPartyScriptService.WinUtil.Author, Is.EqualTo("Chris Titus Tech"));
            Assert.That(BuiltInScripts.Body("gaming-runtimes"),
                Does.Contain("Microsoft.VCRedist.2015+.x64").And.Contain("Microsoft.DirectX")
                    .And.Contain("CreativeTechnology.OpenAL").And.Contain("Nvidia.PhysX").And.Contain("Microsoft.XNARedist"));
            Assert.That(BuiltInScripts.Body("dotnet-developer-setup"),
                Does.Contain("Microsoft.DotNet.SDK.10").And.Contain("Microsoft.VisualStudio.2022.Community")
                    .And.Contain("Microsoft.VisualStudio.Workload.ManagedDesktop").And.Contain("Git.Git"));
            Assert.That(BuiltInScripts.Body("change-local-password"),
                Does.Contain("Get-LocalUser").And.Contain("net.exe user").And.Contain("Read-Host"));
            var interactive = AutomatedScriptsPage.CreateInteractivePowerShellStartInfo("Write-Output ok", true);
            Assert.That(interactive.UseShellExecute, Is.True);
            Assert.That(interactive.Verb, Is.EqualTo("runas"));
            Assert.That(interactive.WindowStyle, Is.EqualTo(ProcessWindowStyle.Normal));
            Assert.That(interactive.Arguments, Does.Not.Contain("-WindowStyle Hidden").And.Not.Contain("-NonInteractive"));
            Assert.That(BuiltInScripts.Body("dism-sfc-chkdsk"),
                Does.Contain("RestoreHealth").And.Contain("sfc.exe").And.Contain("chkdsk.exe"));
            Assert.That(BuiltInScripts.Body("component-cleanup"),
                Does.Contain("StartComponentCleanup"));
            Assert.That(BuiltInScripts.Body("temp-cleanup"),
                Does.Contain("ReparsePoint").And.Contain("AddDays(-1)").And.Contain("Delete-DeliveryOptimizationCache")
                    .And.StartWith($"$userTemp = '{Path.GetTempPath()}'"), "The elevated script cleans the caller's temp folder");
            Assert.That(BuiltInScripts.Body("network-reset"),
                Does.Contain("winsock reset").And.Contain("int ip reset"));
            Assert.That(BuiltInScripts.Body("windows-update-reset"),
                Does.Contain("SoftwareDistribution").And.Contain("catroot2"));
            Assert.That(BuiltInScripts.Body("winget"),
                Does.Contain("Repair-WinGetPackageManager").And.Contain("VERIFIED:"));
            Assert.That(BuiltInScripts.Body("microsoft-store-repair"),
                Does.Contain("Reset-AppxPackage").And.Contain("VERIFIED:").And.Contain("Source:"));
            Assert.That(BuiltInScripts.Body("gaming-services-repair"),
                Does.Contain("https://aka.ms/GamingRepairTool").And.Contain("Get-AuthenticodeSignature")
                    .And.Contain("VERIFIED:").And.Contain("Source:"));
            Assert.That(BuiltInScripts.Body("print-spooler-repair"),
                Does.Contain("Spooler").And.Contain("PRINTERS").And.Contain("VERIFIED:"));
            Assert.That(BuiltInScripts.Body("onedrive-repair"),
                Does.Contain("/reset").And.Contain("VERIFIED:"));
            Assert.That(BuiltInScripts.Body("wsl-setup"),
                Does.Contain("VirtualMachinePlatform").And.Contain("Ubuntu").And.Contain("VERIFIED:"));
            Assert.That(BuiltInScripts.Body("empty-standby-list"),
                Does.Contain("RAMMap").And.Contain("-Et"));
            Assert.That(BuiltInScripts.Body("adobe-hosts-block"),
                Does.Contain("TweakHub Adobe block START"));
            Assert.That(BuiltInScripts.Body("adobe-hosts-unblock"),
                Does.Contain("TweakHub Adobe block START"));
            Assert.That(BuiltInScripts.Body("shader-cache-cleanup"),
                Does.Contain("D3DSCache").And.Contain(@"AMD\DxcCache").And.Contain(@"NVIDIA\DXCache").And.Contain("ReparsePoint")
                    .And.Not.Contain("Prefetch").And.Not.Contain("SoftwareDistribution"));
            Assert.That(BuiltInScripts.Body("driver-backup"),
                Does.StartWith($"$destination = '{BuiltInScripts.DriverBackupPath}'")
                    .And.Contain("/export-driver *").And.Contain("VERIFIED:"), "The backup goes to the caller's data folder");
        });
    }

    [Test]
    public async Task NewMaintenanceScriptsParseWithoutExecutingThem()
    {
        foreach (var id in new[] { "shader-cache-cleanup", "driver-backup", "driver-restore" })
        {
            var parseOnly = "$tokens = $null; $errors = $null; [System.Management.Automation.Language.Parser]::ParseInput("
                + PowerShellService.Literal(BuiltInScripts.Body(id)) + ", [ref]$tokens, [ref]$errors) | Out-Null; if ($errors.Count) { $errors | Out-String | Write-Error; exit 1 }";
            var result = await PowerShellService.Instance.ExecuteScriptAsync(parseOnly);
            Assert.That(result.Success, Is.True, $"{id}: {result.Error}");
        }
    }

    [Test]
    public void OnlyRevertedTweaksTheUserAppliedAreOfferedForReapply()
    {
        PerformanceTweak Tweak(bool enabled, bool partial = false, string unavailable = "", bool gone = false) =>
            new() { IsEnabled = enabled, IsPartiallyApplied = partial, IsPartiallyReverted = gone, UnavailableReason = unavailable };
        Assert.Multiple(() =>
        {
            Assert.That(TweakService.IsReverted(Tweak(false), true, _ => true), Is.True, "applied by the user, now off");
            Assert.That(TweakService.IsReverted(Tweak(false), false, _ => true), Is.False, "backup from the Backup button only");
            Assert.That(TweakService.IsReverted(Tweak(true), true, _ => true), Is.False, "still in effect");
            Assert.That(TweakService.IsReverted(Tweak(false), true, _ => false), Is.False, "already restored");
            Assert.That(TweakService.IsReverted(Tweak(false, partial: true), true, _ => true), Is.False, "half applied, but nothing TweakHub wrote is gone");
            Assert.That(TweakService.IsReverted(Tweak(false, partial: true, gone: true), true, _ => true), Is.True, "only part of it was changed");
            Assert.That(TweakService.IsReverted(Tweak(false, partial: true, gone: true), false, _ => true), Is.False, "partial, never applied by the user");
            Assert.That(TweakService.IsReverted(Tweak(false, unavailable: "no adapter"), true, _ => true), Is.False, "cannot be reapplied here");
        });
    }

    [Test]
    public void AppliedMarkerIsAddedAndRemovedPerTweak()
    {
        var original = TweakService.AppliedTweaksPath;
        var directory = Path.Combine(Path.GetTempPath(), $"TweakHubTests-{Guid.NewGuid():N}");
        TweakService.AppliedTweaksPath = Path.Combine(directory, "applied-tweaks.json");
        try
        {
            TweakService.MarkApplied("a", true);
            TweakService.MarkApplied("b", true);
            TweakService.MarkApplied("a", false);
            Assert.That(File.ReadAllText(TweakService.AppliedTweaksPath), Does.Contain("\"b\"").And.Not.Contain("\"a\""));
        }
        finally
        {
            TweakService.AppliedTweaksPath = original;
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task CustomScriptsReceivePortablePathsAndMissingExecutablesFail()
    {
        var context = PowerShellService.BuildScriptContext("Write-Output ok");
        Assert.That(context, Does.Contain("TWEAKHUB_ROOT").And.Contain("TWEAKHUB_APPS").And.Contain("Set-Location"));

        var missingName = $"missing-{Guid.NewGuid():N}.exe";
        var result = await PowerShellService.Instance.ExecuteCustomScriptAsync(new CustomScript
        {
            Name = "Missing portable app",
            Content = $"& (Join-Path $env:TWEAKHUB_APPS '{missingName}')"
        });
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(string.Concat(result.Error.Where(character => !char.IsWhiteSpace(character))), Does.Contain(missingName));
        });
    }

    [Test]
    public async Task PlaybookExecutionStopsOnFirstFailureAndPreservesOrder()
    {
        var steps = new[]
        {
            new PlaybookStep { Id = "one", Name = "One" },
            new PlaybookStep { Id = "two", Name = "Two" },
            new PlaybookStep { Id = "three", Name = "Three" }
        };
        var visited = new List<string>();
        var completed = await PlaybookService.RunSequentiallyAsync(steps, step =>
        {
            visited.Add(step.Id);
            return Task.FromResult(step.Id != "two");
        });
        Assert.Multiple(() =>
        {
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(visited, Is.EqualTo(new[] { "one", "two" }));
        });
    }

    [Test]
    public void PlaybookPreflightFlagsMissingReferencesInvalidWingetAndEmptySteps()
    {
        var broken = PlaybookService.Instance.Preflight(new Playbook
        {
            Name = "Broken",
            Steps =
            [
                new() { Type = PlaybookStepType.Tweak, ReferenceId = "builtin:not-a-real-tweak", Name = "Missing tweak" },
                new() { Type = PlaybookStepType.Script, ReferenceId = "not-on-this-pc", Name = "Missing script" },
                new() { Type = PlaybookStepType.Winget, WingetId = "not a winget id", Name = "Bad winget" }
            ]
        });
        Assert.Multiple(() =>
        {
            Assert.That(broken.CanRun, Is.False);
            Assert.That(broken.Errors, Has.Count.EqualTo(3));
        });

        var empty = PlaybookService.Instance.Preflight(new Playbook { Name = "Empty" });
        Assert.Multiple(() =>
        {
            Assert.That(empty.CanRun, Is.False);
            Assert.That(empty.Errors, Has.Count.EqualTo(1));
        });

        var valid = PlaybookService.Instance.Preflight(new Playbook
        {
            Name = "Valid",
            Steps =
            [
                new() { Type = PlaybookStepType.Tweak, ReferenceId = "builtin:cpu_priority_separation", Name = "CPU priority" },
                new() { Type = PlaybookStepType.Winget, WingetId = "Microsoft.PowerToys", Name = "PowerToys" }
            ]
        });
        Assert.Multiple(() =>
        {
            Assert.That(valid.CanRun, Is.True);
            Assert.That(valid.Errors, Is.Empty);
            Assert.That(valid.Lines, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public async Task IncompatibleBuildIsExplainedInPreviewAndBlocksTheSelectedRunBeforeAnyStep()
    {
        var tweaks = TweakService.Instance;
        if (tweaks.TweakCategories.Count == 0) tweaks.LoadTweaks();
        var tweak = tweaks.TweakCategories.SelectMany(category => category.Tweaks)
            .Single(item => item.Id == "cpu_priority_separation");
        var original = tweak.Applicability;
        tweak.Applicability = new(int.MaxValue, int.MaxValue);
        try
        {
            var playbook = new Playbook
            {
                Id = "unsupported-build",
                Name = "Unsupported build",
                Steps =
                [
                    new() { Id = "first", Type = PlaybookStepType.Device, ReferenceId = "missing-test-device",
                        Name = "Earlier step", Data = "missing-test-class", TargetEnabled = true },
                    new() { Id = "second", Type = PlaybookStepType.Tweak, ReferenceId = "builtin:cpu_priority_separation",
                        Name = "Blocked step", TargetEnabled = true }
                ]
            };

            var preview = await PlaybookService.Instance.PreviewAsync(playbook);
            Assert.That(preview.Steps[1].State, Is.EqualTo(PlaybookPreviewState.Unavailable));
            Assert.That(preview.Steps[1].Detail, Is.EqualTo(TweakHub.Localization.L.Get("Tweaks:WindowsBuildUnavailable")));
            Assert.That(PlaybookService.Instance.Preflight(PlaybookService.SelectSteps(playbook, "10")!).CanRun, Is.True);

            var result = await PlaybookService.Instance.ExecuteAsync(playbook, new UnexpectedStep());
            Assert.That(result.Success, Is.False);
            Assert.That(result.Completed, Is.Zero);
            Assert.That(result.Details, Does.Contain("Blocked step").And.Contain(preview.Steps[1].Detail));
        }
        finally { tweak.Applicability = original; }
    }

    private sealed class UnexpectedStep : IProgress<string>
    {
        public void Report(string value) => Assert.Fail($"Preflight allowed execution of {value}.");
    }

    [Test]
    public void StructurallyValidPlaybookPreservesUnavailableReferences()
    {
        var playbook = new Playbook
        {
            Id = "portable",
            Name = "Portable setup",
            Steps = [new() { Id = "missing", Type = PlaybookStepType.Script, Name = "Optional app", ReferenceId = "not-on-this-pc" }]
        };
        Assert.DoesNotThrow(() => UserDataService.ValidatePlaybook(playbook));
    }

    [Test]
    public async Task RemovingWindowsAiPreservesOtherSettingsPagePolicies()
    {
        var body = PowerShellService.Literal(BuiltInScripts.Body("remove-windows-ai"));
        var command = $$"""
            $ast = [System.Management.Automation.Language.Parser]::ParseInput({{body}}, [ref]$null, [ref]$null)
            Invoke-Expression $ast.Find({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-AiSettingsVisibility' }, $true).Extent.Text
            $inputs = @($null, 'hide:windowsupdate;about', 'HIDE:about;AiComponents', 'showonly:aicomponents;about', 'showonly:aicomponents', 'showonly:about', 'unrecognized:about', 1)
            $results = @(foreach ($current in $inputs) { Get-AiSettingsVisibility $current })
            ConvertTo-Json -InputObject $results -Compress
            """;
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = SystemTools.PowerShell,
            Arguments = "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(command)),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        })!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await process.WaitForExitAsync(timeout.Token);
        Assert.That(process.ExitCode, Is.Zero, await error);
        var actual = System.Text.Json.JsonSerializer.Deserialize<string?[]>(await output);
        Assert.That(actual, Is.EqualTo(new[]
        {
            "hide:aicomponents", "hide:windowsupdate;about;aicomponents", "HIDE:about;AiComponents",
            "showonly:about", null, "showonly:about", null, null
        }));
    }

    [Test]
    public void BuiltInPowerShellParses()
    {
        foreach (var id in new[]
        {
            "ctt-winutil", "gaming-runtimes", "dotnet-developer-setup", "change-local-password",
            "dism-sfc-chkdsk", "component-cleanup", "network-reset", "network-services-repair", "network-services-undo", "windows-update-reset",
            "winget", "microsoft-store-repair", "gaming-services-repair", "print-spooler-repair",
            "onedrive-repair", "wsl-setup", "vmp-disable", "vmp-enable", "empty-standby-list", "remove-windows-ai",
            "adobe-hosts-block", "adobe-hosts-unblock", "battery-health"
        })
        {
            var path = Path.Combine(Path.GetTempPath(), $"TweakHub-{Guid.NewGuid():N}.ps1");
            try
            {
                File.WriteAllText(path, BuiltInScripts.Body(id));
                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -Command \"$tokens=$null; $errors=$null; [System.Management.Automation.Language.Parser]::ParseFile('{path.Replace("'", "''")}', [ref]$tokens, [ref]$errors) | Out-Null; if ($errors.Count) {{ $errors | Out-String | Write-Error; exit 1 }}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                })!;
                process.WaitForExit();
                Assert.That(process.ExitCode, Is.Zero, $"PowerShell syntax error in {id}");
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
