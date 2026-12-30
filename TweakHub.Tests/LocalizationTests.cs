using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using NUnit.Framework;
using TweakHub.Localization;

namespace TweakHub.Tests;

public class LocalizationTests
{
    private static readonly string[] Domains = ["UI", "Tweaks", "Tools", "Scripts", "Security", "Devices", "Maintenance", "Repair", "Cleanup", "Workshop", "Latency", "Battery"];
    private static readonly string[] Cultures = L.Languages.Select(language => language.Code).Where(code => code != "en").ToArray();

    [TestCase("pl-PL", "pl")]
    [TestCase("ja-JP", "ja")]
    [TestCase("it-IT", "it")]
    [TestCase("ru-RU", "ru")]
    [TestCase("zh-SG", "zh-CN")]
    [TestCase("nl-NL", "en")]
    public void SystemLanguageResolvesToSupportedCulture(string system, string expected) =>
        Assert.That(L.ResolveCulture("System", CultureInfo.GetCultureInfo(system)).Name, Is.EqualTo(expected));

    [Test]
    public void EveryListedLanguageIsSelectedFromItsOwnSystemCulture()
    {
        foreach (var (code, _) in L.Languages)
            Assert.That(L.MatchSystemLanguage(code), Is.EqualTo(code));
    }

    [Test]
    public void ExplicitLanguageOverridesSystemLanguage() =>
        Assert.That(L.ResolveCulture("es", CultureInfo.GetCultureInfo("de-DE")).Name, Is.EqualTo("es"));

    [TestCaseSource(nameof(ResourceCases))]
    public void TranslationHasSameKeysAndPlaceholders(string domain, string culture)
    {
        var manager = new ResourceManager($"TweakHub.Resources.{domain}", typeof(L).Assembly);
        var neutral = Read(manager.GetResourceSet(CultureInfo.InvariantCulture, true, false));
        var translated = Read(manager.GetResourceSet(CultureInfo.GetCultureInfo(culture), true, false));

        Assert.That(translated.Keys, Is.EquivalentTo(neutral.Keys), $"Missing or extra keys in {domain}.{culture}.resx");
        foreach (var key in neutral.Keys)
        {
            Assert.That(translated[key], Is.Not.Empty, $"Blank translation for {domain}:{key} ({culture})");
            Assert.That(Placeholders(translated[key]), Is.EquivalentTo(Placeholders(neutral[key])), $"Placeholder mismatch for {domain}:{key} ({culture})");
            Assert.That(translated[key].Count(character => character == '|'), Is.EqualTo(neutral[key].Count(character => character == '|')), $"File-filter separator mismatch for {domain}:{key} ({culture})");
            // Machine-translated text tends to carry zero-width spaces, and a space after 。 shows up as a gap in CJK text.
            // Persian spelling needs the zero-width non-joiner (U+200C).
            var invisible = culture == "fa" ? "[\u200B\u200D\u2060\uFEFF]|。 " : "[\u200B\u200C\u200D\u2060\uFEFF]|。 ";
            Assert.That(translated[key], Does.Not.Match(invisible), $"Invisible character or stray space in {domain}:{key} ({culture})");
        }
    }

    // Names and technical terms that stay in English, for every language or (with "culture/") for one.
    private static readonly HashSet<string> SameAsEnglish =
    [
        "pl/Devices:LinkKindNvme", "it/Devices:UsbAudioVideoShort", "pl/Scripts:Administrator",
        "UI:MainWindowTweakHubWindows11TweakUtility", "Scripts:PowerShellFilter", "Scripts:ctt_winutil_Name", "Scripts:CmdBatch",
        "Security:SafetyScannerTitle", "Security:StartupActiveSetup", "Security:StartupAppInit", "Security:StartupWinlogon",
        "Security:TabDefender", "Security:CheckUpdates", "Security:CheckAntivirus", "Security:CheckFirewall", "Devices:LinkKindNvme",
        "Devices:ChipsetLabel", "Devices:SourceChipset", "Devices:UsbKindAudio", "Tools:CategoryAudio", "Maintenance:LayoutRoleAudio", "Maintenance:LayoutUsbAudio", "Maintenance:LayoutUsbMouse", "Tools:HttpsUrl",
        "es/Scripts:ImportFilter", "es/Scripts:PlaybookTypeScript", "es/Scripts:Playbooks", "es/Devices:PriorityNormal", "es/Maintenance:Manual",
        "es/Devices:PresetGaming", "pl/Devices:PresetGaming", "it/Devices:PresetStandard", "it/Devices:PresetGaming", "it/Devices:ControllerMode", "it/Devices:InputController", "it/Devices:InputMouse", "it/Devices:UsbKindInput", "it/Maintenance:CpuLabel",
        "it/Scripts:PlaybookTypeScript", "it/Scripts:PlaybookTypeTweak", "it/Scripts:PlaybookTypeWinget", "it/Scripts:adobe_hosts_block_Category",
        "it/Scripts:adobe_hosts_unblock_Category", "it/Scripts:gaming_runtimes_Category", "it/Scripts:remove_windows_ai_Category",
        "it/Security:ColumnTrigger", "it/Security:BrowserPreset_privacy", "it/Security:BrowserCategory_privacy",
        "es/Security:BrowserFlagPreview", "it/Security:BrowserFlagPreview", "it/Security:StartupDriver", "it/Security:StartupIfeo", "it/Tools:CategoryDisplay", "Workshop:OperationShort",
        "Repair:Commit", "Repair:Nonpaged", "Repair:Paged", "Security:BrowserFlagPreview", "Security:StartupCategoryExplorer",
        "Workshop:GpuSync", "ar/Scripts:PlaybookFileFilter", "de/Cleanup:Details", "de/Devices:ColumnCategory", "de/Devices:ControllerMode",
        "de/Devices:DriversColumnVersion", "de/Devices:DriverStatusColumn", "de/Devices:InputController", "de/Devices:PresetGaming", "de/Devices:PresetStandard",
        "de/Devices:PriorityNormal", "de/Repair:Phase", "de/Scripts:Administrator", "de/Scripts:AutomatedScriptsPageDetails", "de/Scripts:gaming_runtimes_Category",
        "de/Scripts:Playbooks", "de/Scripts:PlaybookTypeTweak", "de/Scripts:PlaybookTypeWinget", "de/Security:CheckSecureBoot", "de/Security:ColumnName",
        "de/Security:FileVersion", "de/Security:FilterPlaceholder", "de/Security:StartupIfeo", "de/Security:TabSystem", "de/Tools:CustomToolDialogName",
        "de/Tools:OpenReleases", "de/Tools:ToolCount", "de/Tools:Website", "de/Tweaks:Name", "de/Tweaks:RegistryTweaksPageDetails",
        "de/UI:AboutPageUpdates", "fa/Devices:PlanSuspendTitle", "fa/Devices:RootPort", "fa/Security:CheckSecureBoot", "fa/Security:GamingItemPcaSvc",
        "fr/Devices:ColumnAdvice", "fr/Devices:ColumnLimit", "fr/Devices:ColumnMode", "fr/Devices:CompanionPorts", "fr/Devices:DriversColumnDate",
        "fr/Devices:DriversColumnVersion", "fr/Devices:PresetStandard", "fr/Repair:DeviceObservation", "fr/Repair:Phase", "fr/Scripts:component_cleanup_Category",
        "fr/Scripts:ImportFilter", "fr/Scripts:PlaybookDescription", "fr/Scripts:PlaybookPreviewMissing", "fr/Scripts:Playbooks", "fr/Scripts:PlaybookTypeScript",
        "fr/Scripts:temp_cleanup_Category", "fr/Security:BrowserExtensionsTitle", "fr/Security:ColumnType", "fr/Security:DifficultyImpossible", "fr/Security:FileDescription",
        "fr/Security:FileVersion", "fr/Security:StartupCategoryServices", "fr/Security:StartupService", "fr/Tools:ActionInstallation", "fr/Tools:CategoryMaintenance",
        "fr/Tools:CustomToolDialogAction", "fr/Tools:CustomToolDialogDescription", "fr/Tools:ShortcutNameServices", "fr/Tweaks:Description", "fr/Tweaks:Type",
        "fr/UI:SplashInterface", "fr/Workshop:Bios", "he/Security:CheckSecureBoot", "hu/Devices:PlatformTitle", "hu/Devices:UsbAudioVideoShort",
        "id/Devices:BoardLabel", "id/Devices:ColumnCategory", "id/Devices:ColumnMode", "id/Devices:DriverStatusColumn", "id/Devices:InputKeyboard",
        "id/Devices:InputMouse", "id/Devices:PlatformTitle", "id/Devices:PresetGaming", "id/Devices:PriorityNormal", "id/Devices:UsbAudioVideoShort",
        "id/Devices:UsbInternalShort", "id/Devices:UsbKindInput", "id/Maintenance:CpuLabel", "id/Maintenance:Manual", "id/Scripts:Administrator",
        "id/Scripts:AutomatedScriptsPageEdit", "id/Scripts:EditPlaybook", "id/Scripts:gaming_runtimes_Category", "id/Scripts:Playbooks", "id/Scripts:PlaybookTypeTweak",
        "id/Security:CheckSecureBoot", "id/Security:FilterPlaceholder", "id/Security:StartupDriver", "id/Security:StartupIfeo", "id/Security:StartupPageTitle",
        "id/Tools:EditQuickAccess", "id/Tools:EditToolNamed", "id/Tweaks:RegistryTweaksPageEdit", "pt/Devices:ColumnCategory", "pt/Devices:DriverStatusColumn",
        "pt/Devices:InputMouse", "pt/Devices:PriorityNormal", "pt/Devices:TabDrivers", "pt/Maintenance:Manual", "pt/Scripts:ImportFilter",
        "pt/Scripts:Playbooks", "pt/Scripts:PlaybookTypeScript", "pt/Security:StartupCategoryDrivers", "pt/Security:StartupCategoryLogon", "pt/Security:StartupDriver",
        "pt/UI:SplashInterface", "tr/Devices:PlatformTitle", "tr/Devices:PriorityNormal", "uk/Scripts:Playbooks", "vi/Security:CheckSecureBoot",
        "it/Latency:ColumnDriver", "pt/Latency:ColumnDriver",
        "de/Devices:NvidiaPreset", "id/Devices:NvidiaPreset", "it/Devices:NvidiaPreset", "pl/Devices:NvidiaPreset",
        "Devices:NvidiaRebarName", "Devices:NvidiaLatencyUltra",
        "fr/Latency:ColumnTotal", "es/Latency:ColumnTotal", "pt/Latency:ColumnTotal", "de/Latency:ColumnCpus", "pt/Latency:ColumnCpus"
    ];

    [TestCaseSource(nameof(ResourceCases))]
    public void TextIsTranslatedUnlessItIsANameOrTechnicalTerm(string domain, string culture)
    {
        var manager = new ResourceManager($"TweakHub.Resources.{domain}", typeof(L).Assembly);
        var neutral = Read(manager.GetResourceSet(CultureInfo.InvariantCulture, true, false));
        var translated = Read(manager.GetResourceSet(CultureInfo.GetCultureInfo(culture), true, false));

        var untranslated = neutral.Keys
            .Where(key => translated.TryGetValue(key, out var value) && value == neutral[key] && Regex.IsMatch(value, "[A-Za-z]{4,}"))
            .Where(key => !SameAsEnglish.Contains($"{domain}:{key}") && !SameAsEnglish.Contains($"{culture[..2]}/{domain}:{key}"))
            .ToList();
        Assert.That(untranslated, Is.Empty, $"Still in English in {domain}.{culture}.resx (translate it, or add a name or technical term to SameAsEnglish)");
    }

    private static IEnumerable<TestCaseData> ResourceCases() =>
        from domain in Domains from culture in Cultures select new TestCaseData(domain, culture);

    private static Dictionary<string, string> Read(ResourceSet? resources) => resources?.Cast<DictionaryEntry>()
        .ToDictionary(entry => (string)entry.Key, entry => (string)entry.Value!) ?? [];

    private static string[] Placeholders(string value) => Regex.Matches(value, @"\{\d+(?::[^}]*)?\}")
        .Select(match => match.Value).Order().ToArray();
}
