using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

/// <summary>Runs the real scripts against keys of the current user that look like service keys; HKLM is never written.</summary>
public class NetworkServicesTests
{
    private const RegistryRights LockedRights = RegistryRights.SetValue | RegistryRights.CreateSubKey | RegistryRights.Delete;
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Guests = new(WellKnownSidType.BuiltinGuestsSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);
    private string _root = "";
    private string Services => _root + @"\Services";
    private string Backup => _root + @"\Backup";

    [SetUp]
    public void CreateKeys()
    {
        _root = $@"Software\TweakHubTests\{Guid.NewGuid():N}";
        Create("NetSetupSvc", 4, LocalSystem, Guests);
        Create("Dhcp", 4);
        Create("lltdio", 2, LocalSystem);
        Create("nsi", 3);
        Create("NotOurs", 4, LocalSystem);
    }

    [TearDown]
    public void DeleteKeys()
    {
        // The owner can always change the permissions, so a test key that denies everything can be opened again.
        foreach (var path in new[] { Services, Services + @"\Dhcp" })
        {
            using var key = Registry.CurrentUser.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadPermissions | RegistryRights.ChangePermissions);
            if (key is null) continue;
            var security = key.GetAccessControl(AccessControlSections.Access);
            security.PurgeAccessRules(Users);
            security.PurgeAccessRules(LocalSystem);
            key.SetAccessControl(security);
        }
        Registry.CurrentUser.DeleteSubKeyTree(_root, false);
    }

    private static void SetOwnerToCurrentUser(string path)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadPermissions | RegistryRights.TakeOwnership)!;
        var security = key.GetAccessControl(AccessControlSections.Owner);
        security.SetOwner(System.Security.Principal.WindowsIdentity.GetCurrent().User!);
        key.SetAccessControl(security);
    }

    private void Deny(string path, SecurityIdentifier sid, RegistryRights rights)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ReadPermissions | RegistryRights.ChangePermissions)!;
        var security = key.GetAccessControl(AccessControlSections.Access);
        security.AddAccessRule(new(sid, rights, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Deny));
        key.SetAccessControl(security);
    }

    private static async Task<string> RunAndFail(string script)
    {
        var result = await PowerShellService.Instance.ExecuteScriptAsync(script, timeout: TimeSpan.FromMinutes(1));
        Assert.That(result.Success, Is.False, result.Output);
        Assert.That(result.Output, Does.Not.Contain("VERIFIED"));
        return result.Error + result.Output;
    }

    private void Create(string name, int start, params SecurityIdentifier[] denied)
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"{Services}\{name}");
        key.SetValue("Start", start, RegistryValueKind.DWord);
        if (denied.Length == 0) return;
        var security = key.GetAccessControl();
        foreach (var sid in denied)
            security.AddAccessRule(new(sid, LockedRights, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Deny));
        key.SetAccessControl(security);
    }

    private (int Start, string[] Denied) State(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{Services}\{name}")!;
        return ((int)key.GetValue("Start")!, key.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<RegistryAccessRule>()
            .Where(rule => rule.AccessControlType == AccessControlType.Deny).Select(rule => $"{rule.IdentityReference.Value} {rule.RegistryRights} {rule.InheritanceFlags}").Order().ToArray());
    }

    private static async Task<string> Run(string script)
    {
        var result = await PowerShellService.Instance.ExecuteScriptAsync(script, timeout: TimeSpan.FromMinutes(1));
        Assert.That(result.Success, Is.True, result.Output + result.Error);
        return result.Output;
    }

    [Test]
    public void ReadFindsDisabledAndLockedKeysAndSkipsMissingOnes()
    {
        var states = NetworkServices.Read(Registry.CurrentUser, Services);
        Assert.That(states, Is.EqualTo(new NetworkServiceState[]
        {
            new("NetSetupSvc", 4, true), new("Dhcp", 4, false), new("nsi", 3, false), new("lltdio", 2, true)
        }));
    }

    [Test]
    public async Task RepairUnlocksAndEnablesAndUndoPutsTheSameStateBack()
    {
        string[] names = ["NetSetupSvc", "Dhcp", "lltdio", "nsi", "NotOurs"];
        var before = names.ToDictionary(name => name, State);

        var output = await Run(NetworkServices.RepairScript("CurrentUser", Services, Backup));
        Assert.Multiple(() =>
        {
            Assert.That(output, Does.Contain("VERIFIED:3 network services"));
            Assert.That(State("NetSetupSvc").Start, Is.EqualTo(3));
            Assert.That(State("NetSetupSvc").Denied, Has.Length.EqualTo(1).And.All.StartsWith(Guests.Value), "an entry that does not block Windows stays");
            Assert.That(State("Dhcp").Start, Is.EqualTo(2));
            Assert.That(State("lltdio"), Is.EqualTo((2, Array.Empty<string>())).Using<(int, string[])>((a, b) => a.Item1 == b.Item1 && a.Item2.SequenceEqual(b.Item2)));
            Assert.That(State("nsi").Start, Is.EqualTo(3), "a service that is not disabled keeps its start type");
            Assert.That(State("NotOurs").Denied, Is.EqualTo(before["NotOurs"].Denied));
        });

        // A second run finds nothing and must not replace the saved original.
        Assert.That(await Run(NetworkServices.RepairScript("CurrentUser", Services, Backup)), Does.Contain("nothing was changed"));

        Assert.That(await Run(NetworkServices.UndoScript("CurrentUser", Services, Backup)), Does.Contain("VERIFIED:The saved state of 3"));
        foreach (var name in names)
        {
            Assert.That(State(name).Start, Is.EqualTo(before[name].Start), name);
            Assert.That(State(name).Denied, Is.EqualTo(before[name].Denied), name);
        }
        Assert.That(await Run(NetworkServices.UndoScript("CurrentUser", Services, Backup)), Does.Contain("VERIFIED:The saved state of 0"));
    }

    [Test]
    public async Task AnInheritedBlockIsReportedAndNeverCalledRepaired()
    {
        Deny(Services, LocalSystem, LockedRights);
        Assert.That(NetworkServices.Read(Registry.CurrentUser, Services).Select(service => (service.Name, service.Obstacle)), Has.Member(("nsi", NetworkServices.InheritedObstacle)));

        var error = await RunAndFail(NetworkServices.RepairScript("CurrentUser", Services, Backup));
        Assert.Multiple(() =>
        {
            Assert.That(error, Does.Contain("nsi: ").And.Contain("inherited"));
            Assert.That(State("Dhcp").Start, Is.EqualTo(4), "a service that stays blocked is not half repaired");
            Assert.That(State("NetSetupSvc").Denied.Count(rule => rule.StartsWith(LocalSystem.Value)), Is.EqualTo(2), "its own entry stays too");
            Assert.That(Registry.CurrentUser.OpenSubKey(Backup), Is.Null, "nothing was changed, so nothing is there to undo");
        });
    }

    [Test]
    public async Task ABlockOnThePermissionsThemselvesIsReportedAndNotOfferedAsRepairable()
    {
        // Elevated, as in CI, a new key belongs to Administrators, who can then change its permissions whatever they say.
        SetOwnerToCurrentUser(Services + @"\nsi");
        Deny(Services + @"\nsi", Users, RegistryRights.ChangePermissions);
        Deny(Services + @"\Dhcp", Users, RegistryRights.FullControl);
        var states = NetworkServices.Read(Registry.CurrentUser, Services).ToDictionary(service => service.Name);
        Assert.Multiple(() =>
        {
            Assert.That(states["nsi"], Is.EqualTo(new NetworkServiceState("nsi", 3, true) { Obstacle = NetworkServices.PermissionObstacle }));
            Assert.That(states["Dhcp"], Is.EqualTo(new NetworkServiceState("Dhcp", null, true) { Obstacle = NetworkServices.PermissionObstacle }), "it cannot even be read");
            Assert.That(states["lltdio"].Obstacle, Is.Empty, "an entry on the key itself can be removed");
        });
        var error = await RunAndFail(NetworkServices.RepairScript("CurrentUser", Services, Backup));
        Assert.Multiple(() =>
        {
            Assert.That(error, Does.Contain("Dhcp: "));
            Assert.That(State("NetSetupSvc").Start, Is.EqualTo(3), "the services that can be repaired still are");
        });
    }

    [Test]
    public async Task UndoFailsWhenADenyEntryDidNotComeBack()
    {
        await Run(NetworkServices.RepairScript("CurrentUser", Services, Backup));
        // Stands in for anything that lets the write go through without the entry being there afterwards.
        var script = NetworkServices.UndoScript("CurrentUser", Services, Backup).Replace("$security.AddAccessRule(", "[void](");
        Assert.That(await RunAndFail(script), Does.Contain("lltdio: "));
        using var saved = Registry.CurrentUser.OpenSubKey(Backup + @"\lltdio");
        Assert.That(saved, Is.Not.Null, "the saved state stays for another try");
    }

    [Test]
    public async Task UndoDoesNotInventAStartTypeForAKeyThatHadNone()
    {
        using (var key = Registry.CurrentUser.OpenSubKey($@"{Services}\lltdio", writable: true)!) key.DeleteValue("Start");

        await Run(NetworkServices.RepairScript("CurrentUser", Services, Backup));
        await Run(NetworkServices.UndoScript("CurrentUser", Services, Backup));

        using var after = Registry.CurrentUser.OpenSubKey($@"{Services}\lltdio")!;
        Assert.That(after.GetValue("Start"), Is.Null);
    }

    [Test]
    public void EveryCoreServiceInTheTableExistsOnThisWindows() =>
        // Read-only, against the real registry: a misspelled name would otherwise never be found or repaired.
        Assert.That(NetworkServices.Read().Select(service => service.Name),
            Is.SupersetOf(NetworkServices.Defaults.Where(service => service.Core).Select(service => service.Name)));
}
