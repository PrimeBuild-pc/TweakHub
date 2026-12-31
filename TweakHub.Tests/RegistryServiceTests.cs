using System.Text.Json;
using Microsoft.Win32;
using NUnit.Framework;
using System.IO;
using TweakHub.Services;

namespace TweakHub.Tests;

public class RegistryServiceTests
{
    [Test]
    public void CommandPreviewPreservesRegistryFormatsWithoutMetadata()
    {
        const string path = @"HKCU\Software\TweakHubTests";

        Assert.Multiple(() =>
        {
            Assert.That(RegistryService.PreviewCommand(new(path, "Flags", -1)),
                Is.EqualTo($"reg.exe add '{path}' /v 'Flags' /t REG_DWORD /d 0xffffffff /f"));
            Assert.That(RegistryService.PreviewCommand(new(path, "Count", 42L, RegistryValueKind.QWord)),
                Is.EqualTo($"reg.exe add '{path}' /v 'Count' /t REG_QWORD /d 42 /f"));
            Assert.That(RegistryService.PreviewCommand(new(path, "Names", new[] { "first", "it's #two" }, RegistryValueKind.MultiString)),
                Does.Contain("[string[]]@('first', 'it''s #two')").And.EndWith("'MultiString')"));
            Assert.That(RegistryService.PreviewCommand(new(path, "Old", null)),
                Is.EqualTo($"reg.exe delete '{path}' /v 'Old' /f"));
        });
    }

    [Test]
    public void BackupSurvivesRestartAndRestoresExistingAndMissingValues()
    {
        var id = Guid.NewGuid().ToString("N");
        var subKey = $@"Software\TweakHubTests\{id}";
        var path = $@"HKCU\{subKey}";
        var dataPath = Path.Combine(Path.GetTempPath(), $"TweakHubTests-{id}");

        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(subKey))
                key!.SetValue("Existing", 7, RegistryValueKind.DWord);

            var service = new RegistryService(dataPath);
            service.Initialize();
            Assert.That(service.ApplyValueWithBackup(path, "Existing", 9, RegistryValueKind.DWord), Is.True);
            Assert.That(service.ApplyValueWithBackup(path, "Missing", "temporary", RegistryValueKind.String), Is.True);

            var restarted = new RegistryService(dataPath);
            restarted.Initialize();
            Assert.That(restarted.RestoreRegistryValue(path, "Existing"), Is.True);
            Assert.That(restarted.RestoreRegistryValue(path, "Missing"), Is.True);

            using var restored = Registry.CurrentUser.OpenSubKey(subKey);
            Assert.That(restored!.GetValue("Existing"), Is.EqualTo(7));
            Assert.That(restored.GetValueNames(), Does.Not.Contain("Missing"));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, false);
            if (Directory.Exists(dataPath)) Directory.Delete(dataPath, true);
        }
    }

    [Test]
    public async Task GroupedValuesUseOneOperationAndRestoreTogether()
    {
        var id = Guid.NewGuid().ToString("N");
        var subKey = $@"Software\TweakHubTests\{id}";
        var path = $@"HKCU\{subKey}";
        var dataPath = Path.Combine(Path.GetTempPath(), $"TweakHubTests-{id}");
        var changes = new[]
        {
            new RegistryValueChange(path, "First", 10),
            new RegistryValueChange(path, "Second", 20)
        };
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(subKey))
                key!.SetValue("First", 1, RegistryValueKind.DWord);
            var service = new RegistryService(dataPath);
            service.Initialize();
            Assert.That(await service.ApplyValuesWithBackupAsync(changes), Is.True);
            Assert.That(await service.RestoreValuesAsync(changes), Is.True);
            using var restored = Registry.CurrentUser.OpenSubKey(subKey);
            Assert.That(restored!.GetValue("First"), Is.EqualTo(1));
            Assert.That(restored.GetValueNames(), Does.Not.Contain("Second"));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, false);
            if (Directory.Exists(dataPath)) Directory.Delete(dataPath, true);
        }
    }

    // Windows PowerShell 5.1 splits native arguments with quotes or a trailing backslash: reg.exe failed on such text,
    // and with "C:\a b\" it lost /f and waited forever for an overwrite confirmation.
    [Test]
    public async Task GroupWritesKeepEveryTypeAndAwkwardTextAndRestoreIt()
    {
        var id = Guid.NewGuid().ToString("N");
        var subKey = $@"Software\TweakHubTests\{id}";
        var path = $@"HKCU\{subKey}";
        var dataPath = Path.Combine(Path.GetTempPath(), $"TweakHubTests-{id}");
        const string original = "\"C:\\Program Files\\App\\app.exe\" -tray";
        var changes = new[]
        {
            new RegistryValueChange(path, "Quoted", "\"C:\\Other App\\x.exe\" --flag \"a b\"", RegistryValueKind.String),
            new RegistryValueChange(path, "Trailing", @"C:\Path With Space\", RegistryValueKind.String),
            new RegistryValueChange(path, "Expand", @"%SystemRoot%\it's here", RegistryValueKind.ExpandString),
            new RegistryValueChange(path, "Multi", new[] { "one two", "th\"ree" }, RegistryValueKind.MultiString),
            new RegistryValueChange(path, "Blob", new byte[] { 0, 1, 254, 255 }, RegistryValueKind.Binary),
            new RegistryValueChange(path, "Big", 5_000_000_000L, RegistryValueKind.QWord),
            new RegistryValueChange(path, "AllBits", 0xFFFFFFFFu),
            new RegistryValueChange(path, "None", null) // REG_NONE, deleted like a policy reset
        };
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(subKey))
            {
                key!.SetValue("Quoted", original, RegistryValueKind.String);
                key.SetValue("None", new byte[] { 7, 0, 9 }, RegistryValueKind.None);
            }
            var service = new RegistryService(dataPath);
            service.Initialize();

            var apply = service.ApplyValuesWithBackupAsync(changes);
            Assert.That(await Task.WhenAny(apply, Task.Delay(TimeSpan.FromSeconds(60))), Is.SameAs(apply), "the group write hung");
            Assert.That(await apply, Is.True);
            using (var written = Registry.CurrentUser.OpenSubKey(subKey))
            {
                Assert.That(written!.GetValue("Quoted"), Is.EqualTo("\"C:\\Other App\\x.exe\" --flag \"a b\""));
                Assert.That(written.GetValue("Trailing"), Is.EqualTo(@"C:\Path With Space\"));
                Assert.That(written.GetValue("Expand", null, RegistryValueOptions.DoNotExpandEnvironmentNames), Is.EqualTo(@"%SystemRoot%\it's here"));
                Assert.That(written.GetValueKind("Expand"), Is.EqualTo(RegistryValueKind.ExpandString));
                Assert.That(written.GetValue("Multi"), Is.EqualTo(new[] { "one two", "th\"ree" }));
                Assert.That(written.GetValue("Blob"), Is.EqualTo(new byte[] { 0, 1, 254, 255 }));
                Assert.That(written.GetValue("Big"), Is.EqualTo(5_000_000_000L));
                Assert.That(written.GetValue("AllBits"), Is.EqualTo(-1));
            }

            Assert.That(await service.RestoreValuesAsync(changes), Is.True);
            using var restored = Registry.CurrentUser.OpenSubKey(subKey);
            Assert.That(restored!.GetValue("Quoted"), Is.EqualTo(original));
            Assert.That(restored.GetValue("None"), Is.EqualTo(new byte[] { 7, 0, 9 }));
            Assert.That(restored.GetValueKind("None"), Is.EqualTo(RegistryValueKind.None));
            Assert.That(restored.GetValueNames(), Is.EquivalentTo(new[] { "Quoted", "None" }));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, false);
            if (Directory.Exists(dataPath)) Directory.Delete(dataPath, true);
        }
    }

    // Composite tweaks have no path of their own; the toolbar backup used to fail on the first one.
    [Test]
    public void BackupOfTheWholeCatalogueSkipsTweaksWithoutAPathOfTheirOwn()
    {
        var dataPath = Path.Combine(Path.GetTempPath(), $"TweakHubTests-{Guid.NewGuid():N}");
        try
        {
            TweakService.Instance.LoadTweaks();
            var service = new RegistryService(dataPath);
            service.Initialize();

            var count = service.CreateBackup(TweakService.Instance.TweakCategories.SelectMany(category => category.Tweaks));

            Assert.That(count, Is.Positive);
        }
        finally
        {
            if (Directory.Exists(dataPath)) Directory.Delete(dataPath, true);
        }
    }

    // HKCU\ and HKEY_CURRENT_USER\ are one value: two backups would remember two different originals.
    // Restoring values that never changed (UAC declined on apply) must succeed and clear the backups.
    [Test]
    public async Task ShortAndLongRootsShareOneBackupAndUnchangedValuesRestoreCleanly()
    {
        var id = Guid.NewGuid().ToString("N");
        var subKey = $@"Software\TweakHubTests\{id}";
        var dataPath = Path.Combine(Path.GetTempPath(), $"TweakHubTests-{id}");
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(subKey))
                key!.SetValue("Existing", 7, RegistryValueKind.DWord);
            var service = new RegistryService(dataPath);
            service.Initialize();
            service.CreateBackupValues([new($@"HKCU\{subKey}", "Existing", 9), new($@"HKCU\{subKey}", "Missing", 1)]);
            Assert.That(service.CreateBackupValues([new($@"HKEY_CURRENT_USER\{subKey}", "Existing", 9)]), Is.Zero);
            Assert.That(service.HasBackup($@"HKEY_CURRENT_USER\{subKey}", "Missing"), Is.True);

            Assert.That(await service.RestoreValuesAsync([new($@"HKEY_CURRENT_USER\{subKey}", "Existing", null), new($@"HKCU\{subKey}", "Missing", null)]), Is.True);
            Assert.That(service.BackupCount, Is.Zero);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, false);
            if (Directory.Exists(dataPath)) Directory.Delete(dataPath, true);
        }
    }

    [Test]
    public void UserPoliciesNeedElevationAndScriptsWriteThisUsersHive()
    {
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        Assert.Multiple(() =>
        {
            Assert.That(RegistryService.RequiresElevation(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Search"), Is.False);
            Assert.That(RegistryService.RequiresElevation(@"HKEY_CURRENT_USER\Software\Policies\Microsoft\Windows\Explorer"), Is.True,
                "Users can only read their own policy key");
            Assert.That(RegistryService.RequiresElevation(@"HKLM\SOFTWARE\Policies\Microsoft"), Is.True);
            Assert.That(RegistryService.ForScript(@"HKCU\Software\Policies\Microsoft"), Is.EqualTo($@"HKEY_USERS\{sid}\Software\Policies\Microsoft"));
            Assert.That(RegistryService.ForScript(@"HKEY_CURRENT_USER\Control Panel\Mouse"), Is.EqualTo($@"HKEY_USERS\{sid}\Control Panel\Mouse"));
            Assert.That(RegistryService.ForScript(@"HKLM\SOFTWARE\Microsoft"), Is.EqualTo(@"HKLM\SOFTWARE\Microsoft"));
        });
    }

    [Test]
    public void InvalidRootIsRejectedInsteadOfFallingBackToHkcu()
    {
        var service = new RegistryService(Path.Combine(Path.GetTempPath(), $"TweakHubTests-{Guid.NewGuid():N}"));
        Assert.That(service.SetRegistryValue(@"HKTYPO\Software\TweakHub", "Value", 1), Is.False);
        Assert.Throws<ArgumentException>(() => RegistryService.ValidateLocation(@"HKTYPO\Software\TweakHub", "Value"));
    }

    // A failed group write must return to what the values held before the attempt, not to the original of an earlier apply.
    [Test]
    public async Task ConditionalRollbackLeavesExternalEditsAlone()
    {
        var subKey = $@"Software\TweakHubTests\{Guid.NewGuid():N}";
        var path = $@"HKCU\{subKey}";
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(subKey);
            key.SetValue("First", 7, RegistryValueKind.DWord);
            key.SetValue("Changed", 9, RegistryValueKind.DWord);
            string Restore(string name) => RegistryService.BuildRegScript([new(path, name, 1)], new(path, name, 7));
            var result = await PowerShellService.Instance.ExecuteScriptAsync(Restore("First") + Restore("Changed"));

            Assert.That(result.Success, Is.True, result.Error);
            Assert.That(key.GetValue("First"), Is.EqualTo(1));
            Assert.That(key.GetValue("Changed"), Is.EqualTo(9));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(subKey, false); }
    }

    [Test]
    public async Task ValuesChangedAfterAnApplyAreFoundAndReapplyingKeepsTheFirstBackup()
    {
        var id = Guid.NewGuid().ToString("N");
        var subKey = $@"Software\TweakHubTests\{id}";
        var path = $@"HKCU\{subKey}";
        var dataPath = Path.Combine(Path.GetTempPath(), $"TweakHubTests-{id}");
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(subKey);
            key!.SetValue("A", 1, RegistryValueKind.DWord);
            var service = new RegistryService(dataPath);
            service.Initialize();
            RegistryValueChange[] group = [new(path, "A", 5), new(path, "B", 6)];
            bool[] Gone() => group.Select(change => TweakService.IsWrittenValueGone(change, service)).ToArray();

            key.SetValue("B", 9, RegistryValueKind.DWord);
            Assert.That(Gone(), Is.EqualTo(new[] { false, false }), "never written by TweakHub");
            Assert.That(await service.ApplyValuesWithBackupAsync(group), Is.True);
            Assert.That(Gone(), Is.EqualTo(new[] { false, false }), "still in effect");

            key.SetValue("A", 1, RegistryValueKind.DWord);
            Assert.That(Gone(), Is.EqualTo(new[] { true, false }), "one value back at the original");
            key.SetValue("B", 77, RegistryValueKind.DWord);
            Assert.That(Gone(), Is.EqualTo(new[] { true, true }), "the other changed to something else");

            Assert.That(await service.ApplyValuesWithBackupAsync(group), Is.True);
            Assert.That(Gone(), Is.EqualTo(new[] { false, false }));
            Assert.That(await service.ApplyValuesWithBackupAsync([new(path, "A", 8)]), Is.True);
            Assert.That(Gone(), Is.EqualTo(new[] { false, false }), "taken over by another TweakHub change");

            Assert.That(await service.RestoreValuesAsync(group), Is.True);
            Assert.That((key.GetValue("A"), key.GetValue("B")), Is.EqualTo(((object)1, (object)9)), "the values from before the first apply");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, false);
            if (Directory.Exists(dataPath)) Directory.Delete(dataPath, true);
        }
    }

    [Test]
    public async Task FailedGroupWriteKeepsAnEarlierSuccessfulApply()
    {
        var id = Guid.NewGuid().ToString("N");
        var subKey = $@"Software\TweakHubTests\{id}";
        var path = $@"HKCU\{subKey}";
        var dataPath = Path.Combine(Path.GetTempPath(), $"TweakHubTests-{id}");
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(subKey))
                key!.SetValue("First", 1, RegistryValueKind.DWord);
            var service = new RegistryService(dataPath);
            service.Initialize();
            Assert.That(await service.ApplyValuesWithBackupAsync([new RegistryValueChange(path, "First", 5)]), Is.True);

            // First is written, then the over-long value name makes the script throw.
            var failed = await service.ApplyValuesWithBackupAsync([new RegistryValueChange(path, "First", 7), new RegistryValueChange(path, new string('x', 20000), 1)]);

            Assert.That(failed, Is.False);
            using (var current = Registry.CurrentUser.OpenSubKey(subKey))
            {
                Assert.That(current!.GetValue("First"), Is.EqualTo(5), "back to the earlier apply, not the original");
                Assert.That(current.GetValueNames(), Is.EquivalentTo(new[] { "First" }));
            }
            Assert.That(service.IsAtOriginal(path, "First"), Is.False, "the original is still backed up");
            Assert.That(service.IsAtOriginal(path, new string('x', 20000)), Is.Null, "a backup created by the failed attempt is dropped");
            Assert.That(await service.RestoreValuesAsync([new RegistryValueChange(path, "First", 5)]), Is.True);
            using var restored = Registry.CurrentUser.OpenSubKey(subKey);
            Assert.That(restored!.GetValue("First"), Is.EqualTo(1));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, false);
            if (Directory.Exists(dataPath)) Directory.Delete(dataPath, true);
        }
    }

    [Test]
    public async Task RestoreRefusesExternalChangeOfRegistryKindAndKeepsPersistentBackup()
    {
        var id = Guid.NewGuid().ToString("N");
        var subKey = $@"Software\TweakHubTests\{id}";
        var path = $@"HKCU\{subKey}";
        var dataPath = Path.Combine(Path.GetTempPath(), $"TweakHubTests-{id}");
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(subKey);
            key.SetValue("First", 1, RegistryValueKind.DWord);
            key.SetValue("Second", 2, RegistryValueKind.DWord);
            var service = new RegistryService(dataPath);
            service.Initialize();
            var changes = new RegistryValueChange[] { new(path, "First", 5), new(path, "Second", 6) };
            Assert.That(await service.ApplyValuesWithBackupAsync(changes), Is.True);
            key.SetValue("Second", 6L, RegistryValueKind.QWord);

            var restarted = new RegistryService(dataPath);
            restarted.Initialize();
            Assert.That(await restarted.RestoreValuesAsync(changes), Is.False);
            Assert.That(key.GetValue("First"), Is.EqualTo(5), "preflight protects the group");
            Assert.That(key.GetValueKind("Second"), Is.EqualTo(RegistryValueKind.QWord));
            Assert.That(restarted.BackupCount, Is.EqualTo(2));

            key.SetValue("Second", 6, RegistryValueKind.DWord);
            Assert.That(await restarted.RestoreValuesAsync(changes), Is.True);
            Assert.That(key.GetValue("First"), Is.EqualTo(1));
            Assert.That(key.GetValue("Second"), Is.EqualTo(2));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, false);
            if (Directory.Exists(dataPath)) Directory.Delete(dataPath, true);
        }
    }

    [Test]
    public async Task LegacyBackupRequiresMatchingExpectedTypeAndValue()
    {
        var id = Guid.NewGuid().ToString("N");
        var subKey = $@"Software\TweakHubTests\{id}";
        var path = $@"HKCU\{subKey}";
        var dataPath = Path.Combine(Path.GetTempPath(), $"TweakHubTests-{id}");
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(subKey);
            key.SetValue("Setting", 5L, RegistryValueKind.QWord);
            JsonStore.Save(Path.Combine(dataPath, "registry-backup.json"), new[]
            {
                new { KeyPath = path, ValueName = "Setting", Existed = true, Kind = RegistryValueKind.DWord, Data = "1" }
            });
            var service = new RegistryService(dataPath);
            service.Initialize();
            RegistryValueChange[] expected = [new(path, "Setting", 5)];

            var error = await service.RestoreValuesWithDetailsAsync(expected, expected);
            Assert.That(error, Is.EqualTo(TweakHub.Localization.L.Get("Tweaks:RegistryBackupRetained")));
            Assert.That(File.ReadAllText(Path.Combine(dataPath, "operations.jsonl")), Does.Contain(JsonSerializer.Serialize(error)));
            Assert.That(service.BackupCount, Is.EqualTo(1));
            key.SetValue("Setting", 5, RegistryValueKind.DWord);
            Assert.That(await service.RestoreValuesAsync(expected), Is.False);
            Assert.That(service.BackupCount, Is.EqualTo(1));
            Assert.That(await service.RestoreValuesAsync(expected, expected), Is.True);
            Assert.That(key.GetValue("Setting"), Is.EqualTo(1));
            Assert.That(service.BackupCount, Is.Zero);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, false);
            if (Directory.Exists(dataPath)) Directory.Delete(dataPath, true);
        }
    }

    [Test]
    public void PresetCannotTakeOverAnIndividualActiveToggleBackup()
    {
        var id = Guid.NewGuid().ToString("N");
        var subKey = $@"Software\TweakHubTests\{id}";
        var path = $@"HKCU\{subKey}";
        var dataPath = Path.Combine(Path.GetTempPath(), $"TweakHubTests-{id}");
        try
        {
            const string value = "ExcludeWUDriversInQualityUpdate";
            var service = new RegistryService(dataPath);
            service.Initialize();
            Assert.That(service.ApplyValueWithBackup(path, value, 1), Is.True);
            Assert.That(service.TryReservePresetValues([new(path, value, null)], () => false), Is.False);
            Assert.That(service.RestoreRegistryValue(path, value), Is.True);
            Assert.That(service.TryReservePresetValues([new(path, value, null)], () => false), Is.True);
            Assert.That(service.IsAtOriginal(path, value), Is.True);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, false);
            if (Directory.Exists(dataPath)) Directory.Delete(dataPath, true);
        }
    }
}
