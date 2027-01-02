using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Windows.Controls;
using System.Windows.Input;
using NUnit.Framework;
using TweakHub.Models;
using TweakHub.Services;
using TweakHub.Views;

namespace TweakHub.Tests;

public class ShortcutServiceTests
{
    [TestCase(false, false, 1, false)]
    [TestCase(true, false, 2, false)]
    [TestCase(true, true, 2, true)]
    public async Task SecurityToolInstallationRequiresBothConfirmations(bool first, bool second, int count, bool expected)
    {
        var asked = new List<bool>();
        var accepted = await SecurityToolInstaller.ConfirmInstallationAsync(final =>
        {
            asked.Add(final);
            return Task.FromResult(final ? second : first);
        });
        Assert.That(asked, Is.EqualTo(new[] { false, true }.Take(count)));
        Assert.That(accepted, Is.EqualTo(expected));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CancellingEitherSecurityToolDialogSkipsAcquisitionAndLaunch(bool second)
    {
        var calls = new List<string>();
        var steps = ManagedSteps(calls) with { Confirm = final => Task.FromResult(second && !final) };
        await new SecurityToolInstaller.InstallFlow().RunAsync(steps);
        Assert.That(calls, Is.EqualTo(new[] { "detect" }));
    }

    [TestCase("node unavailable", "ManagedNodeMissing", false)]
    [TestCase("network unavailable", "InstallerDownloadFailed", false)]
    [TestCase("package verification failed", "InstallerDownloadFailed", false)]
    [TestCase("permission declined", "ManagedUacCancelled", true)]
    [TestCase("setup failed", "ManagedInstallFailed", true)]
    public async Task SecurityToolFailuresReportTheStageWithoutOpeningTheTool(string failure, string key, bool reachesInstall)
    {
        var calls = new List<string>();
        var steps = ManagedSteps(calls);
        switch (failure)
        {
            case "node unavailable":
                steps = steps with { Acquire = () => Task.FromResult<string?>(null), AcquisitionError = "ManagedNodeMissing" };
                break;
            case "network unavailable":
                steps = steps with { Acquire = () => throw new HttpRequestException() };
                break;
            case "package verification failed":
                steps = steps with { Acquire = () => throw new InvalidDataException() };
                break;
            case "permission declined":
                steps = steps with { Install = _ => throw new Win32Exception(1223) };
                break;
            case "setup failed":
                steps = steps with { Install = _ => Task.FromResult<string?>(null) };
                break;
        }

        await new SecurityToolInstaller.InstallFlow().RunAsync(steps);
        var expected = new List<string> { "detect", "confirm", "confirm final" };
        if (reachesInstall) expected.Add("acquire");
        expected.Add(key);
        Assert.That(calls, Is.EqualTo(expected));
    }

    [Test]
    public async Task SecurityToolShowsWingetWaitMessageAndStopsBeforeInstallation()
    {
        var calls = new List<string>();
        var steps = ManagedSteps(calls) with { Acquire = () => throw new WingetWaitException("WingetWaitStopped") };
        await new SecurityToolInstaller.InstallFlow().RunAsync(steps);
        Assert.That(calls, Is.EqualTo(new[] { "detect", "confirm", "confirm final", "WingetWaitStopped" }));
    }

    [Test]
    public async Task SecurityToolRemainsAvailableToOpenAfterAnInitialLaunchFailure()
    {
        var calls = new List<string>();
        string? installed = null;
        var flow = new SecurityToolInstaller.InstallFlow();
        var steps = ManagedSteps(calls);
        await flow.RunAsync(steps with
        {
            UpdateInventory = path => installed = path,
            Open = _ => throw new Win32Exception(1223)
        });
        Assert.That(installed, Is.EqualTo("tool.exe"));
        Assert.That(calls, Is.EqualTo(new[] { "detect", "confirm", "confirm final", "acquire", "install", "ManagedOpenFailed" }));

        calls.Clear();
        await flow.RunAsync(steps with { FindInstalled = () => Task.FromResult(installed) });
        Assert.That(calls, Is.EqualTo(new[] { "ready", "open", "complete" }));
    }

    [Test]
    public async Task RepeatedClickDuringSecurityToolInstallationStartsOnlyOneOperation()
    {
        var calls = new List<string>();
        var finalConfirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var steps = ManagedSteps(calls) with { Confirm = final => final ? finalConfirmation.Task : Task.FromResult(true) };
        var flow = new SecurityToolInstaller.InstallFlow();
        var firstClick = flow.RunAsync(steps);
        var duplicate = flow.RunAsync(steps);
        var ignored = duplicate.IsCompletedSuccessfully;
        finalConfirmation.SetResult(true);
        await Task.WhenAll(firstClick, duplicate);
        Assert.That(ignored, Is.True);
        Assert.That(calls, Is.EqualTo(new[] { "detect", "acquire", "install", "ready", "open", "complete" }));
    }

    private static SecurityToolInstaller.InstallSteps ManagedSteps(List<string> calls) => new(
        () =>
        {
            calls.Add("detect");
            return Task.FromResult<string?>(null);
        },
        final =>
        {
            calls.Add(final ? "confirm final" : "confirm");
            return Task.FromResult(true);
        },
        () =>
        {
            calls.Add("acquire");
            return Task.FromResult<string?>("package");
        },
        _ =>
        {
            calls.Add("install");
            return Task.FromResult<string?>("tool.exe");
        },
        _ => calls.Add("ready"),
        _ =>
        {
            calls.Add("open");
            return true;
        },
        "InstallerDownloadFailed",
        key =>
        {
            calls.Add(key ?? "complete");
            return Task.CompletedTask;
        });

    [Test]
    public void CustomCatalogLinksDoNotOptInToManagedInstallation()
    {
        Assert.That(SecurityToolInstaller.IsTorlink(new ExternalTool { IsCustom = true, DownloadUrl = SecurityToolInstaller.TorlinkUrl }), Is.False);
        Assert.That(SecurityToolInstaller.IsWiretap(new ExternalTool { IsCustom = true, DownloadUrl = SecurityToolInstaller.WiretapUrl }), Is.False);
    }

    [Test]
    public void WiretapInventoryRecognizesTheOfficialPerUserRegistration()
    {
        var folder = System.IO.Directory.CreateTempSubdirectory();
        try
        {
            var executable = System.IO.Path.Combine(folder.FullName, "Wiretap.exe");
            System.IO.File.WriteAllText(executable, "");
            var installed = new InstalledToolInventory.Entry("2381ebaf-6a15-566f-9673-f44119ead6af",
                "Wiretap 1.10.1", "", null, executable + ",0");
            Assert.That(SecurityToolInstaller.FindWiretap([installed]), Is.EqualTo(executable));
            Assert.That(SecurityToolInstaller.FindWiretap([installed with { Id = "unrelated" }]), Is.Null);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Test]
    public void QuickAccessKeepsAnEmptyPinListAndEveryShortcutHasItsOwnKeyAndGlyph()
    {
        var service = ShortcutService.Instance;
        service.LoadSystemShortcuts();
        var path = System.IO.Path.Combine(TestContext.CurrentContext.WorkDirectory, $"{Guid.NewGuid():N}.json");
        try
        {
            var defaults = JsonStore.Load<QuickAccessPage.Preferences>(path).Pinned;
            Assert.That(defaults, Has.Count.EqualTo(4));
            Assert.That(defaults, Is.SubsetOf(service.SystemShortcuts.Select(shortcut => shortcut.Key)));
            Assert.That(service.SystemShortcuts.Select(shortcut => shortcut.Key), Is.Unique);
            Assert.That(service.SystemShortcuts.Select(shortcut => shortcut.Glyph), Is.Unique);
            JsonStore.Save(path, new QuickAccessPage.Preferences { Pinned = [] });
            Assert.That(JsonStore.Load<QuickAccessPage.Preferences>(path).Pinned, Is.Empty);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Test]
    public void ExternalToolCatalogueUsesOnlyCuratedWingetIdsOrHttpsPages()
    {
        var service = ShortcutService.Instance;
        service.Initialize();
        var tools = service.ExternalTools.Where(tool => !tool.IsCustom).ToList();
        var categories = new[]
        {
            "System Utilities", "CPU & Memory", "Firmware & Power", "Monitoring & Diagnostics",
            "GPU & Display", "Gaming & Input", "Upscaling & Frame Generation", "Storage & USB", "Network", "Audio",
            "Benchmarks & Stability", "AI Tools", "Development & DevOps", "Recovery & Forensics",
            "OSINT & Security", "Latency & Input", "Deployment & PXE", "Endpoint Management",
            "Backup & Diagnostics", "Web Browsers", "Documents & Notes", "Multimedia & Creation", "Communication",
            "Privacy & Passwords", "Game Launchers"
        };

        Assert.That(tools, Has.Count.GreaterThanOrEqualTo(100));
        Assert.That(tools.Select(tool => tool.Name), Is.Unique);
        Assert.That(tools.Select(tool => tool.Category).Distinct(), Is.SubsetOf(categories));
        Assert.That(tools.Select(tool => tool.Name), Does.Contain("Flow Launcher").And.Contain("FancyWM").And.Contain("Power Settings Explorer")
            .And.Contain("DRAM Calculator for Ryzen").And.Contain("OptiScaler Client").And.Contain("ZapTweaks")
            .And.Contain("Special K").And.Contain("CompactGUI").And.Contain("Upscale It").And.Contain("ShareX")
            .And.Contain("AME Wizard").And.Contain("AMD Chipset Drivers").And.Contain("NVIDIA Drivers")
            .And.Contain("NVIDIA App").And.Contain("AMD Graphics Drivers").And.Contain("AMD Cleanup Utility")
            .And.Contain("ThrottleStop").And.Contain("Visual C++ Redistributable Runtimes All-in-One")
            .And.Contain("Arduino IDE").And.Contain("Docker Desktop").And.Contain("Podman Desktop")
            .And.Contain("Windows File Recovery").And.Contain("TestDisk & PhotoRec").And.Contain("FTK Imager").And.Contain("Autopsy")
            .And.Contain("ExifTool").And.Contain("SpiderFoot").And.Contain("Sherlock").And.Contain("OWASP Amass")
            .And.Contain("UEFITool").And.Contain("Nmap").And.Contain("WinSCP").And.Contain("Rufus").And.Contain("Ventoy"));
        Assert.That(tools.Single(tool => tool.Name == "ThrottleStop").DownloadUrl,
            Is.EqualTo("https://www.techpowerup.com/download/techpowerup-throttlestop/"));
        Assert.That(tools.Single(tool => tool.Name == "AMD Cleanup Utility").DownloadUrl,
            Is.EqualTo("https://drivers.amd.com/drivers/amdcleanuputility.exe"));
        Assert.That(tools.Single(tool => tool.Name == "Power Settings Explorer").DownloadUrl,
            Is.EqualTo("https://www.mediafire.com/file/wt37sbsejk7iepm/PowerSettingsExplorer.zip/file"));
        Assert.That(tools.Where(tool => tool.WingetId.Length > 0).Select(tool => tool.WingetId), Is.Unique);
        Assert.That(tools, Has.All.Matches<ExternalTool>(tool =>
        {
            var hasWingetId = tool.WingetId.Length > 0;
            var hasHttpsUrl = Uri.TryCreate(tool.DownloadUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
            var safePage = !tool.DownloadUrl.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)
                           && !tool.DownloadUrl.Contains("get.activated.win", StringComparison.OrdinalIgnoreCase);
            return hasWingetId ^ hasHttpsUrl && safePage;
        }));
    }

    [TestCase("SynthID Detector", "https://synthid.com/", "OSINT & Security")]
    [TestCase("torlink", "https://github.com/baairon/torlink", "OSINT & Security")]
    [TestCase("Wiretap", "https://github.com/aixisstudio/Wiretap", "OSINT & Security")]
    [TestCase("KeyTweak", "https://web.archive.org/web/20130921174202id_/http://webpages.charter.net/krumsick/KeyTweak_install.exe", "Latency & Input")]
    [TestCase("WPD", "https://wpd.app/", "OSINT & Security")]
    [TestCase("TapMap", "", "OSINT & Security", "TipTeknologiiPraksisAS.TapMap", "https://github.com/olalie/tapmap/releases")]
    [TestCase("SecurityToolkit", "https://github.com/kobasky17/SecurityToolkit", "OSINT & Security")]
    [TestCase("EmailOSINT", "https://emailosint.org/", "OSINT & Security")]
    [TestCase("Sigcheck", "", "OSINT & Security", "Microsoft.Sysinternals.Sigcheck")]
    [TestCase("Microsoft Safety Scanner", "https://learn.microsoft.com/defender-endpoint/safety-scanner-download", "OSINT & Security")]
    [TestCase("mVolt", "https://github.com/b00nz/mVolt", "GPU & Display")]
    [TestCase("Sparkle", "https://github.com/thedogecraft/sparkle", "System Utilities")]
    [TestCase("BatteryHub", "https://github.com/krisgfx9/Wireless-Device-Battery-Monitor/releases/latest", "Gaming & Input")]
    [TestCase("rustyfiles", "https://github.com/gelenmedya/rustyfiles/releases", "System Utilities")]
    [TestCase("Sergei Strelec WinPE", "https://sergeistrelec.name/winpe-10-8-sergei-strelec-english/", "Recovery & Forensics")]
    [TestCase("Hiren's BootCD PE", "https://www.hirensbootcd.org/", "Recovery & Forensics")]
    [TestCase("SCSKiller", "", "Gaming & Input", "BlueHeisenberg.SCSKiller", "https://github.com/BlueHeisenberg/SCSKiller/releases")]
    [TestCase("AMDNR", "https://github.com/3zwr1/AMD-NR---OptiScaler/releases/latest", "Upscaling & Frame Generation")]
    [TestCase("Optimizer", "https://github.com/hellzerg/optimizer/releases/latest", "System Utilities")]
    [TestCase("optimizerDuck", "https://github.com/itsfatduck/optimizerDuck/releases/latest", "System Utilities")]
    [TestCase("Platinum Optimizer", "https://github.com/beltraminoalessio/platinum-optimizer/releases/latest", "System Utilities")]
    [TestCase("OpenBoardView", "https://github.com/OpenBoardView/OpenBoardView/releases/latest", "Monitoring & Diagnostics")]
    [TestCase("GoInterruptPolicy", "https://github.com/spddl/GoInterruptPolicy", "Latency & Input")]
    [TestCase("USB Latency Analyzer (CPU Direct)", "https://tools.mariusheier.com/cpudirect.html", "Latency & Input")]
    [TestCase("USBView", "https://learn.microsoft.com/windows-hardware/drivers/debugger/usbview", "Latency & Input")]
    [TestCase("Driver Booster Free", "https://www.iobit.com/en/driver-booster.php", "System Utilities")]
    [TestCase("DeepPoll", "https://tools.mariusheier.com/deeppoll.html", "Latency & Input")]
    [TestCase("DeepLog", "https://tools.mariusheier.com/deeplog.html", "Latency & Input")]
    [TestCase("USB Rig Profiles", "https://tools.mariusheier.com/rig.html", "Latency & Input")]
    [TestCase("USB HID Analyzer", "https://tools.mariusheier.com/poll_checker.html", "Latency & Input")]
    [TestCase("hidusbf", "https://github.com/LordOfMice/hidusbf", "Latency & Input")]
    [TestCase("DualShock Tools", "https://dualshock-tools.github.io/", "Latency & Input")]
    [TestCase("Battle Beaver controller overclocking", "https://battlebeavercustoms.com/pages/overclocking", "Latency & Input")]
    [TestCase("PowerPlanSettingsEditor", "https://github.com/zoicware/PowerPlanSettingsEditor", "Latency & Input")]
    [TestCase("Advanced Power Options guide", "https://github.com/IRedDragonICY/Advanced-Power-Option-Windows", "Latency & Input")]
    [TestCase("WinRust", "https://github.com/HuhDept/WinRust/releases/latest", "System Utilities")]
    [TestCase("HP Charge Limit", "https://github.com/kralonur/hp-charge-limit-rs/releases/latest", "Firmware & Power")]
    [TestCase("RepairBadTweaks", "https://github.com/zoicware/RepairBadTweaks", "Latency & Input")]
    [TestCase("Follow the White Rabbit", "https://start.me/p/aNrBJX/follow-the-white-rabbit", "OSINT & Security")]
    [TestCase("Triage", "https://tria.ge/", "OSINT & Security")]
    [TestCase("User Scanner", "https://github.com/kaifcodec/user-scanner", "OSINT & Security")]
    [TestCase("Awesome Privacy", "https://github.com/pluja/awesome-privacy", "OSINT & Security")]
    [TestCase("privacy.sexy", "", "OSINT & Security", "undergroundwires.privacy.sexy")]
    [TestCase("Pi-hole", "https://github.com/pi-hole/pi-hole", "OSINT & Security")]
    [TestCase("Big-Ass Data Broker Opt-Out List", "https://github.com/yaelwrites/big-ass-data-broker-opt-out-list", "OSINT & Security")]
    [TestCase("F*ck Data Brokers", "https://databrokers.dev/", "OSINT & Security")]
    [TestCase("JustDeleteMe", "https://backgroundchecks.org/justdeleteme/", "OSINT & Security")]
    [TestCase("ungoogled-chromium", "", "OSINT & Security", "eloston.ungoogled-chromium")]
    [TestCase("Personal Security Checklist", "https://github.com/lissy93/personal-security-checklist", "OSINT & Security")]
    [TestCase("ffuf", "", "OSINT & Security", "ffuf.ffuf")]
    [TestCase("Xalgorix", "https://github.com/xalgorix/xalgorix", "OSINT & Security")]
    [TestCase("hackingtool", "https://github.com/Z4nzu/hackingtool", "OSINT & Security")]
    [TestCase("Have I Been Pwned", "https://haveibeenpwned.com/", "OSINT & Security")]
    [TestCase("Cover Your Tracks", "https://coveryourtracks.eff.org/", "OSINT & Security")]
    [TestCase("Privacy Guides", "https://www.privacyguides.org/", "OSINT & Security")]
    [TestCase("urlscan.io", "https://urlscan.io/", "OSINT & Security")]
    [TestCase("Nuclei", "https://github.com/projectdiscovery/nuclei", "OSINT & Security")]
    [TestCase("simplewall", "", "OSINT & Security", "Henry++.simplewall")]
    [TestCase("TinyWall", "https://tinywall.pados.hu/", "OSINT & Security")]
    [TestCase("Windows Firewall Control", "", "OSINT & Security", "BiniSoft.WindowsFirewallControl")]
    [TestCase("net-merge", "https://github.com/net-merge/net-merge", "Network")]
    [TestCase("Sniffnet", "https://github.com/GyulyVGC/sniffnet", "Network")]
    [TestCase("Canarytokens", "https://canarytokens.org/", "OSINT & Security")]
    [TestCase("scrcpy", "", "System Utilities", "Genymobile.scrcpy")]
    [TestCase("TMR (Test Memory R)", "https://github.com/jlpetz/Test-Memory-R/releases/latest", "CPU & Memory")]
    [TestCase("Stuttometer", "https://github.com/xdr0p/stuttometer/releases/latest", "Monitoring & Diagnostics")]
    [TestCase("memtest_vulkan", "https://github.com/GpuZelenograd/memtest_vulkan/releases/latest", "Benchmarks & Stability")]
    [TestCase("Video Memory Stress Test", "https://downloads.sourceforge.net/project/vmst/vmt.bin.1.7.116.zip", "Benchmarks & Stability")]
    [TestCase("MemtestCL", "https://github.com/ihaque/memtestCL/raw/932d8a29137b811c4e8a0d701e90b781fbdabf00/binaries/memtestCL.exe", "Benchmarks & Stability")]
    [TestCase("FlexBV Free", "https://pldaniels.com/flexbv6/releases/flexbv-free-6.0554-win64.zip", "Monitoring & Diagnostics")]
    [TestCase("Zeyh DRAM Tweaker", "https://github.com/zeyhcrazy/ZeyhDramTweaker", "CPU & Memory")]
    [TestCase("Ryzen LoopFmax", "https://skatterbencher.com/ryzen-loopfmax/", "CPU & Memory")]
    [TestCase("CCBoot", "https://www.ccboot.com/download.htm", "Deployment & PXE")]
    [TestCase("Microsoft Intune", "https://intune.microsoft.com/", "Endpoint Management")]
    [TestCase("WinDbg", "", "Backup & Diagnostics", "Microsoft.WinDbg")]
    [TestCase("ANR", "https://github.com/apex-compute/ANR", "Upscaling & Frame Generation")]
    [TestCase("Magpie", "", "Upscaling & Frame Generation", "Blinue.Magpie")]
    [TestCase("Lossless Scaling", "https://store.steampowered.com/app/993090/Lossless_Scaling/", "Upscaling & Frame Generation")]
    [TestCase("RenoDX", "https://github.com/clshortfuse/renodx", "Upscaling & Frame Generation")]
    [TestCase("DLSSTweaks", "https://github.com/emoose/DLSSTweaks", "Upscaling & Frame Generation")]
    [TestCase("dlssg-to-fsr3", "https://github.com/Nukem9/dlssg-to-fsr3", "Upscaling & Frame Generation")]
    [TestCase("ReShade", "", "Gaming & Input", "Reshade.Setup.AddonsSupport")]
    [TestCase("ReLimiter", "https://github.com/RankFTW/ReLimiter/releases", "Gaming & Input")]
    [TestCase("RHI", "https://github.com/RankFTW/RHI/releases/latest", "Gaming & Input", "", "https://github.com/RankFTW/RHI/releases")]
    [TestCase("MFG SUPER MOTION", "https://github.com/NODIX-TECH/MFG-SUPER-MOTION/releases/latest", "Upscaling & Frame Generation", "", "https://github.com/NODIX-TECH/MFG-SUPER-MOTION/releases")]
    [TestCase("CyberChef", "https://gchq.github.io/CyberChef/", "OSINT & Security")]
    [TestCase("Ghidra", "https://github.com/NationalSecurityAgency/ghidra/releases", "OSINT & Security")]
    [TestCase("TruffleHog", "https://github.com/trufflesecurity/trufflehog/releases", "OSINT & Security")]
    [TestCase("Web-Check", "https://web-check.xyz/", "OSINT & Security")]
    [TestCase("Display Commander", "https://github.com/pmnoxx/display-commander", "Upscaling & Frame Generation")]
    [TestCase("Radeon Software Slimmer", "https://github.com/GSDragoon/RadeonSoftwareSlimmer/releases/latest", "GPU & Display")]
    [TestCase("nv-uefi-unlocker", "https://github.com/physicsdolphin/nv-uefi-unlocker", "Firmware & Power")]
    [TestCase("Epic Games Launcher", "https://store.epicgames.com/download", "Game Launchers")]
    [TestCase("GIMP", "", "Multimedia & Creation", "GIMP.GIMP.3")]
    [TestCase("mpv.net", "", "Multimedia & Creation", "mpv.net")]
    [TestCase("HWiNFO", "", "Monitoring & Diagnostics", "REALiX.HWiNFO")]
    public void NewReferencesAreUniqueAndNeverRunScripts(string name, string url, string category, string wingetId = "", string? releasesUrl = null)
    {
        var service = ShortcutService.Instance;
        service.Initialize();
        var tool = service.ExternalTools.Single(tool => tool.Name == name);

        Assert.Multiple(() =>
        {
            Assert.That(tool.DownloadUrl, Is.EqualTo(url));
            Assert.That(service.ExternalTools.Count(tool => url.Length > 0 ? tool.DownloadUrl == url : tool.WingetId == wingetId), Is.EqualTo(1));
            Assert.That(tool.Category, Is.EqualTo(category));
            Assert.That(tool.WingetId, Is.EqualTo(wingetId));
            if (releasesUrl is not null) Assert.That(tool.ReleasesUrl, Is.EqualTo(releasesUrl));
            Assert.That(tool.PowerShellCommand, Is.Empty);
            Assert.That(tool.RequiresAdministrator, Is.False);
            Assert.That(tool.IsCustom, Is.False);
            Assert.That(tool.Description, Is.Not.Empty.And.Not.StartWith("Description"));
        });
    }

    [Test]
    public void WiretapProvidesProjectAndReleaseLinks()
    {
        ShortcutService.Instance.Initialize();
        var tool = ShortcutService.Instance.ExternalTools.Single(entry => entry.Name == "Wiretap");
        var item = new ExternalToolsPage.ToolItem(tool, _ => { }, null, false);

        Assert.Multiple(() =>
        {
            Assert.That(tool.ReleasesUrl, Is.EqualTo("https://github.com/aixisstudio/Wiretap/releases"));
            var managed = SecurityToolInstaller.IsWiretap(tool) && SecurityToolInstaller.CanRunInstallers;
            Assert.That(item.ActionText, Is.EqualTo(TweakHub.Localization.L.Get(managed ? "Tools:InstallAndOpen" : "Tools:OpenProject")));
            Assert.That(item.SecondaryAction, Is.EqualTo(TweakHub.Localization.L.Get(managed ? "Tools:OpenProject" : "Tools:OpenReleases")));
            Assert.That(item.HasManagedReleaseLink, Is.EqualTo(managed));
        });
    }

    [TestCase("NVIDIA MODS / MATS")]
    [TestCase("AMD TServer / AGT")]
    public void VendorDiagnosticsOfferGuidesInsteadOfFiles(string name)
    {
        ShortcutService.Instance.Initialize();
        var tool = ShortcutService.Instance.ExternalTools.Single(entry => entry.Name == name);
        var item = new ExternalToolsPage.ToolItem(tool, _ => { }, null, false);
        string[] hosts = ["repair.wiki", "www.youtube.com", "www.reddit.com", "rupz.me"];

        Assert.Multiple(() =>
        {
            Assert.That(tool.Description, Is.Not.Empty.And.Not.StartWith("Description"));
            Assert.That(tool.Guides, Has.Count.GreaterThan(1));
            Assert.That(tool.Guides.Select(guide => guide.Url), Is.Unique.And.Contains(tool.DownloadUrl));
            Assert.That(tool.Guides.Select(guide => new Uri(guide.Url).Scheme), Is.All.EqualTo("https"));
            Assert.That(tool.Guides.Select(guide => new Uri(guide.Url).Host).Distinct(), Is.SubsetOf(hosts));
            Assert.That(item.ActionText, Is.EqualTo(TweakHub.Localization.L.Get("Tools:OpenGuides")));
            Assert.That(item.ActionIcon, Is.EqualTo("\uE71B"));
            Assert.That(item.CanSelect, Is.False);
        });
    }

    [Test]
    public void ExistingSecurityAndNetworkToolsAreNotDuplicated()
    {
        ShortcutService.Instance.Initialize();
        foreach (var name in new[] { "Autoruns", "Process Explorer", "Process Monitor", "TCPView", "Wireshark", "Nmap" })
            Assert.That(ShortcutService.Instance.ExternalTools.Count(tool => tool.Name == name), Is.EqualTo(1), name);
    }

    [Test]
    public void CategoryMetadataProvidesSharedOrderingIconsAndLocalization()
    {
        Assert.That(ShortcutService.CategoryOrder("System Utilities"), Is.LessThan(ShortcutService.CategoryOrder("AI Tools")));
        Assert.That(ShortcutService.CategoryOrder("AI Tools"), Is.LessThan(ShortcutService.CategoryOrder("Development & DevOps")));
        Assert.That(ShortcutService.CategoryIcon("Network"), Is.EqualTo("\uE968"));
        Assert.That(ShortcutService.LocalizeCategory("Custom category"), Is.EqualTo("Custom category"));
    }

    [Test]
    public void QuickAccessIncludesProfessionalWindowsConsolesWithArguments()
    {
        var service = ShortcutService.Instance;
        service.Initialize();

        Assert.Multiple(() =>
        {
            Assert.That(service.SystemShortcuts.Single(shortcut => shortcut.Name == "Group Policy Editor").Command,
                Is.EqualTo("gpedit.msc"));
            Assert.That(service.SystemShortcuts.Single(shortcut => shortcut.Name == "Task Scheduler").Command,
                Is.EqualTo("taskschd.msc"));
            Assert.That(service.SystemShortcuts.Single(shortcut => shortcut.Name == "Reliability Monitor").Arguments,
                Is.EqualTo("/rel"));
            Assert.That(service.SystemShortcuts.Single(shortcut => shortcut.Name == "Indexing Options").Arguments,
                Is.EqualTo("/name Microsoft.IndexingOptions"));
            Assert.That(service.SystemShortcuts.Select(shortcut => shortcut.Name),
                Does.Contain("Computer Management").And.Contain("Performance Monitor")
                    .And.Contain("Windows Defender Firewall with Advanced Security")
                    .And.Contain("Local Security Policy").And.Contain("Local Users and Groups")
                    .And.Contain("Current User Certificates").And.Contain("Local Computer Certificates"));
        });
    }

    [Test]
    public void SecurityFilterScopesSearchAndFavoritesWithoutChangingDefaultCatalogue()
    {
        ExternalTool[] tools =
        [
            new() { Name = "Security favorite", Description = "Signature hashes", Category = "OSINT & Security", IsFavorite = true },
            new() { Name = "Security other", Description = "Email research", Category = "osint & security" },
            new() { Name = "Network favorite", Description = "Signature hashes", Category = "Network", IsFavorite = true },
            new() { Name = "Noncanonical", Category = "Security" }
        ];

        Assert.Multiple(() =>
        {
            Assert.That(ExternalToolsPage.FilterTools(tools, "", false), Is.EqualTo(tools));
            Assert.That(ExternalToolsPage.FilterTools(tools, "", false, "OSINT & Security").Select(tool => tool.Name),
                Is.EqualTo(new[] { "Security favorite", "Security other" }));
            Assert.That(ExternalToolsPage.FilterTools(tools, "", true, "OSINT & Security").Select(tool => tool.Name),
                Is.EqualTo(new[] { "Security favorite" }));
            Assert.That(ExternalToolsPage.FilterTools(tools, "HASHES", false, "OSINT & Security").Select(tool => tool.Name),
                Is.EqualTo(new[] { "Security favorite" }));
            Assert.That(ExternalToolsPage.FilterTools(tools, "research", true, "OSINT & Security"), Is.Empty);
            Assert.That(ExternalToolsPage.FilterTools(tools, "Network", false, "OSINT & Security"), Is.Empty);
            Assert.That(ExternalToolsPage.FilterTools(tools, ShortcutService.LocalizeCategory("OSINT & Security"), false, "OSINT & Security"), Has.Exactly(2).Items);
        });
    }

    [Test]
    public void ExternalToolFilterHandlesFavoritesAndSearchFields()
    {
        ExternalTool[] tools =
        [
            new() { Name = "Alpha", Description = "Hardware monitor", Category = "Network", IsFavorite = true },
            new() { Name = "Beta", Description = "Packet inspector", Category = "Storage & USB" },
            new() { Name = "Gamma", Description = "Launcher", Category = "Audio" }
        ];

        Assert.Multiple(() =>
        {
            Assert.That(ExternalToolsPage.FilterTools(tools, "", true).Select(tool => tool.Name), Is.EqualTo(["Alpha"]));
            Assert.That(ExternalToolsPage.FilterTools(tools, "ALPHA", false).Select(tool => tool.Name), Is.EqualTo(["Alpha"]));
            Assert.That(ExternalToolsPage.FilterTools(tools, "packet", false).Select(tool => tool.Name), Is.EqualTo(["Beta"]));
            Assert.That(ExternalToolsPage.FilterTools(tools, "storage", false).Select(tool => tool.Name), Is.EqualTo(["Beta"]));
            Assert.That(ExternalToolsPage.FilterTools(tools, "missing", false), Is.Empty);
        });
    }
}
