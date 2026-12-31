using System.IO;
using Microsoft.Win32;
using NUnit.Framework;
using TweakHub.Localization;
using TweakHub.Models;
using TweakHub.Services;

namespace TweakHub.Tests;

public class ManualUpdatesTests
{
    private string _subKey = null!;
    private string _dataPath = null!;
    private RegistryService _registry = null!;
    private RegistryValueChange[] _switch = null!;

    [SetUp]
    public void SetUp()
    {
        var id = Guid.NewGuid().ToString("N");
        _subKey = $@"Software\TweakHubTests\{id}";
        _dataPath = Path.Combine(Path.GetTempPath(), $"TweakHubTests-{id}");
        _registry = new RegistryService(_dataPath);
        _registry.Initialize();
        // The real values, moved to a throwaway user key.
        _switch = [.. TweakService.GetCompositeRegistryChanges("manual_windows_updates")
            .Select(change => change with { KeyPath = $@"HKCU\{_subKey}" })];
    }

    [TearDown]
    public void TearDown()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_subKey, false);
        if (Directory.Exists(_dataPath)) Directory.Delete(_dataPath, true);
    }

    [Test]
    public void WritesNotifyOnlyPoliciesAndAgreesWithTheWindowsUpdateModes()
    {
        var policies = TweakService.GetCompositeRegistryChanges("manual_windows_updates");
        Assert.That(policies.Select(change => (change.ValueName, change.Value)), Is.EqualTo(new (string, object?)[]
            { ("AUOptions", 2), ("NoAutoRebootWithLoggedOnUsers", 1), ("NoAutoUpdate", null) }));
        Assert.That(policies.All(change => WindowsUpdatePresetService.IncludesRegistryValue(change.KeyPath, change.ValueName)), Is.True);

        bool ReadsAsOn(WindowsUpdatePreset preset) => policies.All(policy =>
            Equals(WindowsUpdatePresetService.ExpectedRegistryValues(preset)
                .Single(value => value.ValueName == policy.ValueName && value.KeyPath.Contains(@"\AU")).Value, policy.Value));
        Assert.That(ReadsAsOn(WindowsUpdatePreset.Security), Is.True);
        Assert.That(ReadsAsOn(WindowsUpdatePreset.Default), Is.False);
        Assert.That(ReadsAsOn(WindowsUpdatePreset.Disabled), Is.False);
        Assert.That(TweakService.IsRecommended(new() { Id = "manual_windows_updates", Evidence = TweakEvidence.Documented, Cost = TweakCost.Small }), Is.False);
    }

    [Test]
    public async Task OnThenOffPutsTheOldValuesBack()
    {
        Write(3, null, 0);
        Assert.That(await Set(true, presetSnapshot: false), Is.Null);
        Assert.That(Read(), Is.EqualTo(new object?[] { 2, 1, null }));
        Assert.That(await Set(false, presetSnapshot: false), Is.Null);
        Assert.That(Read(), Is.EqualTo(new object?[] { 3, null, 0 }));
    }

    [TestCase(null, null, null, TestName = "Default mode")]
    [TestCase(2, 1, null, TestName = "Security mode")]
    [TestCase(1, null, 1, TestName = "Disabled mode, then Default")]
    public async Task OffAfterAModeKeepsThatModeRestorable(int? options, int? noReboot, int? noAuto)
    {
        Write(4, null, null);
        Assert.That(await Set(true, presetSnapshot: false), Is.Null);
        ApplyMode(options, noReboot, noAuto);
        if (noAuto == 1) ApplyMode(null, null, null);

        Assert.That(await Set(false, presetSnapshot: true), Is.Null);
        Assert.That(Read(), Is.EqualTo(new object?[] { 4, null, null }));
        Assert.That(await RestoreMode(), Is.Null);
        Assert.That(Read(), Is.EqualTo(new object?[] { 4, null, null }));
    }

    [Test]
    public async Task OffInSecurityModeOnACleanPcThenRestoreLeavesNothingBehind()
    {
        ApplyMode(2, 1, null);
        Assert.That(await Set(false, presetSnapshot: true), Is.Null);
        Assert.That(Read(), Is.EqualTo(new object?[] { null, null, null }));
        Assert.That(await Set(true, presetSnapshot: true), Is.Null);
        Assert.That(await RestoreMode(), Is.Null);
        Assert.That(Read(), Is.EqualTo(new object?[] { null, null, null }));
    }

    [Test]
    public async Task OffWorksWhenTheUserAlreadyHadManualUpdatesAndRestoreReturnsThem()
    {
        Write(2, 1, null);
        ApplyMode(2, 1, null);
        Assert.That(await Set(false, presetSnapshot: true), Is.Null);
        Assert.That(Read(), Is.EqualTo(new object?[] { null, null, null }));
        Assert.That(await RestoreMode(), Is.Null);
        Assert.That(Read(), Is.EqualTo(new object?[] { 2, 1, null }));
    }

    [Test]
    public async Task OffWithoutABackupChangesNothingAndSaysSo()
    {
        Write(2, 1, null);
        Assert.That(await Set(false, presetSnapshot: false), Is.EqualTo(L.Get("Tweaks:NoBackupAvailable")));
        Assert.That(Read(), Is.EqualTo(new object?[] { 2, 1, null }));
    }

    [Test]
    public async Task DisabledModeRefusesAndChangesNothing()
    {
        Write(1, null, 1);
        RegistryValueChange[] disabled = [_switch[0] with { Value = 1 }, _switch[2] with { Value = 1 }];
        Assert.That(await TweakService.SetManualUpdatesAsync(_registry, true, true, _switch, disabled),
            Is.EqualTo(L.Get("Tweaks:ManualUpdatesDisabledMode")));
        Assert.That(Read(), Is.EqualTo(new object?[] { 1, null, 1 }));
        Assert.That(_registry.HasBackup(_switch[0].KeyPath, "AUOptions"), Is.False);
    }

    [Test]
    public async Task RefusesWhileAModeIsBeingAppliedAndWorksAfterwards()
    {
        var modes = new WindowsUpdatePresetService("missing.ps1", Path.Combine(_dataPath, "none.json"), () => false);
        var running = new TaskCompletionSource<string?>();
        var mode = modes.RunExclusiveAsync(_ => running.Task);
        Write(4, null, null);

        Assert.That(await modes.RunExclusiveAsync(_ => Set(true, presetSnapshot: false)),
            Is.EqualTo(L.Get("Tweaks:TweakOperationBusy")));
        Assert.That(Read(), Is.EqualTo(new object?[] { 4, null, null }));

        running.SetResult(null);
        await mode;
        Assert.That(await modes.RunExclusiveAsync(_ => Set(true, presetSnapshot: false)), Is.Null);
        Assert.That(Read(), Is.EqualTo(new object?[] { 2, 1, null }));
    }

    [Test]
    public async Task RestoreAllDoesNotTakeTheSwitchBackupsForAnOldPreset()
    {
        RegistryValueChange[] preset = [.. TweakService.GetCompositeRegistryChanges("windows_update_security_preset")
            .Select(change => change with { KeyPath = $@"HKCU\{_subKey}" })];
        Write(3, null, 0);
        Assert.That(await Set(true, presetSnapshot: false), Is.Null);
        Assert.That(TweakService.HasLegacyPresetBackup(_registry, preset), Is.False);

        _registry.CreateBackupValues(preset);
        Assert.That(TweakService.HasLegacyPresetBackup(_registry, preset), Is.True);
    }

    private Task<string?> Set(bool enable, bool presetSnapshot) =>
        TweakService.SetManualUpdatesAsync(_registry, enable, presetSnapshot, _switch,
            [_switch[0] with { Value = 1 }, _switch[2] with { Value = 1 }]);

    // What WindowsUpdatePresetService does around its script: keep the originals, write, remember what was written.
    private void ApplyMode(int? options, int? noReboot, int? noAuto)
    {
        _registry.CreateBackupValues(_switch);
        Write(options, noReboot, noAuto);
        _registry.RememberWrites([_switch[0] with { Value = options }, _switch[1] with { Value = noReboot },
            _switch[2] with { Value = noAuto }]);
    }

    private Task<string?> RestoreMode() => _registry.RestoreValuesWithDetailsAsync(_switch, presetRestore: true);

    private void Write(params int?[] values)
    {
        using var key = Registry.CurrentUser.CreateSubKey(_subKey);
        for (var i = 0; i < values.Length; i++)
            if (values[i] is { } value) key.SetValue(_switch[i].ValueName, value, RegistryValueKind.DWord);
            else key.DeleteValue(_switch[i].ValueName, false);
    }

    private object?[] Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_subKey);
        return [.. _switch.Select(change => key?.GetValue(change.ValueName))];
    }
}
