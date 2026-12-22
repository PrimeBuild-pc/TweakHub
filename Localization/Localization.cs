using System.Collections.Concurrent;
using System.Globalization;
using System.Resources;
using System.Windows;
using System.Windows.Markup;

namespace TweakHub.Localization;

public static class L
{
    private static readonly ConcurrentDictionary<string, ResourceManager> Managers = new();
    // Order of the language menu; a language is listed here once its Resources\*.<code>.resx files exist.
    internal static readonly (string Code, string Name)[] Languages =
    [
        ("en", "English"), ("vi", "Tiếng Việt"), ("zh-TW", "繁體中文"), ("zh-CN", "简体中文"), ("ru", "Русский"), ("fr", "Français"), ("de", "Deutsch"), ("he", "עברית"), ("ko", "한국어"), ("es", "Español"), ("ja", "日本語"), ("pl", "Polski"), ("pt-BR", "Português (Brasil)"), ("tr", "Türkçe"), ("ar", "العربية"), ("id", "Bahasa Indonesia"), ("it", "Italiano"), ("fa", "فارسی"), ("hu", "Magyar"), ("uk", "Українська")
    ];
    private static readonly string[] Supported = Languages.Select(language => language.Code).ToArray();
    private static CultureInfo _systemCulture = CultureInfo.CurrentUICulture;

    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en");

    public static void Initialize(string? language)
    {
        _systemCulture = CultureInfo.CurrentUICulture;
        Culture = ResolveCulture(language, _systemCulture);
        CultureInfo.CurrentUICulture = Culture;
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
    }

    internal static CultureInfo ResolveCulture(string? language, CultureInfo systemCulture)
    {
        var normalized = Normalize(language);
        return Create(normalized != "System" ? normalized : MatchSystemLanguage(systemCulture.Name));
    }

    internal static string MatchSystemLanguage(string systemName)
    {
        var parts = systemName.Split('-', '_');
        var language = parts[0].ToLowerInvariant() switch { "iw" => "he", "in" => "id", var value => value };
        var code = language switch
        {
            "zh" => parts.Skip(1).Any(part => part.ToUpperInvariant() is "TW" or "HK" or "MO" or "HANT") ? "zh-TW" : "zh-CN",
            "pt" => "pt-BR",
            _ => language
        };
        // Traditional Chinese falls back to Simplified rather than English while zh-TW is not listed.
        return Supported.Contains(code) ? code : language == "zh" ? "zh-CN" : "en";
    }

    private static CultureInfo Create(string code)
    {
        var culture = CultureInfo.GetCultureInfo(code);
        if (!culture.TextInfo.IsRightToLeft) return culture;
        // Numbers, sizes and Gregorian dates stay as written in left-to-right technical text.
        var copy = (CultureInfo)culture.Clone();
        copy.NumberFormat = (NumberFormatInfo)NumberFormatInfo.InvariantInfo.Clone();
        copy.DateTimeFormat = (DateTimeFormatInfo)DateTimeFormatInfo.InvariantInfo.Clone();
        return copy;
    }

    public static bool IsRightToLeft => Culture.TextInfo.IsRightToLeft;

    public static MessageBoxOptions MessageBoxOptions =>
        IsRightToLeft ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : MessageBoxOptions.None;

    // Window itself already overrides FlowDirection, so each of our window types gets the right-to-left default.
    public static void ApplyFlowDirection()
    {
        if (!IsRightToLeft) return;
        foreach (var window in typeof(L).Assembly.GetTypes().Where(type => type.IsSubclassOf(typeof(Window))))
            FrameworkElement.FlowDirectionProperty.OverrideMetadata(window,
                new FrameworkPropertyMetadata(FlowDirection.RightToLeft, FrameworkPropertyMetadataOptions.Inherits));
    }

    public static bool RequiresRestart(string? language) => ResolveCulture(language, _systemCulture).Name != Culture.Name;

    public static string Normalize(string? language) => language switch
    {
        null or "" or "System" => "System",
        var value when Supported.Contains(value, StringComparer.OrdinalIgnoreCase) =>
            Supported.First(code => code.Equals(value, StringComparison.OrdinalIgnoreCase)),
        _ => "System"
    };

    public static string Get(string reference)
    {
        var separator = reference.IndexOf(':');
        var domain = separator < 0 ? "UI" : reference[..separator];
        var key = separator < 0 ? reference : reference[(separator + 1)..];
        var manager = Managers.GetOrAdd(domain, name => new ResourceManager($"TweakHub.Resources.{name}", typeof(L).Assembly));
        return manager.GetString(key, Culture) ?? key;
    }

    public static string Format(string reference, params object?[] args) =>
        string.Format(Culture, Get(reference), args);
}

[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => L.Get(key);
}
