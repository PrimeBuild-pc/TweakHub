using System.IO;
using System.Xml.Linq;
using NUnit.Framework;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Tests;

public class BatteryTests
{
    private string _folder = string.Empty;

    [SetUp] public void CreateFolder() => _folder = Directory.CreateTempSubdirectory("tweakhub-battery-").FullName;
    [TearDown] public void DeleteFolder() => Directory.Delete(_folder, recursive: true);

    // Report

    private static string Entry(string start, string end, int full, int cycles, string active = "PT10H", int energy = 60000, int design = 56000) =>
        $"""<HistoryEntry LocalStartDate="{start}" LocalEndDate="{end}" DesignCapacity="{design}" FullChargeCapacity="{full}" CycleCount="{cycles}" ActiveAcTime="PT2H" ActiveDcTime="{active}" CsAcTime="PT1H" CsDcTime="PT20H" ActiveDcEnergy="{energy}" CsDcEnergy="12000"/>""";

    private static string Usage(string time, int charge, int ac = 0) =>
        $"""<UsageEntry LocalTimestamp="{time}" Duration="18446744073709393436" Ac="{ac}" EntryType="Active" ChargeCapacity="{charge}" FullChargeCapacity="50000"/>""";

    private static BatteryReport? Parse(string history = "", string usage = "", int full = 50000, int cycles = 60, int design = 56000) => BatteryReport.Parse(XDocument.Parse($"""
        <BatteryReport xmlns="http://schemas.microsoft.com/battery/2012">
          <ReportInformation><LocalScanTime>2026-12-26T15:38:57</LocalScanTime></ReportInformation>
          <SystemInformation><SystemManufacturer>HP</SystemManufacturer><SystemProductName>HP EliteBook</SystemProductName></SystemInformation>
          <Batteries><Battery><Id>Primary</Id><Manufacturer>HP</Manufacturer><Chemistry>LIon</Chemistry><DesignCapacity>{design}</DesignCapacity><FullChargeCapacity>{full}</FullChargeCapacity><CycleCount>{cycles}</CycleCount></Battery></Batteries>
          <RecentUsage>{usage}</RecentUsage><History>{history}</History>
        </BatteryReport>
        """));

    private static readonly BatterySettings Fine = new(false, false, false, false);

    [Test]
    public void ReportWorksOutRuntimeAndStandbyLossFromRecentUse()
    {
        // The first row is older than a month: its heavy use must not count.
        var report = Parse(Entry("2026-01-01T00:00:00", "2026-01-08T00:00:00", 55000, 1, energy: 900000)
            + Entry("2026-12-10T00:00:00", "2026-12-17T00:00:00", 50500, 55) + Entry("2026-12-17T00:00:00", "2026-12-24T00:00:00", 50000, 60))!;
        Assert.Multiple(() =>
        {
            Assert.That(report.Model, Is.EqualTo("HP EliteBook"));
            Assert.That(report.Health, Is.EqualTo(89.3).Within(0.1));
            Assert.That(report.ActiveWatts, Is.EqualTo(6).Within(0.001));
            Assert.That(report.RuntimeHours, Is.EqualTo(8.33).Within(0.01));
            Assert.That(report.RuntimeHoursWhenNew, Is.EqualTo(9.33).Within(0.01));
            Assert.That(report.StandbyPercentPerHour, Is.EqualTo(1.2).Within(0.001));
        });
    }

    [Test]
    public void BatteryWithoutUsableCapacityGivesNoReport() => Assert.That(Parse(full: 0), Is.Null);

    [Test]
    public void ReplacedBatteryStartsANewHistory()
    {
        var report = Parse(Entry("2026-01-01T00:00:00", "2026-06-01T00:00:00", 30000, 700)
            + Entry("2026-06-01T00:00:00", "2026-07-01T00:00:00", 56000, 1) + Entry("2026-07-01T00:00:00", "2026-08-01T00:00:00", 55900, 5))!;
        Assert.That(report.History.Select(period => period.Cycles), Is.EqualTo(new int?[] { 1, 5 }));
    }

    [Test]
    public void ProjectionNeedsTwoMonthsOfDecline()
    {
        string Months(int count, int loss) => string.Concat(Enumerable.Range(0, count).Select(index =>
            Entry($"2026-{index + 1:00}-01T00:00:00", $"2026-{index + 1:00}-28T00:00:00", 56000 - loss * index, index + 1)));
        Assert.Multiple(() =>
        {
            Assert.That(Parse(Months(2, 500))!.ReachesEightyPercent, Is.Null);
            Assert.That(Parse(Months(12, 0))!.ReachesEightyPercent, Is.Null);
            // About 0.9 points a month from 89.3%: roughly ten months to 80%.
            Assert.That(Parse(Months(12, 500))!.ReachesEightyPercent, Is.EqualTo(new DateTime(2027, 11, 1)).Within(TimeSpan.FromDays(31)));
        });
    }

    [Test]
    public void SamplesUseTheNextEntryAndCountHighAndLowCharge()
    {
        var report = Parse(usage: Usage("2026-12-20T00:00:00", 50000, 1) + Usage("2026-12-21T00:00:00", 4000) + Usage("2026-12-21T06:00:00", 3000)
            + Usage("2026-12-21T12:00:00", 25000) + Usage("2026-12-22T00:00:00", 4000) + Usage("2026-12-22T06:00:00", 25000))!;
        Assert.Multiple(() =>
        {
            Assert.That(report.TimeNearlyFull, Is.EqualTo(100 * 24.0 / 54).Within(0.01));
            Assert.That(report.DeepDischarges, Is.EqualTo(2));
        });
    }

    [Test]
    public void DischargingFromFullCountsOnlyTheTimeNearTheTop()
    {
        // 100% to 50% in 30 hours on battery: the first tenth of it is at 95% or more.
        var report = Parse(usage: Usage("2026-12-20T00:00:00", 50000) + Usage("2026-12-21T06:00:00", 25000))!;
        Assert.That(report.TimeNearlyFull, Is.EqualTo(10).Within(0.01));
    }

    [Test]
    public void LatestLevelIsPartOfTheReport()
    {
        var report = Parse(usage: Usage("2026-12-20T00:00:00", 25000) + Usage("2026-12-21T00:00:00", 2000))!;
        Assert.That((report.Samples[^1].EndLevel, report.DeepDischarges), Is.EqualTo((4.0, 1)));
    }

    [Test]
    public void HtmlFallbackNeverReplacesAnotherFile()
    {
        var pdf = Path.Combine(_folder, "laptop.pdf");
        File.WriteAllText(Path.Combine(_folder, "laptop.html"), "mine");
        Assert.That(BatteryReportDocument.FallbackPath(pdf), Is.EqualTo(Path.Combine(_folder, "laptop (2).html")));
    }

    [Test]
    public void FindingsAdviseALimitOnlyWhenNoneIsActive()
    {
        var report = Parse(usage: Usage("2026-12-20T00:00:00", 50000, 1) + Usage("2026-12-22T00:00:00", 50000, 1))!;
        Assert.Multiple(() =>
        {
            Assert.That(report.Findings(Fine, chargeLimited: false).Select(finding => finding.Id), Does.Contain("NearlyFull"));
            Assert.That(report.Findings(Fine, chargeLimited: true).Select(finding => finding.Id), Does.Not.Contain("NearlyFull"));
        });
    }

    [TestCase(55000, "Healthy")]
    [TestCase(42000, "Worn")]
    [TestCase(30000, "Replace")]
    public void FindingsRateTheHealth(int full, string expected) =>
        Assert.That(Parse(full: full, cycles: 900)!.Findings(Fine, false).Select(finding => finding.Id), Is.EqualTo(new[] { expected }));

    [Test]
    public void EveryFindingFormatsAndTheWorstComesFirst()
    {
        var findings = Parse(Entry("2026-12-17T00:00:00", "2026-12-24T00:00:00", 40000, 60), full: 40000)!.Findings(new(true, true, true, true), false);
        Assert.Multiple(() =>
        {
            Assert.That(findings.Select(finding => finding.Level), Is.Ordered.Descending);
            foreach (var finding in findings) Assert.That(finding.Title + finding.Text, Does.Not.Contain("{").And.Not.Contain("Finding" + finding.Id));
        });
    }

    [Test]
    public void ReportPageIsWellFormedAndEscapesFirmwareText()
    {
        var report = Parse(string.Concat(Enumerable.Range(0, 40).Select(index =>
                Entry($"{new DateTime(2025, 1, 1).AddDays(index * 7):s}", $"{new DateTime(2025, 1, 8).AddDays(index * 7):s}", 56000 - index * 100, index + 1)))
            + "", Usage("2026-12-20T00:00:00", 50000, 1) + Usage("2026-12-22T00:00:00", 20000) + Usage("2026-12-23T00:00:00", 10000))!;
        var named = new BatteryReport { Created = report.Created, Model = "<script>x</script>", Packs = report.Packs, History = report.History, Samples = report.Samples };
        var html = BatteryReportDocument.BuildHtml(named, named.Findings(Fine, false));
        Assert.Multiple(() =>
        {
            Assert.That(html, Does.Not.Contain("<script").And.Not.Contain("NaN"));
            Assert.That(html.Split("<svg").Length - 1, Is.EqualTo(3));
            Assert.That(BatteryReportDocument.Group(named.History), Has.Count.EqualTo(10));
            foreach (var svg in System.Text.RegularExpressions.Regex.Matches(html, "<svg.*?</svg>", System.Text.RegularExpressions.RegexOptions.Singleline).Select(match => match.Value))
                Assert.That(() => XDocument.Parse(svg), Throws.Nothing);
        });
    }

    // Charge limit

    [TestCase("HP", LaptopVendor.Hp)]
    [TestCase("Hewlett-Packard", LaptopVendor.Hp)]
    [TestCase("Dell Inc.", LaptopVendor.Dell)]
    [TestCase("ASUSTeK COMPUTER INC.", LaptopVendor.Asus)]
    [TestCase("LENOVO", LaptopVendor.Lenovo)]
    [TestCase("Acer", LaptopVendor.Other)]
    [TestCase(null, LaptopVendor.Other)]
    public void ManufacturerSelectsTheInterface(string? name, LaptopVendor expected) =>
        Assert.That(ChargeLimitService.ParseVendor(name), Is.EqualTo(expected));

    private const string HpJson = """{"status":"ok","modes":["Maximize Battery Health Management","Let HP Manage My Battery Health","Minimize Battery Health Management"],"current":"CURRENT","password":false,"raw":null}""";
    private static string Hp(string current) => HpJson.Replace("CURRENT", current);

    [Test]
    public void HpModesAreUnderstoodAndOnlyTheHealthOneLimits()
    {
        var state = ChargeLimitService.Interpret(LaptopVendor.Hp, Hp("Let HP Manage My Battery Health"));
        Assert.Multiple(() =>
        {
            Assert.That(state.Status, Is.EqualTo(ChargeLimitStatus.Supported));
            Assert.That(state.Modes.Select(mode => mode.Limits), Is.EqualTo(new[] { true, false, false }));
            Assert.That(state.Current!.Id, Does.StartWith("Let HP"));
            Assert.That(state.Modes[0].Label, Does.Contain("80"));
        });
    }

    [TestCase("""{"status":"admin"}""", ChargeLimitStatus.NeedsAdministrator)]
    [TestCase("""{"status":"none"}""", ChargeLimitStatus.Unsupported)]
    [TestCase("not json", ChargeLimitStatus.Unsupported)]
    [TestCase("", ChargeLimitStatus.Unsupported)]
    public void UnreadableFirmwareIsReported(string output, ChargeLimitStatus expected) =>
        Assert.That(ChargeLimitService.Interpret(LaptopVendor.Hp, output).Status, Is.EqualTo(expected));

    [Test]
    public void BiosPasswordBlocksChanges() => Assert.That(ChargeLimitService.Interpret(LaptopVendor.Hp,
        Hp("Minimize Battery Health Management").Replace("\"password\":false", "\"password\":true")).Status, Is.EqualTo(ChargeLimitStatus.PasswordSet));

    private static string HpPause(string current) => Hp(current).Replace("\"raw\":null", "\"raw\":null,\"pause\":true");

    [Test]
    public void HpOffersLevelsWhenTheFirmwareCanPause()
    {
        var bios = ChargeLimitService.Interpret(LaptopVendor.Hp, HpPause("Let HP Manage My Battery Health"));
        var task = ChargeLimitService.Interpret(LaptopVendor.Hp, HpPause("Custom:50-77"));
        // The pause needs no BIOS password, and consumer models have no BIOS setting at all.
        var locked = ChargeLimitService.Interpret(LaptopVendor.Hp, HpPause("Let HP Manage My Battery Health").Replace("\"password\":false", "\"password\":true"));
        var consumer = ChargeLimitService.Interpret(LaptopVendor.Hp, """{"status":"ok","modes":[],"current":null,"pause":true}""");
        Assert.Multiple(() =>
        {
            Assert.That(bios.Modes, Has.Count.EqualTo(7));
            Assert.That(bios.Modes[0].Label, Does.Contain("75").And.Contain("80"));
            Assert.That(bios.Current!.Id, Does.StartWith("Let HP"));
            Assert.That((task.Current!.Id, task.Current.Limits), Is.EqualTo(("Custom:50-77", true)));
            foreach (var state in new[] { locked, consumer })
                Assert.That((state.Status, state.Modes.Count, state.Current!.Id), Is.EqualTo((ChargeLimitStatus.Supported, 5, "100")));
        });
    }

    [Test]
    public async Task HpPauseKeepsItsStateBetweenTheTwoLevels()
    {
        (int Percent, bool PluggedIn, bool Paused, bool Expected)[] cases =
        [
            (80, true, false, true), (79, true, false, false), (79, true, true, true), (76, true, true, true), (75, true, true, false),
            (90, false, false, false), (90, false, true, true), (40, false, true, false), (100, true, false, true), (255, true, false, false), (255, true, true, true)
        ];
        await AssertHpDecisions(cases.Select(item => ($"Want {item.Percent} ${item.PluggedIn} ${item.Paused} $false", item.Expected)));
    }

    private static async Task AssertHpDecisions(IEnumerable<(string Call, bool Expected)> cases)
    {
        var list = cases.ToList();
        var result = await PowerShellService.Instance.ExecuteScriptAsync("$start=75;$stop=80;" + HpChargePause.WantFunction
            + "\n@(" + string.Join(",", list.Select(item => $"({item.Call})")) + ") -join ','");
        Assert.That(result.Output.Trim(), Is.EqualTo(string.Join(",", list.Select(item => item.Expected))), result.Error);
    }

    [Test]
    public Task HpPausesAtAnyLevelForASleepThatStartedOnTheCharger() => AssertHpDecisions(
    [
        // Level, plugged in, paused, held for sleep.
        ("Want 40 $true $false $true", true), ("Want 78 $true $true $true", true), ("Want 255 $true $false $true", true),
        ("Want 40 $false $true $true", false), ("Want 78 $false $false $true", false)
    ]);

    // One turn of the task: level, charger, what happens first ("sleep", "wake", "forget" the pause, "error" from the firmware),
    // then whether charging is paused and whether Windows is kept awake.
    private static async Task AssertHpTurns(params (int Percent, bool PluggedIn, string Event, bool Paused, bool Awake)[] turns)
    {
        var script = "$start=75;$stop=80;" + HpChargePause.WantFunction + HpChargePause.TurnFunction + """
            $global:fw = $false; $global:fail = $false; $sleep = $false; $out = @()
            function Test-Pause { if ($global:fail) { throw 'firmware' }; $global:fw }
            function Set-Pause($on) { $global:fw = [bool]$on }

            """ + string.Join("\n", turns.Select(turn => $$"""
            switch ('{{turn.Event}}') { 'sleep' { $sleep = $true } 'wake' { $sleep = $false } 'forget' { $global:fw = $false } }
            $global:fail = '{{turn.Event}}' -like '*error'; if ('{{turn.Event}}' -eq 'wake error') { $sleep = $false }
            $awake = Stay {{turn.Percent}} ${{turn.PluggedIn}} (${{turn.PluggedIn}} -and -not $global:fw) $sleep
            $out += "$($global:fw)/$awake"
            """)) + "\n$out -join ','";
        var result = await PowerShellService.Instance.ExecuteScriptAsync(script);
        Assert.That(result.Output.Trim(), Is.EqualTo(string.Join(",", turns.Select(turn => $"{turn.Paused}/{turn.Awake}"))), result.Error);
    }

    [Test]
    public Task HpKeepsWindowsAwakeUntilTheLimitOrUntilTheChargerLeaves() => AssertHpTurns(
        (40, true, "", false, true), (79, true, "", false, true), (80, true, "", true, false), (77, true, "", true, false),
        (75, true, "", false, false), (76, true, "", false, true), (76, false, "", false, false), (255, true, "", false, false));

    [TestCase(40)]
    [TestCase(77)]
    public Task HpPausesForASleepAndChargesOnAfterIt(int level) => AssertHpTurns(
        (level, true, "", false, true), (level, true, "sleep", true, false), (level, true, "", true, false), (level, true, "wake", false, false), (level, true, "", false, true));

    // Without the memory of the sleep, 77% would look like the ordinary pause between the two levels and last until 75%.
    [Test]
    public Task HpChargesOnAfterTheFirmwareFailedOnWaking() => AssertHpTurns(
        (77, true, "", false, true), (77, true, "sleep", true, false), (77, true, "wake error", true, false), (77, true, "", false, false),
        (60, true, "sleep", true, false), (60, true, "wake error", true, false), (60, true, "sleep", true, false));

    [Test]
    public Task HpStaysPausedAfterASleepThatBeganAtTheLimit() => AssertHpTurns(
        (80, true, "", true, false), (79, true, "sleep", true, false), (78, true, "wake", true, false));

    // The firmware is asked again: what it was told before may be forgotten.
    [Test]
    public Task HpPausesForASleepWhenTheFirmwareForgotTheLimit() => AssertHpTurns(
        (80, true, "", true, false), (79, false, "", true, false), (78, false, "forget", false, false), (78, true, "sleep", true, false));

    // Plugging in a sleeping PC must charge it, however empty it is.
    [Test]
    public Task HpChargesAPcThatIsPluggedInWhileAsleep() => AssertHpTurns(
        (10, false, "sleep", false, false), (10, true, "", false, true), (10, true, "wake", false, true));

    [Test]
    public Task HpReleasesTheSleepPauseWhenTheChargerLeaves() => AssertHpTurns(
        (50, true, "sleep", true, false), (50, false, "", false, false), (50, true, "", false, true));

    // One failed call must not let the PC fall asleep half charged; a firmware that never answers must not keep it awake.
    [Test]
    public Task HpStaysAwakeThroughAFewFirmwareErrors() => AssertHpTurns(
        (50, true, "", false, true), (50, true, "error", false, true), (51, true, "", false, true),
        (51, true, "error", false, true), (51, true, "error", false, true), (51, true, "error", false, true), (51, true, "error", false, false));

    [Test]
    public Task HpDoesNotStayAwakeForAFirmwareThatNeverAnswers() => AssertHpTurns((50, true, "error", false, false), (50, true, "error", false, false));

    // Stands in for the firmware and the task scheduler, so the real scripts run without touching this PC.
    private const string FakeHp = """
        $global:level = 5; $global:task = $null; $global:log = @(); $global:refuse = ''; $global:state = 4
        function New-CimInstance { param($Namespace, $ClassName, [switch]$ClientOnly, $Property) [pscustomobject]$Property }
        function Get-CimClass { [pscustomobject]@{} }
        function Get-CimInstance { param($ClassName, $Namespace, $Filter)
            if ($ClassName -eq 'HP_BIOSEnumeration') {
                if ($global:refuse -eq 'read') { throw (New-Object UnauthorizedAccessException) }
                return [pscustomobject]@{ IsReadOnly = 0; CurrentValue = 'Let HP Manage My Battery Health'; PossibleValues = @('Let HP Manage My Battery Health') }
            }
            if ($Filter -like 'ProcessId=*') { return [pscustomobject]@{ ParentProcessId = (Start-Process ping.exe '-n 3 127.0.0.1' -WindowStyle Hidden -PassThru).Id } }
            if ($ClassName -in 'hpqBIntM', 'HP_BIOSSettingInterface') { [pscustomobject]@{} } }
        function Invoke-CimMethod { param($InputObject, $MethodName, $Arguments)
            if ($MethodName -eq 'SetBIOSSetting') { $global:log += 'bios'; return [pscustomobject]@{ Return = $(if ($global:refuse -eq 'bios') { 6 } else { 0 }) } }
            if ($MethodName -eq 'hpqBIOSInt0') { $global:level = $Arguments.InData.hpqBData[1]; $global:log += "pause $($global:level)" }
            [pscustomobject]@{ OutData = [pscustomobject]@{ rwReturnCode = 0; Data = [byte[]]($global:level, 0, 0, 0) } } }
        function Start-Sleep { }
        function New-FakeTask($xml) {
            [pscustomobject]@{ Xml = $xml; State = $global:state } |
                Add-Member -PassThru ScriptMethod Stop { $global:log += 'stop' } | Add-Member -PassThru ScriptMethod Run { $global:log += 'run' } }
        function New-Object { param($TypeName, $ArgumentList, $ComObject)
            if (-not $ComObject) { return Microsoft.PowerShell.Utility\New-Object $TypeName $ArgumentList }
            $folder = [pscustomobject]@{} |
                Add-Member -PassThru ScriptMethod GetTask { if ($global:task) { $global:task.State = $global:state; $global:task } else { throw 'no task' } } |
                Add-Member -PassThru ScriptMethod DeleteTask { $global:task = $null; $global:log += 'delete' } |
                Add-Member -PassThru ScriptMethod RegisterTask { $global:log += 'register'; $global:task = New-FakeTask $args[1]; $global:task }
            [pscustomobject]@{} | Add-Member -PassThru ScriptMethod Connect { } | Add-Member -PassThru ScriptMethod GetFolder { $folder }.GetNewClosure() }

        """;

    private const string FakeResult = "\n\"task=$([bool]$global:task) level=$($global:level) log=$($global:log -join ',')\"";

    private static async Task<string> RunFakeHp(string setup, string script)
    {
        var result = await PowerShellService.Instance.ExecuteScriptAsync(
            FakeHp + setup + "\ntry {\n" + script + "\n} catch { \"failed: $_\" }" + FakeResult);
        Assert.That(result.Success, Is.True, result.Error);
        return result.Output.Trim();
    }

    private const string ExistingTask = "$global:task = New-FakeTask '$start=75;$stop=80;';";

    [Test]
    public async Task HpKeepsTheLimitWhenTheBiosRefusesTheNewMode() => Assert.That(
        await RunFakeHp(ExistingTask + "$global:refuse='bios'", ChargeLimitService.BuildWriteScript(LaptopVendor.Hp, "Let HP Manage My Battery Health", null)),
        Does.Contain("failed: HP BIOS: 6").And.Contain("task=True level=5"));

    [Test]
    public async Task HpInstallThatDoesNotStartLeavesNothingBehind() => Assert.That(
        await RunFakeHp("$global:state = 3", HpChargePause.Install(75, 80)), Does.Contain("failed: ").And.Contain("task=False level=0"));

    [Test]
    public async Task HpInstallThatStartsKeepsTheTask() => Assert.That(
        await RunFakeHp("", HpChargePause.Install(75, 80)), Does.Not.Contain("failed").And.Contain("task=True"));

    // The task can be deleted in Task Scheduler or in TweakHub's Startup page while its pause is still active.
    [Test]
    public async Task HpRemoveResumesChargingEvenWithoutTheTask() => Assert.That(
        await RunFakeHp("", HpChargePause.Remove), Does.Contain("task=False level=0").And.Not.Contain("failed"));

    // The whole task script, C# included, until the console it belongs to ends.
    [Test]
    public async Task HpTaskRunsAndResumesChargingWhenItEnds() => Assert.That(
        await RunFakeHp("$Error.Clear()", HpChargePause.BuildScript(75, 80) + ";\"errors=$($Error.Count) sleeping=$([Sleep]::Now)\""),
        Does.Contain("errors=0 sleeping=False").And.Contain("level=0").And.Contain("pause 0").And.Not.Contain("failed"));

    // Modern Standby does not tell session 0 that the PC sleeps; the Kernel-Power 566 event does. Sessions: 0 is on, 1 only the
    // screen off, 2 asleep, 3 hibernated. 2 to 1 is a short activity, not a wake; neither is
    // reason 5, the five seconds of screen when a charger is connected (201, 011 and 121 here, with 1 for reason 5).
    [Test]
    public async Task HpTaskKnowsFromTheEventLogThatModernStandbyBegins()
    {
        const string states = """
            ;$seen = foreach ($step in "000", "010", "120", "210", "120", "230", "310", "120", "201", "011", "121", "201", "010", "120", "200", "020", "200") {
                $null = [Sleep]::Changed.WaitOne(0)
                $null = [Sleep]::Session("<EventData><Data Name='Reason'>$(if ($step[2] -eq '1') { 5 } else { 15 })</Data><Data Name='PreviousSessionType'>$($step[0])</Data><Data Name='NextSessionType'>$($step[1])</Data><Data Name='PowerStateAc'>true</Data></EventData>")
                "$step=$([Sleep]::Now)$(if (-not [Sleep]::Changed.WaitOne(0)) { ' missed' })"
            }
            "seen=$seen"
            """;
        Assert.That(await RunFakeHp("", HpChargePause.BuildScript(75, 80) + states),
            Does.Contain("seen=000=False 010=False 120=True 210=True 120=True 230=True 310=False 120=True 201=True 011=True 121=True 201=True 010=False 120=True 200=False 020=True 200=False"));
    }

    [TestCase(4, "Custom:75-80")]
    [TestCase(1, "Let HP Manage My Battery Health", Description = "Disabled")]
    [TestCase(3, "Let HP Manage My Battery Health", Description = "Not running")]
    public async Task HpShowsTheLimitOnlyWhileItsTaskRuns(int state, string expected)
    {
        var output = await RunFakeHp(ExistingTask + $"$global:state = {state}", ChargeLimitService.BuildReadScript(LaptopVendor.Hp));
        Assert.That(ChargeLimitService.Interpret(LaptopVendor.Hp, output.Split('\n')[0]).Current!.Id, Is.EqualTo(expected), output);
    }

    [Test]
    public async Task HpShowsItsRunningLimitEvenWhenTheBiosReadIsDenied()
    {
        var output = await RunFakeHp(ExistingTask + "$global:refuse='read'", ChargeLimitService.BuildReadScript(LaptopVendor.Hp));
        Assert.That(ChargeLimitService.Interpret(LaptopVendor.Hp, output.Split('\n')[0]).Current?.Id, Is.EqualTo("Custom:75-80"), output);
    }

    [Test]
    public async Task HpAsksForAdministratorWhenOnlyTheBiosReadIsDenied()
    {
        var output = await RunFakeHp("$global:refuse='read'", ChargeLimitService.BuildReadScript(LaptopVendor.Hp));
        Assert.That(ChargeLimitService.Interpret(LaptopVendor.Hp, output.Split('\n')[0]).Status, Is.EqualTo(ChargeLimitStatus.NeedsAdministrator), output);
    }

    [Test]
    public async Task DeclinedAdministratorReadCanBeTriedAgain()
    {
        var service = new ChargeLimitService(_folder, LaptopVendor.Hp, (_, _) => Task.FromResult(new PowerShellResult { Success = false, Error = "declined" }));
        Assert.That(((await service.ReadAsync(elevated: true)).Status, (await service.ReadAsync()).Status),
            Is.EqualTo((ChargeLimitStatus.NeedsAdministrator, ChargeLimitStatus.Unsupported)));
    }

    [Test]
    public void HpPauseTaskNeedsNoFileAndLeavingItRemovesIt()
    {
        var script = HpChargePause.BuildScript(75, 80);
        Assert.Multiple(() =>
        {
            Assert.That(script, Does.Not.Contain('"').And.Not.Contain("\n").And.EndWith("Set-Pause $false"));
            Assert.That(ScheduledTaskXml.Build("x", null, ScheduledTaskXml.PowerShellArguments(script)), Does.Contain("S-1-5-18").And.Contain("BootTrigger"));
            Assert.That(ChargeLimitService.BuildWriteScript(LaptopVendor.Hp, "Let HP Manage My Battery Health", null), Does.Contain("DeleteTask").And.Contain("SetBIOSSetting"));
            Assert.That(ChargeLimitService.BuildWriteScript(LaptopVendor.Hp, "100", null), Does.Contain("DeleteTask").And.Not.Contain("SetBIOSSetting"));
            Assert.That(() => HpChargePause.Install(20, 30), Throws.InstanceOf<ArgumentOutOfRangeException>());
        });
    }

    [Test]
    public void DellKeepsAWindowChosenElsewhereAndWritesInASafeOrder()
    {
        var state = ChargeLimitService.Interpret(LaptopVendor.Dell, """{"status":"ok","modes":["Adaptive","Standard","Custom"],"current":"Custom:60-90"}""");
        var script = ChargeLimitService.BuildWriteScript(LaptopVendor.Dell, "Custom:60-90", null);
        var order = new[] { "'Custom'", "'CustomChargeStart', '50'", "'CustomChargeStop', '90'", "'CustomChargeStart', '60'" }.Select(text => script.IndexOf(text, StringComparison.Ordinal)).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(state.Current!.Id, Is.EqualTo("Custom:60-90"));
            Assert.That(state.Current.Limits, Is.True);
            Assert.That(state.Modes, Has.Count.EqualTo(6));
            Assert.That(order, Is.Ordered.And.All.GreaterThan(-1));
        });
    }

    [Test]
    public void LenovoStateAndCommandsFollowTheDriver()
    {
        static uint Raw(int bit) => System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(1u << bit);
        Assert.Multiple(() =>
        {
            Assert.That(ChargeLimitService.DecodeLenovo(Raw(29)), Is.EqualTo("Conservation"));
            Assert.That(ChargeLimitService.DecodeLenovo(Raw(17)), Is.EqualTo("Normal"));
            Assert.That(ChargeLimitService.DecodeLenovo(Raw(17) | Raw(26)), Is.EqualTo("RapidCharge"));
            Assert.That(ChargeLimitService.DecodeLenovo(0), Is.Null);
            Assert.That(ChargeLimitService.LenovoCodes("Conservation", "RapidCharge"), Is.EqualTo(new[] { 8, 3 }));
            Assert.That(ChargeLimitService.LenovoCodes("Normal", "Conservation"), Is.EqualTo(new[] { 5 }));
        });
    }

    [Test]
    public void AsusRefusesValuesOutsideTheFirmwareRange() =>
        Assert.That(() => ChargeLimitService.BuildWriteScript(LaptopVendor.Asus, "20", null), Throws.InstanceOf<ArgumentOutOfRangeException>());

    [Test]
    public async Task ChargeLimitIsVerifiedBackedUpAndRestored()
    {
        const string original = "Let HP Manage My Battery Health", limit = "Maximize Battery Health Management";
        var firmware = original;
        var elevated = new List<bool>();
        var service = new ChargeLimitService(_folder, LaptopVendor.Hp, (script, admin) =>
        {
            elevated.Add(admin);
            if (script.Contains("SetBIOSSetting")) firmware = script.Contains($"Value = '{limit}'") ? limit : original;
            return Task.FromResult(new PowerShellResult { Success = true, Output = Hp(firmware) });
        });
        var state = await service.ReadAsync();
        var applied = await service.ApplyAsync(state, limit);
        Assert.Multiple(() =>
        {
            Assert.That(applied.Error, Is.Null);
            Assert.That(applied.State!.Current!.Limits, Is.True);
            Assert.That(service.HasBackup, Is.True);
        });
        var restored = await service.RestoreAsync(applied.State!);
        Assert.Multiple(() =>
        {
            Assert.That(restored.State!.Current!.Id, Is.EqualTo(original));
            Assert.That(firmware, Is.EqualTo(original));
            Assert.That(service.HasBackup, Is.False);
            Assert.That(elevated, Is.EqualTo(new[] { false, true, true }));
        });
    }

    [Test]
    public async Task DeclinedOrIgnoredChargeLimitIsNotReportedAsApplied()
    {
        var success = false;
        var service = new ChargeLimitService(_folder, LaptopVendor.Hp, (_, _) => Task.FromResult(
            new PowerShellResult { Success = success, Error = "declined", Output = Hp("Let HP Manage My Battery Health") }));
        var state = ChargeLimitService.Interpret(LaptopVendor.Hp, Hp("Let HP Manage My Battery Health"));

        var declined = await service.ApplyAsync(state, state.Modes[0].Id);
        Assert.That((declined.State, declined.Error, service.HasBackup), Is.EqualTo(((ChargeLimitState?)null, "declined", false)));

        success = true;
        var ignored = await service.ApplyAsync(state, state.Modes[0].Id);
        Assert.That((ignored.State, ignored.Error is { Length: > 0 }), Is.EqualTo(((ChargeLimitState?)null, true)));
    }

    // The scripts for the other manufacturers cannot run here: at least Windows PowerShell must accept every one of them.
    [Test]
    public async Task EveryFirmwareScriptParsesInWindowsPowerShell()
    {
        var scripts = new[]
        {
            (LaptopVendor.Hp, "Maximize Battery Health Management"), (LaptopVendor.Hp, "Custom:75-80"), (LaptopVendor.Hp, "100"), (LaptopVendor.Dell, "Custom:50-80"), (LaptopVendor.Dell, "Adaptive"),
            (LaptopVendor.Asus, "80"), (LaptopVendor.Lenovo, "Conservation")
        }.Select(item => ChargeLimitService.BuildWriteScript(item.Item1, item.Item2, null) + "\n" + ChargeLimitService.BuildReadScript(item.Item1)).ToList();
        for (var index = 0; index < scripts.Count; index++) await File.WriteAllTextAsync(Path.Combine(_folder, $"{index}.txt"), scripts[index]);
        await File.WriteAllTextAsync(Path.Combine(_folder, "pause.txt"), HpChargePause.BuildScript(75, 80));
        await AssertScriptsParseAsync();
    }

    private async Task AssertScriptsParseAsync()
    {
        var result = await PowerShellService.Instance.ExecuteScriptAsync($$"""
            foreach ($file in Get-ChildItem -LiteralPath {{PowerShellService.Literal(_folder)}} -Filter *.txt) {
                $errors = $null
                $null = [Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$null, [ref]$errors)
                foreach ($problem in $errors) { "$($file.Name): $problem" }
            }
            """);
        Assert.That((result.Success, result.Output.Trim(), result.Error), Is.EqualTo((true, string.Empty, string.Empty)));
    }

    // A laptop of another make, or none: the read script must answer instead of failing.
    [Test]
    public async Task ReadScriptsAnswerOnAnyPc([Values(LaptopVendor.Hp, LaptopVendor.Dell, LaptopVendor.Asus, LaptopVendor.Lenovo)] LaptopVendor vendor)
    {
        var result = await PowerShellService.Instance.ExecuteScriptAsync(ChargeLimitService.BuildReadScript(vendor), timeout: TimeSpan.FromMinutes(1));
        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(result.Output, Does.Contain("\"status\":"));
    }

    // Savings

    private sealed class FakePlans
    {
        public Guid Active = Guid.NewGuid();
        public readonly Dictionary<(Guid Scheme, Guid Setting), (uint Ac, uint Dc)> Values = [];
        public bool Refuse, HibernationOff;
        public BatterySaverService Service(string folder) => new(folder, () => Active,
            (scheme, _, setting) => Values.TryGetValue((scheme, setting), out var value) ? value : null,
            (scheme, value) =>
            {
                if (!Refuse) Values[(scheme, value.Setting)] = (value.Ac, value.Dc);
                return Task.FromResult(!Refuse);
            }, () => HibernationOff);
    }

    private static BatterySaver Saver(string id) => BatterySaverService.Savers.Single(saver => saver.Id == id);

    [Test]
    public async Task SaverChangesOnlyBatteryUseAndRestoresTheOriginal()
    {
        var plans = new FakePlans();
        var key = (plans.Active, Saver("cpu_boost").Setting);
        plans.Values[key] = (2, 3);
        var service = plans.Service(_folder);
        Assert.That(await service.ApplyAsync("cpu_boost"), Is.True);
        Assert.That((plans.Values[key], service.HasAnyBackup), Is.EqualTo(((2u, 0u), true)));
        // A second instance reads the backup from disk, as after a restart.
        Assert.That(await plans.Service(_folder).RestoreAllAsync(), Is.EqualTo((1, 0)));
        Assert.That((plans.Values[key], service.HasAnyBackup), Is.EqualTo(((2u, 3u), false)));
    }

    // The plan editor stays open while the Battery page or a driver changes the other side of the same setting.
    [Test]
    public void EditingOneSideOfASettingKeepsTheOtherAsItIsNow()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PowerPlanService.KeepUnedited(original: (2, 2), edited: (3, 2), now: (2, 0)), Is.EqualTo((3u, 0u)));
            Assert.That(PowerPlanService.KeepUnedited(original: (2, 2), edited: (2, 1), now: (4, 2)), Is.EqualTo((4u, 1u)));
            Assert.That(PowerPlanService.KeepUnedited(original: (2, 2), edited: (3, 2), now: null), Is.EqualTo((3u, 2u)));
        });
    }

    [Test]
    public async Task SwitchingPlansRestoresTheFirstPlan()
    {
        var plans = new FakePlans();
        var setting = Saver("usb").Setting;
        var (first, second) = (plans.Active, Guid.NewGuid());
        plans.Values[(first, setting)] = plans.Values[(second, setting)] = (1, 0);
        var service = plans.Service(_folder);
        await service.ApplyAsync("usb");
        plans.Active = second;
        await service.ApplyAsync("usb");
        Assert.That((plans.Values[(first, setting)].Dc, plans.Values[(second, setting)].Dc), Is.EqualTo((0u, 1u)));
    }

    [Test]
    public async Task RefusedWriteFailsAndADeletedPlanDropsItsBackup()
    {
        var plans = new FakePlans { Refuse = true };
        plans.Values[(plans.Active, Saver("pcie").Setting)] = (0, 0);
        var service = plans.Service(_folder);
        Assert.That(await service.ApplyAsync("pcie"), Is.False);
        plans.Values.Clear();
        Assert.That((await service.RestoreAsync("pcie"), service.HasAnyBackup), Is.EqualTo((true, false)));
    }

    [Test]
    public async Task HibernationSaversNeedHibernation()
    {
        var plans = new FakePlans { HibernationOff = true };
        plans.Values[(plans.Active, Saver("lid").Setting)] = (1, 1);
        var service = plans.Service(_folder);
        Assert.That(await service.ApplyAsync("lid"), Is.False);
        Assert.That(service.GetStates().Single(state => state.Saver.Id == "lid").Blocked, Is.True);
    }

    [TestCase("energy_saver", 100u, true)]
    [TestCase("energy_saver", 20u, false)]
    [TestCase("hibernate_after", 0u, false)] // 0 is "never"
    [TestCase("hibernate_after", 3600u, true)]
    [TestCase("hibernate_after", 10800u, false)]
    public void StricterValuesAlreadyCount(string id, uint dc, bool expected) => Assert.That(Saver(id).IsMet(dc), Is.EqualTo(expected));

    // Round trip on a throwaway copy of the active plan; the plan in use is never written.
    [Test]
    public async Task RealPowerPlanAcceptsEverySaverItOffers()
    {
        var copy = PowerPlanService.Duplicate(PowerPlanService.ActiveScheme()!.Value, "TweakHub test");
        if (copy is not { } plan) { Assert.Ignore("This account cannot copy power plans."); return; }
        try
        {
            var service = new BatterySaverService(_folder, () => plan, write: (scheme, value) =>
                Task.FromResult(PowerPlanService.WriteValues(scheme, [value]).Count == 0), hibernationOff: () => false);
            var before = BatterySaverService.Savers.Select(saver => PowerPlanService.ReadValue(plan, saver.Subgroup, saver.Setting)).ToList();
            foreach (var state in service.GetStates().Where(state => state.Available))
                Assert.That(await service.ApplyAsync(state.Saver.Id), Is.True, state.Saver.Id);
            Assert.That(service.GetStates().Where(state => state.Available).All(state => state.Active), Is.True);
            Assert.That((await service.RestoreAllAsync()).Failed, Is.Zero);
            Assert.That(BatterySaverService.Savers.Select(saver => PowerPlanService.ReadValue(plan, saver.Subgroup, saver.Setting)), Is.EqualTo(before));
        }
        finally { PowerPlanService.Delete(plan); }
    }

    // Reminder

    [TestCase(1, 0, true)]
    [TestCase(0, 0, false)]
    [TestCase(1, 1, false, Description = "A desktop with a USB UPS")]
    public void OnlyALongTermBatteryMakesALaptop(byte present, byte shortTerm, bool expected)
    {
        var capabilities = new byte[76];
        (capabilities[30], capabilities[31]) = (present, shortTerm);
        Assert.That(PowerPlanService.IsLaptopBattery(capabilities), Is.EqualTo(expected));
    }

    [Test]
    public async Task ReminderKeepsTheChargeInTheWindow()
    {
        // Level, plugged in, previous state, expected state: 0 nothing, 1 unplug, 2 plug in.
        (int Percent, bool PluggedIn, int Last, int Expected)[] cases =
        [
            (80, true, 0, 1), (79, true, 0, 0), (79, true, 1, 1), (77, true, 1, 0), (80, false, 1, 0), (100, false, 0, 0),
            (30, false, 0, 2), (31, false, 0, 0), (31, false, 2, 2), (33, false, 2, 0), (30, true, 2, 0), (10, true, 0, 0), (255, true, 1, 1)
        ];
        var script = "$low=30;$high=80;" + BatteryReminderService.NextFunction + "\n@("
            + string.Join(",", cases.Select(item => $"(Next {item.Percent} ${item.PluggedIn} {item.Last})")) + ") -join ','";
        var result = await PowerShellService.Instance.ExecuteScriptAsync(script);
        Assert.That(result.Output.Trim(), Is.EqualTo(string.Join(",", cases.Select(item => item.Expected))), result.Error);
    }

    [Test]
    public async Task ReminderTaskNeedsNoFileAndParsesInEveryLanguage()
    {
        var settings = new BatteryReminderSettings(true, 25, 85);
        var previous = L.Culture.Name;
        try
        {
            foreach (var (code, _) in L.Languages)
            {
                L.Initialize(code);
                var script = BatteryReminderService.BuildScript(settings);
                Assert.That(script, Does.Not.Contain('"').And.Not.Contain("\n").And.Not.Contain("TweakHub.exe"), code);
                Assert.That(BatteryReminderService.Parse(new BatteryReminderService().BuildXml(settings)), Is.EqualTo(settings), code);
                File.WriteAllText(Path.Combine(_folder, $"{code}.txt"), script, System.Text.Encoding.UTF8);
            }
        }
        finally { L.Initialize(previous); }
        await AssertScriptsParseAsync();
    }

    [Test]
    public void ReminderTaskCanBeCreatedChangedAndRemoved()
    {
        var service = new BatteryReminderService("TweakHubTest-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.That(service.Read().Enabled, Is.False);
            // Thresholds nobody can reach, so the test never shows a notification.
            Assert.That(service.Apply(new(true, 0, 101)), Is.Null);
            Assert.That(service.Read(), Is.EqualTo(new BatteryReminderSettings(true, 0, 101)));
            Assert.That(service.Apply(new(true, 1, 102)), Is.Null);
            Assert.That(service.IsOutdated(service.Read()), Is.False);
            Assert.That(service.Read().High, Is.EqualTo(102));
        }
        finally { Assert.That(service.Apply(new(false)), Is.Null); }
        Assert.That(service.Read().Enabled, Is.False);
    }
}
