using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace TweakHub.Services;

internal enum NipSkipReason { PerGameProfile, InvalidId, UnsupportedType, InvalidValue, Duplicate, TooMany, UnknownToDriver, TypeMismatch, CannotBackUp }

/// <summary>Something in a file that will not be imported. <see cref="Count"/> is the number of settings it stands for.</summary>
internal sealed record NipSkipped(string What, NipSkipReason Reason, int Count = 1);

internal sealed record NipSetting(uint Id, string Name, DrsData Value);

/// <param name="Settings">Those of the global profile, at most one per id.</param>
internal sealed record NipContent(IReadOnlyList<NipSetting> Settings, IReadOnlyList<NipSkipped> Skipped);

/// <summary>
/// The .nip format of NVIDIA Profile Inspector (https://github.com/Orbmu2k/nvidiaProfileInspector, MIT): the XmlSerializer
/// form of a list of profiles. Files come from strangers, so no DTD, no external entities and hard limits.
/// </summary>
internal static class NipFile
{
    internal const int MaxBytes = 8 * 1024 * 1024, MaxSettings = 4096;

    // The names Profile Inspector and the driver use for the global profile; an empty one selects it too.
    private static readonly string[] GlobalNames = ["", "Base Profile", "GLOBAL DRIVER PROFILE", "_GLOBAL_DRIVER_PROFILE (Base Profile)"];

    /// <summary>The names of the file's value types, in the order of <see cref="DrsType"/>.</summary>
    private static readonly string[] TypeNames = ["Dword", "Binary", "AnsiString", "String"];

    /// <exception cref="InvalidDataException">Not a .nip file, or too large.</exception>
    public static NipContent Load(string path, string baseProfileName)
    {
        using var stream = File.OpenRead(path);
        var bytes = new byte[MaxBytes + 1];
        var length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        if (length > MaxBytes) throw new InvalidDataException("The file is too large.");
        // Profile Inspector declares UTF-16 but may write UTF-8, so the byte order mark decides, not the declaration.
        using var reader = new StreamReader(new MemoryStream(bytes, 0, length), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return Parse(reader.ReadToEnd(), baseProfileName);
    }

    internal static NipContent Parse(string xml, string baseProfileName)
    {
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                CheckCharacters = false
            });
            document = XDocument.Load(reader);
        }
        catch (XmlException ex) { throw new InvalidDataException(ex.Message, ex); }
        if (document.Root is not { Name.LocalName: "ArrayOfProfile" } root) throw new InvalidDataException("No ArrayOfProfile element.");

        var settings = new Dictionary<uint, NipSetting>();
        var skipped = new List<NipSkipped>();
        foreach (var profile in root.Elements("Profile"))
        {
            var name = (string?)profile.Element("ProfileName") ?? string.Empty;
            var entries = profile.Element("Settings")?.Elements("ProfileSetting").ToList() ?? [];
            if (profile.Element("Executeables")?.HasElements == true
                || !(GlobalNames.Contains(name, StringComparer.OrdinalIgnoreCase) || name.Equals(baseProfileName, StringComparison.OrdinalIgnoreCase)))
            {
                skipped.Add(new(Short(name), NipSkipReason.PerGameProfile, entries.Count));
                continue;
            }
            foreach (var entry in entries)
            {
                var label = (string?)entry.Element("SettingNameInfo") is { } info && !string.IsNullOrWhiteSpace(info) ? info : (string?)entry.Element("SettingID") ?? "?";
                label = Short(label);
                if (!uint.TryParse((string?)entry.Element("SettingID"), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id == 0)
                    skipped.Add(new(label, NipSkipReason.InvalidId));
                else if (Array.IndexOf(TypeNames, (string?)entry.Element("ValueType") ?? TypeNames[0]) is var type && type < 0)
                    skipped.Add(new(label, NipSkipReason.UnsupportedType));
                else if (Value((DrsType)type, (string?)entry.Element("SettingValue")) is not { } value)
                    skipped.Add(new(label, NipSkipReason.InvalidValue));
                else if (settings.ContainsKey(id))
                    skipped.Add(new(label, NipSkipReason.Duplicate));
                else if (settings.Count == MaxSettings)
                    skipped.Add(new(label, NipSkipReason.TooMany));
                else
                    settings.Add(id, new(id, label, value));
            }
        }
        return new([.. settings.Values], skipped);
    }

    // Names are only shown, so a huge one must not fill the screen.
    private static string Short(string name) => name.Length <= 80 ? name : name[..80] + "…";

    /// <summary>The value in canonical form, or null when the text does not fit the type.</summary>
    private static DrsData? Value(DrsType type, string? text)
    {
        if (text is null) return null;
        switch (type)
        {
            case DrsType.Dword:
                return uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                    ? new(type, number.ToString(CultureInfo.InvariantCulture)) : null;
            case DrsType.Binary:
                var bytes = new byte[NvidiaDrs.Layout.BinaryMax];
                return Convert.TryFromBase64String(text, bytes, out var length) ? new(type, Convert.ToBase64String(bytes, 0, length)) : null;
            default:
                return text.Length <= NvidiaDrs.Layout.StringMax && !text.Contains('\0') ? new(type, text) : null;
        }
    }

    /// <summary>One global profile that Profile Inspector finds again by its name. Save it as UTF-16, as declared.</summary>
    public static string Write(string baseProfileName, IEnumerable<NipSetting> settings)
    {
        var document = new XElement("ArrayOfProfile",
            new XElement("Profile",
                new XElement("ProfileName", baseProfileName),
                new XElement("Executeables"),
                new XElement("Settings", settings.Select(setting => new XElement("ProfileSetting",
                    new XElement("SettingNameInfo", setting.Name),
                    new XElement("SettingID", setting.Id),
                    new XElement("SettingValue", setting.Value.Text),
                    new XElement("ValueType", TypeNames[(int)setting.Value.Type]))))));
        var text = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-16\"?>\r\n");
        using (var writer = XmlWriter.Create(text, new XmlWriterSettings { Indent = true, OmitXmlDeclaration = true, NewLineHandling = NewLineHandling.Entitize }))
            document.Save(writer);
        return text.ToString();
    }

    /// <summary>Whether XML can carry the text.</summary>
    internal static bool CanHold(string text)
    {
        try
        {
            XmlConvert.VerifyXmlChars(text);
            return true;
        }
        catch (XmlException) { return false; }
    }
}
