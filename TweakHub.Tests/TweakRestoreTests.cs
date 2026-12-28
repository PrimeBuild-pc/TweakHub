using Microsoft.Win32;
using NUnit.Framework;
using TweakHub.Localization;
using TweakHub.Models;
using TweakHub.Services;

namespace TweakHub.Tests;

/// <summary>
/// Turning a tweak off, with made-up tweaks on keys below HKCU\Software\TweakHubTests only. No tweak of the real catalogue is
/// ever switched here. Backups go to the test's own data folder.
/// </summary>
[NonParallelizable]
public class TweakRestoreTests
{
    private string _subKey = "", _id = "";
    private string KeyPath => @"HKEY_CURRENT_USER\" + _subKey;
    private static string NoBackup => L.Get("Tweaks:NoBackupAvailable");
    private static string StillOn => L.Get("Tweaks:RestoredButStillOn");

    [SetUp]
    public void SetUp()
    {
        _id = "test_" + Guid.NewGuid().ToString("N");
        _subKey = @"Software\TweakHubTests\" + _id;
        Registry.CurrentUser.CreateSubKey(_subKey).Dispose();
        TweakService.Instance.LoadTweaks();
    }

    [TearDown]
    public async Task TearDown()
    {
        foreach (var (key, name) in RegistryService.Instance.BackedUpValues
            .Where(value => value.KeyPath.Equals(KeyPath, StringComparison.OrdinalIgnoreCase)).ToList())
            Assert.That(await RegistryService.Instance.RestoreValuesAsync([new(key, name, 1)], [new(key, name, 1)]), Is.True, "No backup is left behind");
        Registry.CurrentUser.DeleteSubKeyTree(_subKey, false);
        TweakService.TestGroups.Remove(_id);
        TweakService.Instance.LoadTweaks();
    }

    private RegistryValueChange[] Values(params string[] names) => names.Select(name => new RegistryValueChange(KeyPath, name, 1)).ToArray();

    private object? Read(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(_subKey);
        return key!.GetValue(name);
    }

    private void Write(params string[] names)
    {
        using var key = Registry.CurrentUser.CreateSubKey(_subKey);
        foreach (var name in names) key.SetValue(name, 1, RegistryValueKind.DWord);
    }

    /// <summary>A made-up tweak in the list, with the switch already moved to off as the binding does it.</summary>
    private PerformanceTweak Add(bool group)
    {
        var tweak = new PerformanceTweak
        {
            Id = _id, Name = "Test", Type = TweakType.Registry, RegistryPath = group ? "" : KeyPath, RegistryKey = group ? "" : "A",
            EnabledValue = group ? null : 1
        };
        if (group) TweakService.TestGroups[_id] = Values("A", "B", "C");
        TweakService.Instance.TweakCategories.Add(new TweakCategory { Tweaks = [tweak] });
        return tweak;
    }

    private static Task<string?> Off(PerformanceTweak tweak) => TweakService.Instance.ApplyTweakWithDetailsAsync(tweak, false);

    private Playbook OffPlaybook() => new()
    {
        Id = _id, Name = _id,
        Steps = [new() { Type = PlaybookStepType.Tweak, ReferenceId = "builtin:" + _id, Name = "Test", TargetEnabled = false }]
    };

    [TestCase(true, true, ExpectedResult = true)]
    [TestCase(true, false, ExpectedResult = false)] // the state is re-read while the tweak is being restored
    [TestCase(false, true, ExpectedResult = false)]
    public bool OnlyAnEnabledFocusedSwitchIsAUserToggle(bool hasFocus, bool isEnabled) =>
        TweakHub.Views.RegistryTweaksPage.IsUserToggle(hasFocus, isEnabled);

    [TestCase(true)]
    [TestCase(false)]
    public async Task ATweakSetByAnotherProgramIsNotReportedAsTurnedOff(bool group)
    {
        var tweak = Add(group);
        Write("A", "B", "C");
        Assert.That(await Off(tweak), Is.EqualTo(NoBackup));
        Assert.Multiple(() =>
        {
            Assert.That(tweak.IsEnabled, Is.True, "The switch shows what Windows really has");
            Assert.That(Read("A"), Is.EqualTo(1));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ATweakThatIsAlreadyOffNeedsNoBackup(bool group)
    {
        var tweak = Add(group);
        if (group) Write("B"); // one value of a group does not make it active
        Assert.That(await Off(tweak), Is.Null);
        Assert.That(tweak.IsEnabled, Is.False);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ATweakAppliedHereIsTurnedOffCompletely(bool group)
    {
        var tweak = Add(group);
        if (group) Write("B"); // already there, as a Windows default can be: its original state is the same
        Assert.That(await TweakService.Instance.ApplyTweakWithDetailsAsync(tweak, true), Is.Null);
        Assert.That(tweak.IsEnabled, Is.True);
        Assert.That(await Off(tweak), Is.Null);
        Assert.Multiple(() =>
        {
            Assert.That(tweak.IsEnabled, Is.False);
            Assert.That(Read("A"), Is.Null);
            Assert.That(Read("B"), group ? Is.EqualTo(1) : Is.Null);
            Assert.That(TweakService.HasBackup(tweak), Is.False);
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task APartialBackupIsCompleteOnlyWhenNothingOfTheTweakIsLeft(bool setElsewhere)
    {
        var tweak = Add(group: true);
        TweakService.TestGroups[_id] = Values("A", "B");
        Assert.That(await TweakService.Instance.ApplyTweakWithDetailsAsync(tweak, true), Is.Null);
        // A later version of the group has one more value.
        TweakService.TestGroups[_id] = Values("A", "B", "C");
        if (setElsewhere) Write("C");
        Assert.That(await Off(tweak), setElsewhere ? Does.StartWith(StillOn).And.Contains(KeyPath + " · C") : Is.Null);
        Assert.Multiple(() =>
        {
            Assert.That(new[] { Read("A"), Read("B"), Read("C") }, Is.EqualTo(new object?[] { null, null, setElsewhere ? 1 : null }),
                "What was saved is back, the rest is untouched");
            Assert.That(tweak.IsEnabled, Is.False);
            Assert.That(TweakService.HasBackup(tweak), Is.False);
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task AnOriginalThatAlreadyHadTheTweakLeavesItOnAndSaysSo(bool group)
    {
        var tweak = Add(group);
        Write("A", "B", "C");
        RegistryService.Instance.CreateBackupValues(group ? Values("A", "B", "C") : Values("A")); // what the Backup button does
        Assert.That(await Off(tweak), Does.StartWith(StillOn));
        Assert.That(tweak.IsEnabled, Is.True);
    }

    [Test]
    public async Task RestoringNothingIsNotASuccess() =>
        Assert.That(await RegistryService.Instance.RestoreValuesWithDetailsAsync([]), Is.EqualTo(NoBackup));

    [Test]
    public void TheNetworkPresetSetByAnotherProgramShowsAsOn()
    {
        var tweak = new PerformanceTweak { Id = _id, Type = TweakType.NetworkAdapter };
        Write("A", "B");
        TweakService.RefreshNetworkPreset(tweak, [new("test", "Ethernet", "Test", "Intel", false, true, Values("A", "B"))]);
        Assert.That(tweak.IsEnabled, Is.True, "The refusal is decided on this state");
        TweakService.RefreshNetworkPreset(tweak, [new("test", "Ethernet", "Test", "Intel", false, true, Values("A", "Z"))]);
        Assert.That(tweak.IsEnabled, Is.False);
    }

    [Test]
    public async Task APlaybookStopsAndExplainsInsteadOfCallingItDone()
    {
        Add(group: true);
        Write("A", "B", "C");
        var preview = (await PlaybookService.Instance.PreviewAsync(OffPlaybook())).Steps.Single();
        var result = await PlaybookService.Instance.ExecuteAsync(OffPlaybook());
        Assert.Multiple(() =>
        {
            Assert.That(preview.State, Is.EqualTo(PlaybookPreviewState.Unavailable));
            Assert.That(preview.Detail, Is.EqualTo(L.Get("Scripts:PlaybookPreviewNoBackup")));
            Assert.That(result.Success, Is.False);
            Assert.That(result.Details, Does.Contain(NoBackup));
        });
    }

    [Test]
    public async Task APlaybookPreviewRefusesAServiceThatIsDisabledButStillRunning()
    {
        Assume.That(TweakService.IsServiceStopped("SysMain"), Is.False, "Needs a running SysMain; it is only read");
        foreach (var category in TweakService.Instance.TweakCategories)
            foreach (var real in category.Tweaks.Where(item => item.Id == "disable_sysmain").ToList()) category.Tweaks.Remove(real);
        _id = "disable_sysmain"; // the made-up value below stands for the service start type
        Add(group: false);
        Write("A");

        var preview = (await PlaybookService.Instance.PreviewAsync(OffPlaybook())).Steps.Single();
        var result = await PlaybookService.Instance.ExecuteAsync(OffPlaybook());

        Assert.Multiple(() =>
        {
            Assert.That(preview.State, Is.EqualTo(PlaybookPreviewState.Unavailable));
            Assert.That(result.Success, Is.False);
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task APlaybookAcceptsATweakThatIsAlreadyOff(bool group)
    {
        Add(group);
        Assert.That((await PlaybookService.Instance.PreviewAsync(OffPlaybook())).Steps.Single().State, Is.EqualTo(PlaybookPreviewState.AtTarget));
        Assert.That((await PlaybookService.Instance.ExecuteAsync(OffPlaybook())).Success, Is.True);
    }
}
