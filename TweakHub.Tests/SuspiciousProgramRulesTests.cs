using System.IO;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class SuspiciousProgramRulesTests
{
    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static readonly string System32 = Environment.SystemDirectory;
    private static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly string AppData = Path.Combine(Profile, @"AppData\Roaming");
    private static readonly string Temp = Path.Combine(Profile, @"AppData\Local\Temp");

    private static NetworkConnection Online(string path, string status = "Valid", string remote = "8.8.8.8", string signer = "") =>
        new("TCP", "192.168.1.2", 50000, remote, 443, "Established", 1, Path.GetFileNameWithoutExtension(path), path)
        {
            SignatureStatus = status, Signer = signer, Trust = status == "Valid" ? TrustState.Signed : TrustState.Unsigned
        };

    private static StartupEntry Auto(string path, string status = "Valid", string? command = null, string kind = "Run") =>
        new(kind, "Entry", command ?? $"\"{path}\"", @"HKCU:\Run", path)
        {
            // The trust the real scan gives: script hosts and scripts are their own state.
            SignatureStatus = status, Trust = command is not null || path.EndsWith(".vbs") ? TrustState.ScriptHost : TrustState.Signed
        };

    private static IReadOnlyList<SuspiciousProgram> Run(NetworkConnection[]? connections = null, params StartupEntry[] startup) =>
        SuspiciousProgramRules.Evaluate(new SystemTriage(connections ?? [], startup, false));

    private static string[] Keys(SuspiciousProgram program) => program.Reasons.Select(reason => reason.Key).ToArray();

    [Test]
    public void SystemProcessNameOutsideItsFolderIsAWarning()
    {
        var program = Run([Online(Path.Combine(AppData, "svchost.exe"))]).Single();
        Assert.That(program.Level, Is.EqualTo(SuspicionLevel.Warning));
        Assert.That(Keys(program), Is.EqualTo(new[] { "SystemName" }));
        Assert.That(program.Reasons.Single().Detail, Is.EqualTo(System32).IgnoreCase);
    }

    [Test]
    public void WindowsProcessesInTheirOwnFoldersAreNotReported() => Assert.That(Run(
    [
        Online(Path.Combine(System32, "svchost.exe")), Online(Path.Combine(Windows, "explorer.exe")),
        Online(Path.Combine(Windows, @"SysWOW64\dllhost.exe")), Online(Path.Combine(System32, @"wbem\WmiPrvSE.exe")),
        Online(Path.Combine(Windows, @"System32\SVCHOST.EXE"))
    ]), Is.Empty);

    [Test]
    public void AChangedSignedFileIsAWarning() =>
        Assert.That(Keys(Run([Online(@"C:\Program Files\App\app.exe", "HashMismatch")]).Single()), Is.EqualTo(new[] { "BadSignature" }));

    [TestCase(@"C:\$Recycle.Bin\S-1-5-21-1\$R1.exe", "RecycleBin")]
    [TestCase(@"D:\files\invoice.pdf.exe", "DoubleExtension")]
    [TestCase(@"D:\files\photo.jpg .scr", "DoubleExtension")]
    public void HidingPlacesAndNamesAreWarnings(string path, string key)
    {
        var program = Run(null, Auto(path)).Single();
        Assert.That((program.Level, Keys(program).Single()), Is.EqualTo((SuspicionLevel.Warning, key)));
    }

    [TestCase(@"C:\Program Files\App\Foo.Bar.exe")]
    [TestCase(@"C:\Program Files\App\setup-1.2.exe")]
    public void DotsInAProgramNameAreOrdinary(string path) => Assert.That(Run(null, Auto(path)), Is.Empty);

    // PowerShell is not in System32, so its bare name is not resolved to a full path.
    [TestCase("powershell.exe")]
    [TestCase("pwsh")]
    public void ABareScriptHostNameIsStillJudged(string host)
    {
        var command = $@"{host} -File %TEMP%\x.ps1";
        var program = Run(null, Auto(SystemTriageService.ExtractExecutable(command), command: command)).SingleOrDefault();
        Assert.That(program is null ? [] : Keys(program), Is.EqualTo(new[] { "ScriptPath" }));
    }

    [Test]
    public void OnlyTheEntriesBehindAReasonAreListedUnderAScriptHost()
    {
        var host = Path.Combine(System32, "cmd.exe");
        var program = Run(null,
            Auto(host, command: $"{host} /c %TEMP%\\x.cmd") with { Name = "odd" },
            Auto(host, command: $"{host} /c C:\\Tools\\fine.cmd") with { Name = "fine" }).Single();
        Assert.That(program.Startup.Select(entry => entry.Name), Is.EqualTo(new[] { "odd" }));
    }

    [Test]
    public void UnsignedInTempNeedsNothingElse() =>
        Assert.That(Keys(Run([Online(Path.Combine(Temp, "a.exe"), "NotSigned", "192.168.1.1")]).Single()), Is.EqualTo(new[] { "UnsignedTemp" }));

    [Test]
    public void UnsignedInAUserFolderNeedsTheInternetOrAutostart()
    {
        var path = Path.Combine(AppData, @"App\app.exe");
        Assert.Multiple(() =>
        {
            Assert.That(Run([Online(path, "NotSigned", "192.168.1.1")]), Is.Empty);
            Assert.That(Run(null, Auto(path, "NotSigned") with { Enabled = false }), Is.Empty);
            Assert.That(Keys(Run([Online(path, "NotSigned")]).Single()), Is.EqualTo(new[] { "UnsignedNetwork" }));
            Assert.That(Keys(Run(null, Auto(path, "NotSigned")).Single()), Is.EqualTo(new[] { "UnsignedStartup" }));
            // A self-made certificate is no better than none.
            Assert.That(Run(null, Auto(path, "UnknownError") with { Signer = "Me" }), Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void ProgramsAreListedOnceWithEverythingKnown()
    {
        var path = Path.Combine(AppData, "app.exe");
        var program = Run([Online(path, "NotSigned"), Online(path.ToUpperInvariant(), "NotSigned")],
            Auto(path, "NotSigned"), Auto(path, "NotSigned", kind: "Task")).Single();
        Assert.Multiple(() =>
        {
            Assert.That(program.PublicConnections, Has.Count.EqualTo(1));
            Assert.That(program.Startup, Has.Count.EqualTo(2));
            Assert.That(program.Level, Is.EqualTo(SuspicionLevel.Check));
        });
    }

    [Test]
    public void OrdinaryProgramsAreNotReported()
    {
        var signed = Path.Combine(AppData, @"Discord\app.exe");
        Assert.Multiple(() =>
        {
            Assert.That(Run([Online(signed)], Auto(signed)), Is.Empty, "signed app in AppData");
            // Catalog-signed Windows components report Valid like embedded signatures.
            Assert.That(Run(null, Auto(Path.Combine(System32, "SecurityHealthSystray.exe"))), Is.Empty);
            Assert.That(Run([Online(@"C:\Program Files\Tool\tool.exe", "NotSigned")]), Is.Empty, "unsigned outside user folders");
            Assert.That(Run([Online(Path.Combine(Temp, "a.exe"), "")]), Is.Empty, "signature not read");
            Assert.That(Run([Online(Path.Combine(Temp, "a.exe"), "UnknownError")]), Is.Empty, "file not readable");
            Assert.That(Run([Online("")]), Is.Empty, "no path");
        });
    }

    [TestCase("powershell.exe", @"-File ""%APPDATA%\x.ps1""", "ScriptPath")]
    [TestCase("powershell.exe", @"-Command ""& $env:TEMP\x.ps1""", "ScriptPath")]
    [TestCase("wscript.exe", @"//B C:\Users\me\AppData\Local\x.vbs", "ScriptPath")]
    [TestCase("rundll32.exe", @"C:\Windows\Temp\x.dll,Start", "ScriptPath")]
    [TestCase("powershell.exe", "-w hidden -enc SQBFAFgAKABOAGUAdwAtAE8AYgBqAGUAYwB0ACkA", "ScriptEncoded")]
    public void AutostartScriptHostsAreReportedByTheirArguments(string host, string arguments, string key)
    {
        var path = Path.Combine(System32, host);
        var program = Run(null, Auto(path, command: $"\"{path}\" {arguments}")).Single();
        Assert.That(Keys(program), Is.EqualTo(new[] { key }));
        Assert.That(program.StartupText, Does.Contain(arguments));
    }

    [TestCase(@"-File ""C:\Program Files\Tool\run.ps1""")]
    [TestCase("-ExecutionPolicy Bypass -WindowStyle Hidden -File C:\\Scripts\\a.ps1")]
    public void OrdinaryScriptStartsAreNotReported(string arguments)
    {
        var path = Path.Combine(System32, "powershell.exe");
        Assert.That(Run(null, Auto(path, command: $"{path} {arguments}")), Is.Empty);
    }

    [Test]
    public void AScriptInTheStartupFolderUnderAppDataIsReported()
    {
        var path = Path.Combine(AppData, @"Microsoft\Windows\Start Menu\Programs\Startup\x.vbs");
        Assert.That(Keys(Run(null, Auto(path, kind: "Folder")).Single()), Is.EqualTo(new[] { "ScriptPath" }));
    }

    [Test]
    public void ReportCarriesTheFindings()
    {
        var triage = new SystemTriage([Online(Path.Combine(AppData, "svchost.exe"))], [], false);
        var csv = SystemTriageService.ToCsv(triage, SuspiciousProgramRules.Evaluate(triage));
        Assert.That(csv, Does.Contain("\"Check\",\"Warning\",\"svchost.exe\""));
    }
}
