using NUnit.Framework;
using System.IO;
using TweakHub.Models;
using TweakHub.Services;

namespace TweakHub.Tests;

public class UserDataServiceTests
{
    [Test]
    public void QuickAccessPinsTravelWithTheProfile()
    {
        var root = Path.Combine(Path.GetTempPath(), $"tweakhub-pins-{Guid.NewGuid():N}");
        try
        {
            var source = new UserDataService(Path.Combine(root, "source"));
            var target = new UserDataService(Path.Combine(root, "target"));
            var profile = Path.Combine(root, "profile.json");
            var pins = Path.Combine(target.DataDirectory, "quick-access.json");

            source.ExportProfile(profile);
            target.ImportProfile(profile);
            Assert.That(File.Exists(pins), Is.False); // no pins saved: the target keeps its own

            File.WriteAllText(Path.Combine(source.DataDirectory, "quick-access.json"), """{ "Pinned": ["ncpa.cpl"] }""");
            source.ExportProfile(profile);
            target.ImportProfile(profile);
            Assert.That(File.ReadAllText(pins), Does.Contain("ncpa.cpl"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public void ProfileV2RoundTripIncludesEveryTransferableCollection()
    {
        var root = Path.Combine(Path.GetTempPath(), $"TweakHubProfile-{Guid.NewGuid():N}");
        var importedRoot = root + "-imported";
        var profilePath = root + ".tweakhub.json";
        try
        {
            var source = new UserDataService(root);
            var script = new CustomScript
            {
                Id = "script-1", Name = "Launch portable tool",
                RunLabel = "Launch", Description = "Opens the portable tool.",
                Content = "& $env:TWEAKHUB_APPS\\Tool\\Tool.exe"
            };
            var tool = new ExternalTool
            {
                Id = "custom-tool",
                Name = "My setup command",
                Category = "Deployment",
                PowerShellCommand = "winget install --id Microsoft.PowerToys --exact",
                IsCustom = true
            };
            source.SaveCustomScripts([script]);
            source.SaveCustomTools([tool]);
            source.SaveCustomTweaks([new CustomRegistryTweak
            {
                Id = "registry-tool",
                Name = "Documented tweak",
                Description = "Why this custom value exists",
                RegistryPath = @"HKCU\Software\TweakHub",
                RegistryKey = "Example",
                Data = "1"
            }]);
            source.SavePlaybooks([new Playbook
            {
                Id = "setup",
                Name = "My setup",
                Steps =
                [
                    new() { Id = "app", Type = PlaybookStepType.Winget, Name = "PowerToys", WingetId = "Microsoft.PowerToys" },
                    new() { Id = "script", Type = PlaybookStepType.Script, Name = script.Name, ReferenceId = script.Id },
                    new() { Id = "service", Type = PlaybookStepType.Service, Name = "MapsBroker", ReferenceId = "MapsBroker", Data = "4" }
                ]
            }]);
            source.SaveFavoriteTools(["custom:custom-tool"]);
            source.SaveFavoriteTweaks(["builtin:disable_game_bar", "custom:registry-tool", "check:Mpo"]);
            source.SaveFavoriteScripts(["builtin:dism-sfc-chkdsk", "custom:script-1"]);
            source.SaveAppearance(new AppearanceSettings { Theme = "Dark", AccentColor = "#336699", Transparency = false, Language = "it" });
            source.SaveBrowserSettings(["ext:ddkjiahejlhfcafbddmgiahcphecmpfh", "dns_over_https", "removed_in_a_later_version", "third_party_cookies"]);
            source.ExportProfile(profilePath);

            var destination = new UserDataService(importedRoot);
            var result = destination.ImportProfile(profilePath);
            Assert.Multiple(() =>
            {
                var importedScript = destination.LoadCustomScripts().Single();
                Assert.That(importedScript.Content, Does.Contain("TWEAKHUB_APPS"));
                Assert.That(importedScript.RunButtonText, Is.EqualTo("Launch"));
                Assert.That(importedScript.Description, Is.EqualTo("Opens the portable tool."));
                Assert.That(destination.LoadCustomTools().Single().PowerShellCommand, Does.Contain("winget install"));
                Assert.That(destination.LoadCustomTweaks().Single().Description, Is.EqualTo("Why this custom value exists"));
                Assert.That(destination.LoadPlaybooks().Single().Steps.Single(step => step.Type == PlaybookStepType.Winget).WingetId,
                    Is.EqualTo("Microsoft.PowerToys"));
                Assert.That(destination.LoadFavoriteTools(), Does.Contain("custom:custom-tool"));
                Assert.That(destination.LoadFavoriteTweaks(), Is.EquivalentTo(new[] { "builtin:disable_game_bar", "custom:registry-tool", "check:Mpo" }));
                Assert.That(destination.LoadPlaybooks().Single().Steps.Single(step => step.Type == PlaybookStepType.Service).Data, Is.EqualTo("4"));
                Assert.That(destination.LoadFavoriteScripts(), Is.EquivalentTo(new[] { "builtin:dism-sfc-chkdsk", "custom:script-1" }));
                Assert.That(result.Appearance.AccentColor, Is.EqualTo("#336699"));
                Assert.That(result.Appearance.Transparency, Is.False);
                Assert.That(result.Appearance.Language, Is.EqualTo("it"));
                Assert.That(File.Exists(result.RecoveryPath), Is.True);
                // Saved in catalog order; ids this version does not know are dropped on import.
                Assert.That(destination.LoadBrowserSettings(), Is.EqualTo(new[] { "third_party_cookies", "dns_over_https", "ext:ddkjiahejlhfcafbddmgiahcphecmpfh" }));
            });
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            if (Directory.Exists(importedRoot)) Directory.Delete(importedRoot, true);
            File.Delete(profilePath);
        }
    }

    [Test]
    public void VersionOneProfileMigratesWithEmptyPlaybooks()
    {
        var root = Path.Combine(Path.GetTempPath(), $"TweakHubProfileV1-{Guid.NewGuid():N}");
        var profile = root + ".json";
        try
        {
            File.WriteAllText(profile, """
                {"Version":1,"CustomScripts":[{"Id":"legacy","Name":"Legacy","Language":0,"Content":"Write-Output ok","RequiresAdministrator":false}],"Appearance":{"Theme":"System","AccentColor":"","Transparency":true,"Language":"System"}}
                """);
            var service = new UserDataService(root);
            service.ImportProfile(profile);
            Assert.Multiple(() =>
            {
                var script = service.LoadCustomScripts().Single();
                Assert.That(script.Id, Is.EqualTo("legacy"));
                Assert.That(script.RunButtonText, Is.EqualTo(TweakHub.Localization.L.Get("Scripts:Run")));
                Assert.That(script.Description, Is.Empty);
                Assert.That(service.LoadPlaybooks(), Is.Empty);
            });
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            File.Delete(profile);
        }
    }

    [Test]
    public void InvalidProfileDoesNotReplaceExistingData()
    {
        var root = Path.Combine(Path.GetTempPath(), $"TweakHubInvalidProfile-{Guid.NewGuid():N}");
        var profile = root + ".json";
        try
        {
            var service = new UserDataService(root);
            service.SaveCustomScripts([new CustomScript { Id = "keep", Name = "Keep", Content = "Write-Output keep" }]);
            File.WriteAllText(profile, """
                {"Version":2,"CustomScripts":[{"Id":"duplicate","Name":"One","Language":0,"Content":"1"},{"Id":"duplicate","Name":"Two","Language":0,"Content":"2"}],"Appearance":{"Theme":"System","AccentColor":"","Transparency":true,"Language":"System"}}
                """);
            Assert.Throws<InvalidDataException>(() => service.ImportProfile(profile));
            Assert.That(service.LoadCustomScripts().Single().Id, Is.EqualTo("keep"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            File.Delete(profile);
        }
    }

    [Test]
    public void CustomToolRejectsMultipleActions()
    {
        var tool = new ExternalTool
        {
            Name = "Unsafe ambiguity",
            Category = "Custom",
            WingetId = "Microsoft.PowerToys",
            PowerShellCommand = "Write-Host test"
        };
        Assert.Throws<InvalidDataException>(() => UserDataService.ValidateCustomTool(tool));
    }

    [Test]
    public void ImportingAV142PortableFolderKeepsProfileUndoDataAndAppsWithoutOverwritingNewUndoData()
    {
        var root = Path.Combine(Path.GetTempPath(), $"TweakHubMigration-{Guid.NewGuid():N}");
        var oldRoot = Path.Combine(root, "TweakHub-1.4.2");
        var oldData = Path.Combine(oldRoot, "Data");
        var newData = Path.Combine(root, "TweakHub-new", "Data");
        var newApps = Path.Combine(root, "TweakHub-new", "Apps");
        try
        {
            // Files exactly as v1.4.2 writes them, read-only summary properties included.
            Directory.CreateDirectory(oldData);
            File.WriteAllText(Path.Combine(oldRoot, "portable.flag"), string.Empty);
            File.WriteAllText(Path.Combine(oldData, "favorite-tweaks.json"), """["disable_game_bar"]""");
            File.WriteAllText(Path.Combine(oldData, "playbooks.json"), """
                [{"Id":"setup","Name":"My setup","Description":"","Steps":[
                  {"Id":"t1","Type":0,"ReferenceId":"builtin:disable_fullscreen_optimizations","Name":"Disable FSO","WingetId":"","TargetEnabled":true,"Summary":"x"},
                  {"Id":"w1","Type":1,"ReferenceId":"","Name":"PowerToys","WingetId":"Microsoft.PowerToys","TargetEnabled":true,"Summary":"x"}],
                  "StepSummary":"2 steps"}]
                """);
            File.WriteAllText(Path.Combine(oldData, "registry-backup.json"), """
                [{"KeyPath":"HKEY_CURRENT_USER\\System\\GameConfigStore","ValueName":"GameDVR_FSEBehaviorMode","Existed":true,"Kind":4,"Data":"0"}]
                """);
            File.WriteAllText(Path.Combine(oldData, "power-backup.json"), """{"old":true}""");
            Directory.CreateDirectory(Path.Combine(oldRoot, "Apps", "Tool"));
            File.WriteAllText(Path.Combine(oldRoot, "Apps", "Tool", "tool.exe"), "old");

            // The new copy already restored everything once (empty list) and has power changes of its own.
            Assert.That(UserDataService.FindDataDirectory(oldRoot), Is.EqualTo(oldData));
            var service = new UserDataService(newData);
            Directory.CreateDirectory(service.UndoDirectory);
            File.WriteAllText(Path.Combine(service.UndoDirectory, "registry-backup.json"), "[]");
            File.WriteAllText(Path.Combine(service.UndoDirectory, "power-backup.json"), """{"new":true}""");

            Assert.Throws<InvalidOperationException>(() => service.ImportPreviousData(newData, newApps));
            var withoutConfirmation = service.ImportPreviousData(oldData, newApps);
            Assert.That(withoutConfirmation.UndoFiles, Is.Zero);
            Assert.That(File.ReadAllText(Path.Combine(service.UndoDirectory, "registry-backup.json")), Is.EqualTo("[]"));

            var result = service.ImportPreviousData(oldData, newApps, adoptLegacy: true);
            var registry = new RegistryService(service.UndoDirectory);
            registry.Initialize();
            Assert.Multiple(() =>
            {
                Assert.That(result.Profile.Playbooks, Is.EqualTo(1));
                Assert.That(service.LoadPlaybooks().Single().Steps.Select(step => step.ReferenceId),
                    Is.EqualTo(new[] { "builtin:disable_fullscreen_optimizations", "" }));
                Assert.That(service.LoadFavoriteTweaks(), Does.Contain("disable_game_bar"));
                Assert.That(registry.HasBackup(@"HKEY_CURRENT_USER\System\GameConfigStore", "GameDVR_FSEBehaviorMode"));
                Assert.That(result.UndoFiles, Is.EqualTo(1));
                Assert.That(result.KeptCurrent, Is.EqualTo(new[] { "power-backup.json" }));
                Assert.That(File.ReadAllText(Path.Combine(service.UndoDirectory, "power-backup.json")), Does.Contain("new"));
                Assert.That(withoutConfirmation.AppFiles, Is.EqualTo(1));
                Assert.That(File.ReadAllText(Path.Combine(newApps, "Tool", "tool.exe")), Is.EqualTo("old"));
                Assert.That(File.Exists(result.Profile.RecoveryPath));
            });
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void FailedMigrationLeavesProfileUndoAndAppsAsTheyWere(bool failDuringCommit)
    {
        var root = Directory.CreateTempSubdirectory("TweakHubImportFailure-");
        try
        {
            var oldRoot = Path.Combine(root.FullName, "Old");
            var previous = new UserDataService(Path.Combine(oldRoot, "Data"));
            var current = new UserDataService(Path.Combine(root.FullName, "New", "Data"));
            previous.SaveFavoriteTweaks(["previous"]);
            current.SaveFavoriteTweaks(["current"]);
            File.WriteAllText(Path.Combine(oldRoot, "portable.flag"), "");
            Directory.CreateDirectory(previous.UndoDirectory);
            File.WriteAllText(Path.Combine(previous.UndoDirectory, "registry-backup.json"), """[{"old":true}]""");
            Directory.CreateDirectory(current.UndoDirectory);
            var currentUndo = Path.Combine(current.UndoDirectory, "registry-backup.json");
            File.WriteAllText(currentUndo, "[]");

            var oldApps = Directory.CreateDirectory(Path.Combine(oldRoot, "Apps")).FullName;
            var currentApps = Directory.CreateDirectory(Path.Combine(root.FullName, "New", "Apps")).FullName;
            var blockedSource = Path.Combine(oldApps, "tool.exe");
            var blockedDestination = Path.Combine(currentApps, "tool.exe");
            File.WriteAllText(Path.Combine(oldApps, "other.exe"), "another tool");
            File.WriteAllText(blockedSource, "tool");
            if (failDuringCommit) Directory.CreateDirectory(blockedDestination);
            using (var sourceLock = failDuringCommit ? null : File.Open(blockedSource, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.Catch<Exception>(() => current.ImportPreviousData(previous.DataDirectory, currentApps));

            Assert.Multiple(() =>
            {
                Assert.That(current.LoadFavoriteTweaks(), Is.EquivalentTo(new[] { "current" }));
                Assert.That(File.ReadAllText(currentUndo), Is.EqualTo("[]"));
                Assert.That(Directory.EnumerateFiles(currentApps, "*", SearchOption.AllDirectories), Is.Empty);
                Assert.That(Directory.Exists(blockedDestination), Is.EqualTo(failDuringCommit));
                Assert.That(Directory.Exists(Path.Combine(current.DataDirectory, "ProfileBackups")), Is.False);
                Assert.That(Directory.EnumerateFiles(current.DataDirectory, "*.import-*", SearchOption.AllDirectories), Is.Empty);
                Assert.That(File.ReadAllText(blockedSource), Is.EqualTo("tool"));
            });
        }
        finally { root.Delete(true); }
    }

    [Test]
    public void AdoptingLegacyUndoInPlaceKeepsTheProfileAndTheOriginalFiles()
    {
        var data = Directory.CreateTempSubdirectory("TweakHubUndoMigration-");
        try
        {
            var service = new UserDataService(data.FullName);
            service.SaveFavoriteTools(["example"]);
            var legacyRegistry = Path.Combine(data.FullName, "registry-backup.json");
            var legacyUpdate = Path.Combine(data.FullName, "windows-update-backup.json");
            File.WriteAllText(legacyRegistry, """[{"KeyPath":"HKCU\\Software\\TweakHub","ValueName":"Test"}]""");
            File.WriteAllText(legacyUpdate, """{"Services":[],"Tasks":[]}""");

            Assert.That(File.Exists(Path.Combine(service.UndoDirectory, "registry-backup.json")), Is.False);
            var adopted = service.AdoptLegacyUndoData();
            Assert.Multiple(() =>
            {
                Assert.That(adopted.Copied, Is.EqualTo(1));
                Assert.That(service.LoadFavoriteTools(), Does.Contain("example"));
                Assert.That(File.ReadAllText(Path.Combine(service.UndoDirectory, "registry-backup.json")), Is.EqualTo(File.ReadAllText(legacyRegistry)));
                Assert.That(File.Exists(legacyUpdate), Is.True);
                Assert.That(File.Exists(Path.Combine(service.UndoDirectory, "windows-update-backup.json")), Is.False);
            });
        }
        finally
        {
            data.Delete(recursive: true);
        }
    }
}
