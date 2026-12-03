using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class OutboundFirewallTests
{
    private string _directory = null!;
    [SetUp] public void SetUp() => _directory = Path.Combine(Path.GetTempPath(), "TweakHubOutbound-" + Guid.NewGuid().ToString("N"));
    [TearDown] public void TearDown() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }

    private static readonly OutboundBackup Saved = new() { Profiles = { ["Domain"] = "NotConfigured", ["Private"] = "Allow", ["Public"] = "NotConfigured" }, Audit = "No Auditing" };

    private const string Unblocked = """{"Profiles":[{"Name":"Domain","Enabled":"True","Outbound":"NotConfigured","Local":"NotConfigured"},{"Name":"Private","Enabled":"True","Outbound":"Allow","Local":"NotConfigured"},{"Name":"Public","Enabled":"True","Outbound":"NotConfigured","Local":"NotConfigured"}],"Policy":false,"ThirdParty":[],"Apps":[],"RevertPending":false}""";

    [Test]
    public async Task GeneratedScriptsParseWithoutExecutingThem()
    {
        foreach (var script in new[] { OutboundFirewallService.StatusScript, OutboundFirewallService.ReadBackupScript, OutboundFirewallService.BlockedScript,
            OutboundFirewallService.ConfirmScript, OutboundFirewallService.EnableScript(Saved), OutboundFirewallService.DisableScript(Saved),
            OutboundFirewallService.AllowScript(@"C:\Program Files\O'Brien App\app.exe"), OutboundFirewallService.RemoveScript(@"C:\Tools\app.exe") })
        {
            var parseOnly = "$tokens = $null; $errors = $null; [System.Management.Automation.Language.Parser]::ParseInput("
                + PowerShellService.Literal(script) + ", [ref]$tokens, [ref]$errors) | Out-Null; if ($errors.Count) { $errors | Out-String | Write-Error; exit 1 }";
            var result = await PowerShellService.Instance.ExecuteScriptAsync(parseOnly);
            Assert.That(result.Success, Is.True, result.Error);
        }
    }

    [Test]
    public void EnableSchedulesTheRevertBeforeBlockingAndTheRevertRestoresSavedValues()
    {
        var script = OutboundFirewallService.EnableScript(Saved);
        Assert.That(script.IndexOf("Register-ScheduledTask", StringComparison.Ordinal),
            Is.LessThan(script.IndexOf("Set-NetFirewallProfile -All -DefaultOutboundAction Block", StringComparison.Ordinal)));
        var encoded = Regex.Match(script, "-EncodedCommand ([A-Za-z0-9+/=]+)").Groups[1].Value;
        var revert = Encoding.Unicode.GetString(Convert.FromBase64String(encoded));
        Assert.That(revert, Does.Contain("-Name Private -DefaultOutboundAction Allow"));
        Assert.That(revert, Does.Contain("-Name Public -DefaultOutboundAction NotConfigured"));
        Assert.That(revert, Does.Contain("/failure:disable"));
        Assert.That(revert, Does.Contain("Unregister-ScheduledTask"));
        Assert.That(revert, Does.Contain("Get-NetFirewallRule -Group 'TweakHub Outbound' -ErrorAction SilentlyContinue | Remove-NetFirewallRule"));
        Assert.That(revert, Does.Not.Contain("Block"));
    }

    [Test]
    public void UnexpectedSavedValuesRestoreTheWindowsDefault()
    {
        var command = OutboundFirewallService.RestoreCommand(new OutboundBackup { Profiles = { ["Domain"] = "Allow; Remove-Item C:\\" } });
        Assert.That(command, Does.Contain("-Name Domain -DefaultOutboundAction NotConfigured"));
        Assert.That(command, Does.Not.Contain("Remove-Item"));
    }

    [Test]
    public void StatusReportsBlockingRefusalsAndApps()
    {
        Assert.That(OutboundFirewallService.ParseStatus(Unblocked), Has.Property("Blocking").False.And.Property("Refusal").Null);
        var blocked = OutboundFirewallService.ParseStatus(Unblocked.Replace("\"NotConfigured\",\"Local\"", "\"Block\",\"Local\"").Replace("\"Allow\",\"Local\"", "\"Block\",\"Local\"")
            .Replace("\"Apps\":[]", "\"Apps\":{\"Path\":\"C:\\\\Tools\\\\app.exe\",\"Signature\":\"Valid\"}").Replace("\"RevertPending\":false", "\"RevertPending\":true"));
        Assert.That(blocked.Blocking, Is.True);
        Assert.That(blocked.RevertPending, Is.True);
        Assert.That(blocked.Apps.Single().Path, Is.EqualTo(@"C:\Tools\app.exe"));
        Assert.That(OutboundFirewallService.ParseStatus(Unblocked.Replace("\"ThirdParty\":[]", "\"ThirdParty\":[\"ZoneAlarm\"]")).Refusal, Does.Contain("ZoneAlarm"));
        Assert.That(OutboundFirewallService.ParseStatus(Unblocked.Replace("\"Policy\":false", "\"Policy\":true")).Refusal, Is.Not.Null);
        Assert.That(OutboundFirewallService.ParseStatus(Unblocked.Replace("\"Enabled\":\"True\",\"Outbound\":\"Allow\"", "\"Enabled\":\"False\",\"Outbound\":\"Allow\"")).Refusal, Is.Not.Null);
        Assert.That(OutboundFirewallService.ParseStatus(Unblocked.Replace("\"Outbound\":\"Allow\",\"Local\":\"NotConfigured\"", "\"Outbound\":\"Allow\",\"Local\":\"False\"")).Refusal, Is.Not.Null);
    }

    [TestCase(@"C:\Tools\notes.txt")]
    [TestCase(@"\\server\share\app.exe")]
    [TestCase(@"app.exe")]
    public void OnlyLocalExecutablesCanBeAllowed(string path) =>
        Assert.Throws<ArgumentException>(() => OutboundFirewallService.AllowScript(path));

    [Test]
    public void WarningsFlagScriptHostsAndVersionedPaths()
    {
        Assert.That(OutboundFirewallService.WarningFor(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", "Valid"), Is.Not.Null);
        Assert.That(OutboundFirewallService.WarningFor(@"C:\Program Files\App\1.2.3\app.exe", "Valid"), Is.Not.Null);
        Assert.That(OutboundFirewallService.WarningFor(@"C:\Program Files\Mozilla Firefox\firefox.exe", "Valid"), Is.Null);
    }

    [Test]
    public void BlockedEventsMapDevicePathsAndSkipAllowedApps()
    {
        var devices = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [@"\Device\HarddiskVolume3"] = "C:" };
        const string json = """[{"Application":"\\device\\harddiskvolume3\\tools\\app.exe","Count":4,"Last":"1.2.3.4:443"},{"Application":"\\device\\harddiskvolume3\\program files\\firefox\\firefox.exe","Count":9,"Last":"5.6.7.8:443"},{"Application":"System","Count":2,"Last":"x"}]""";
        var blocked = OutboundFirewallService.ParseBlocked(json, devices, [@"C:\tools\app.exe"]);
        Assert.That(blocked.Select(app => app.Path), Is.EqualTo(new[] { @"C:\program files\firefox\firefox.exe" }));
    }

    [Test]
    public async Task EnableSavesPreviousValuesOnceAndRefusesABlockItDidNotSet()
    {
        var scripts = new List<string>();
        var current = """{"Profiles":[{"Name":"Domain","Outbound":"NotConfigured"},{"Name":"Private","Outbound":"Allow"},{"Name":"Public","Outbound":"NotConfigured"}],"Audit":"No Auditing"}""";
        var service = new OutboundFirewallService(_directory, script =>
        {
            scripts.Add(script);
            var output = script == OutboundFirewallService.StatusScript ? Unblocked : script == OutboundFirewallService.ReadBackupScript ? current : "";
            return Task.FromResult(new PowerShellResult { Success = true, Output = output });
        });
        await service.EnableAsync();
        Assert.That(service.HasBackup, Is.True);
        Assert.That(scripts.Last(), Does.Contain("Register-ScheduledTask"));
        current = current.Replace("\"Allow\"", "\"Block\"");
        await service.EnableAsync();
        Assert.That(scripts.Count(script => script == OutboundFirewallService.ReadBackupScript), Is.EqualTo(1), "the first saved values are kept");

        var other = new OutboundFirewallService(Path.Combine(_directory, "other"), script => Task.FromResult(new PowerShellResult
        {
            Success = true,
            Output = script == OutboundFirewallService.StatusScript ? Unblocked : script == OutboundFirewallService.ReadBackupScript ? current : ""
        }));
        Assert.ThrowsAsync<InvalidOperationException>(other.EnableAsync);
        Assert.That(other.HasBackup, Is.False);
    }
}
