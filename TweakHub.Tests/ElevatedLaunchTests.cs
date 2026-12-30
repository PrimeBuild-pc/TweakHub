using System.IO;
using System.Runtime.InteropServices;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

/// <summary>Everything about the elevated start that can be checked without a prompt, a task or an elevated process.</summary>
public class ElevatedLaunchTests
{
    private const string Sid = "S-1-5-21-1-2-3-1001";
    private static readonly string Exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TweakHub", "TweakHub.exe");

    [TestCase(new string[0], true)]
    [TestCase(new[] { "--other" }, true)]
    [TestCase(new[] { "--elevated" }, false)]
    [TestCase(new[] { "--elevated", "--other" }, false)]
    [TestCase(new[] { "--restart" }, false)]
    [TestCase(new[] { "--restart", "--run-playbook", "id", "fingerprint" }, false)]
    public void ARestartedOrElevatedCopyNeverAsksAgain(string[] arguments, bool expected) =>
        Assert.That(ElevatedLaunch.ShouldElevate(arguments), Is.EqualTo(expected));

    [TestCase(true, true, true, 0, "activate", true)]
    [TestCase(false, true, true, 0, "activate,task", true)]
    [TestCase(false, false, true, 0, "activate,task,uac", true)]
    [TestCase(false, false, false, 0, "activate,task,uac", false)] // UAC declined: this copy opens as it is
    [TestCase(false, true, true, 1, "activate,uac", true)] // the task never receives arguments
    public void TheStartTriesTheCheapestWayFirst(bool running, bool task, bool uac, int arguments, string expected, bool handedOver)
    {
        var calls = new List<string>();
        bool Call(string name, bool result) { calls.Add(name); return result; }
        var result = ElevatedLaunch.HandOver(Enumerable.Repeat("--argument", arguments).ToArray(),
            () => Call("activate", running), () => Call("task", task), _ => Call("uac", uac));
        Assert.Multiple(() =>
        {
            Assert.That(string.Join(",", calls), Is.EqualTo(expected));
            Assert.That(result, Is.EqualTo(handedOver));
        });
    }

    [Test]
    public void OnlyProgramFilesCanHoldTheTaskTarget()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var real = Directory.EnumerateFiles(Path.Combine(programFiles, "Windows Defender"), "*.exe").FirstOrDefault()
            ?? Directory.EnumerateFiles(programFiles, "*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2 }).First();
        Assert.Multiple(() =>
        {
            Assert.That(ElevatedLaunch.IsProtectedPath(real), Is.True);
            Assert.That(ElevatedLaunch.IsProtectedPath(null), Is.False);
            Assert.That(ElevatedLaunch.IsProtectedPath("TweakHub.exe"), Is.False);
            Assert.That(ElevatedLaunch.IsProtectedPath(Environment.ProcessPath), Is.False);
            Assert.That(ElevatedLaunch.IsProtectedPath(programFiles + @"Other\TweakHub.exe"), Is.False);
            Assert.That(ElevatedLaunch.IsProtectedPath(Path.Combine(programFiles, "..", "Temp", "TweakHub.exe")), Is.False);
            Assert.That(ElevatedLaunch.IsProtectedPath(Path.Combine(programFiles, "TweakHub-missing", "TweakHub.exe")), Is.False);
        });
    }

    [Test]
    public void TaskRunsOnlyTheFixedCommandAsSystem()
    {
        var xml = ElevatedLaunch.BuildTaskXml(Exe, Sid);
        Assert.Multiple(() =>
        {
            Assert.That(ElevatedLaunch.IsOurTask(xml, Exe, Sid), Is.True);
            Assert.That(xml, Does.Contain("<UserId>S-1-5-18</UserId>"));
            Assert.That(xml, Does.Not.Contain("Trigger"), "on demand only");
            Assert.That(xml, Does.Not.Contain("$(Arg"), "nothing from the caller");
            Assert.That(ElevatedLaunch.IsOurTask(xml, Exe, "S-1-5-21-1-2-3-1002"), Is.False);
            Assert.That(ElevatedLaunch.IsOurTask(xml, @"C:\Other\TweakHub.exe", Sid), Is.False);
            Assert.That(ElevatedLaunch.IsOurTask(xml.Replace("S-1-5-18", Sid), Exe, Sid), Is.False);
            Assert.That(ElevatedLaunch.IsOurTask(xml.Replace("</Exec>", "</Exec><Exec><Command>cmd.exe</Command></Exec>"), Exe, Sid), Is.False);
            Assert.That(ElevatedLaunch.IsOurTask("not xml", Exe, Sid), Is.False);
        });
    }

    // TASK_VALIDATE_ONLY: Task Scheduler reads the definition and registers nothing.
    [Test]
    public void TaskSchedulerAcceptsTheDefinition()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        service.Connect();
        dynamic folder = service.GetFolder("\\");
        const int validateOnly = 1, serviceAccount = 5;
        Assert.DoesNotThrow(() => folder.RegisterTask("TweakHub_Validate", ElevatedLaunch.BuildTaskXml(Exe, Sid), validateOnly, null, null, serviceAccount, null));
        Assert.Throws<COMException>(() => folder.RegisterTask("TweakHub_Validate",
            ElevatedLaunch.BuildTaskXml(Exe, Sid).Replace("Parallel", "Wrong"), validateOnly, null, null, serviceAccount, null));
    }

    [Test]
    public void OnlyAdministratorsMayChangeTheTask()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ElevatedLaunch.IsLockedDown(ElevatedLaunch.BuildTaskSecurity(Sid)), Is.True);
            // What Task Scheduler returns: the same rights, mapped.
            Assert.That(ElevatedLaunch.IsLockedDown($"O:BAG:BAD:(A;;FA;;;SY)(A;;FA;;;BA)(A;;0x1200a9;;;{Sid})"), Is.True);
            Assert.That(ElevatedLaunch.IsLockedDown($"O:{Sid}G:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)"), Is.False, "an owner can rewrite the permissions");
            Assert.That(ElevatedLaunch.IsLockedDown($"O:BAG:BAD:P(A;;FA;;;BA)(A;;FA;;;{Sid})"), Is.False);
            Assert.That(ElevatedLaunch.IsLockedDown($"O:BAG:BAD:P(A;;FA;;;BA)(A;;GWGR;;;{Sid})"), Is.False);
            Assert.That(ElevatedLaunch.IsLockedDown("O:BAG:BAD:P(A;;FA;;;BA)(A;;0x1201bf;;;BU)"), Is.False);
            Assert.That(ElevatedLaunch.IsLockedDown("O:BAG:BA"), Is.False, "no list at all allows everything");
            Assert.That(ElevatedLaunch.IsLockedDown("broken"), Is.False);
        });
    }

    [Test]
    public void AnAcceptedTaskThatOpensNothingFallsBack()
    {
        var checks = 0;
        Assert.Multiple(() =>
        {
            Assert.That(ElevatedLaunch.WaitForStart(() => ++checks == 3, () => false, TimeSpan.FromSeconds(10)), Is.True);
            Assert.That(ElevatedLaunch.WaitForStart(() => false, () => false, TimeSpan.FromMilliseconds(300)), Is.False);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Assert.That(ElevatedLaunch.WaitForStart(() => false, () => true, TimeSpan.FromSeconds(30)), Is.False);
            Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)), "a refusal does not wait for the timeout");
        });
    }

    [Test]
    public void TheElevatedCopyGetsNoVariableTheUserCanSet()
    {
        var environment = ElevatedLaunch.BuildEnvironment(
            [new("Path", @"C:\Windows"), new("USERNAME", "PC$"), new("temp", @"C:\Windows\Temp"), new("USERPROFILE", @"C:\Windows\system32\config\systemprofile")],
            @"PC\anna", @"D:\Users\anna", @"D:\Users\anna\AppData\Roaming", @"D:\Users\anna\AppData\Local");
        Assert.Multiple(() =>
        {
            Assert.That(environment["PATH"], Is.EqualTo(@"C:\Windows"));
            Assert.That(environment["USERNAME"], Is.EqualTo("anna"));
            Assert.That(environment["USERDOMAIN"], Is.EqualTo("PC"));
            Assert.That(environment["TEMP"], Is.EqualTo(@"D:\Users\anna\AppData\Local\Temp"));
            Assert.That(environment["USERPROFILE"], Is.EqualTo(@"D:\Users\anna"));
            Assert.That(environment["HOMEDRIVE"] + environment["HOMEPATH"], Is.EqualTo(@"D:\Users\anna"));
            Assert.That(environment.Keys, Has.None.StartsWith("DOTNET_").And.None.StartsWith("CORECLR_").And.None.StartsWith("COMPlus_"));
            Assert.That(ElevatedLaunch.EnvironmentBlock([new("A", "1"), new("B", "2")]), Is.EqualTo("A=1\0B=2\0\0"));
        });
    }

    [Test]
    public void TheBrokerRefusesEveryoneButSystem() => Assert.That(ElevatedLaunch.RunBroker(PowerShellService.CurrentUserSid), Is.EqualTo(5));

    [Test]
    public void ASecondCopyReachesTheOpenOne()
    {
        var folder = Path.Combine(Path.GetTempPath(), "TweakHubInstance-" + Guid.NewGuid().ToString("N"));
        using var asked = new AutoResetEvent(false);
        Assert.That(RunningInstance.Activate(folder), Is.False);
        using (var instance = RunningInstance.Listen(folder, () => asked.Set()))
        {
            Assert.That(instance, Is.Not.Null);
            for (var i = 0; i < 2; i++)
            {
                Assert.That(RunningInstance.Activate(folder.ToUpperInvariant() + "\\"), Is.True);
                Assert.That(asked.WaitOne(TimeSpan.FromSeconds(10)), Is.True);
            }
            Assert.That(RunningInstance.Activate(folder + "2"), Is.False, "another data folder is another TweakHub");
        }
        Assert.That(RunningInstance.Activate(folder), Is.False);
    }

    [Test]
    public void ManifestAndInstallerFollowTheSameDesign()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "TweakHub.sln"))) root = Path.GetDirectoryName(root.TrimEnd('\\'))!;
        Assert.Multiple(() =>
        {
            // highestAvailable would ask before any code could use the task.
            Assert.That(File.ReadAllText(Path.Combine(root, "app.manifest")), Does.Contain("level=\"asInvoker\""));
            Assert.That(File.ReadAllText(Path.Combine(root, "installer", "TweakHub.iss")), Does.Contain($"Pos('{ElevatedLaunch.TaskPrefix}', Name) = 1"));
            Assert.That(File.ReadAllText(Path.Combine(root, "installer", "TweakHub.iss")),
                Does.Contain($"Parameters: \"{App.UninstallCleanupArgument}\""));
        });
    }
}
