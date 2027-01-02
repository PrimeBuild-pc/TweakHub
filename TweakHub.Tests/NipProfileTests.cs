using System.IO;
using System.Text;
using System.Xml.Serialization;
using NUnit.Framework;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Tests;

public class NipProfileTests
{
    /// <summary>A base profile in memory: changes count only after Save, like the real one.</summary>
    private sealed class FakeDriver : INvidiaDrs
    {
        public Dictionary<uint, DrsData> User { get; } = [];
        public Dictionary<uint, DrsData> Predefined { get; } = [];
        public HashSet<uint> Unknown { get; } = [];
        public HashSet<uint> Refused { get; } = [];
        public int? SaveError;
        public bool IgnoreSaves;
        public int Saves, OpenSessions;
        public Action? OnWrite;

        public INvidiaDrsSession? Open() => new Session(this);

        private sealed class Session : INvidiaDrsSession
        {
            private readonly FakeDriver _driver;
            private readonly Dictionary<uint, DrsData> _user;
            public Session(FakeDriver driver) { _driver = driver; _user = new(driver.User); driver.OpenSessions++; }
            public string GpuName => "";
            public bool Supports(uint id) => !_driver.Unknown.Contains(id);
            public DrsValue Read(uint id) => throw new NotSupportedException();
            public IReadOnlyList<DrsEntry> Entries() => _user.Keys.Union(_driver.Predefined.Keys).Select(id => Get(id)!).ToList();
            public DrsEntry? Get(uint id) => _user.TryGetValue(id, out var value) ? new(id, $"Setting {id}", value, true)
                : _driver.Predefined.TryGetValue(id, out var own) ? new(id, $"Setting {id}", own, false) : null;
            public void Write(uint id, uint value) => throw new NotSupportedException();
            public void Write(uint id, DrsData value)
            {
                _driver.OnWrite?.Invoke();
                if (_driver.Refused.Contains(id)) throw new NvidiaDrsException("NvAPI_DRS_SetSetting", -104);
                _user[id] = value;
            }
            public void Delete(uint id) => _user.Remove(id);
            public void Save()
            {
                if (_driver.SaveError is { } error) throw new NvidiaDrsException("NvAPI_DRS_SaveSettings", error);
                _driver.Saves++;
                if (_driver.IgnoreSaves) return;
                _driver.User.Clear();
                foreach (var (id, value) in _user) _driver.User[id] = value;
            }
            public void Dispose() => _driver.OpenSessions--;
        }
    }

    // The shapes Profile Inspector serialises, to prove that it can read what is written here.
    public class Profile
    {
        public string ProfileName = "";
        public List<string> Executeables = [];
        public List<ProfileSetting> Settings = [];
    }

    public class ProfileSetting
    {
        public string SettingNameInfo = "";
        [XmlElement(ElementName = "SettingID")] public uint SettingId;
        public string SettingValue = "0";
        public SettingValueType ValueType;
    }

    public enum SettingValueType { Dword, AnsiString, String, Binary, Qword }

    public class Profiles : List<Profile>;

    private static DrsData Dword(uint value) => new(DrsType.Dword, value.ToString());

    private string _folder = null!;
    private FakeDriver _driver = null!;
    private NipProfileService _service = null!;
    private string BackupPath => Path.Combine(_folder, "undo.json");
    private string NipPath => Path.Combine(_folder, "profile.nip");

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("TweakHub-nip-test-").FullName;
        _driver = new FakeDriver();
        _service = new NipProfileService(_driver, BackupPath);
    }

    [TearDown]
    public void TearDown()
    {
        Assert.That(_driver.OpenSessions, Is.Zero, "Every session is closed, also after an error");
        Directory.Delete(_folder, true);
    }

    private static string Setting(string id, string value, string type = "Dword") =>
        $"<ProfileSetting><SettingNameInfo>S{id}</SettingNameInfo><SettingID>{id}</SettingID><SettingValue>{value}</SettingValue><ValueType>{type}</ValueType></ProfileSetting>";

    private static string Nip(string settings, string name = "Base Profile", string executables = "") =>
        $"<Profile><ProfileName>{name}</ProfileName><Executeables>{executables}</Executeables><Settings>{settings}</Settings></Profile>";

    private NipPlan Plan(params string[] profiles)
    {
        // As Profile Inspector may leave it: declared as UTF-16, written as UTF-8.
        File.WriteAllText(NipPath, $"<?xml version=\"1.0\" encoding=\"utf-16\"?><ArrayOfProfile>{string.Concat(profiles)}</ArrayOfProfile>");
        var (plan, error) = _service.Preview(NipPath);
        Assert.That(error, Is.Null);
        return plan!;
    }

    [Test]
    public void ExportHoldsTheUsersSettingsInTheFormProfileInspectorReads()
    {
        _driver.User[1] = Dword(uint.MaxValue);
        _driver.User[2] = new(DrsType.Binary, Convert.ToBase64String([1, 2, 3]));
        _driver.User[3] = new(DrsType.WString, "a <b> & \r\n c");
        _driver.User[4] = new(DrsType.String, "");
        _driver.Predefined[5] = Dword(7);

        Assert.That(_service.Export(NipPath), Is.EqualTo((4, (string?)null)));

        using var reader = new StringReader(File.ReadAllText(NipPath));
        var profile = ((Profiles)new XmlSerializer(typeof(Profiles)).Deserialize(reader)!).Single();
        Assert.That(profile.ProfileName, Is.EqualTo("Base Profile"));
        Assert.That(profile.Executeables, Is.Empty);
        Assert.That(profile.Settings.Select(setting => (setting.SettingId, setting.ValueType, setting.SettingValue)), Is.EqualTo(new[]
        {
            (1u, SettingValueType.Dword, "4294967295"), (2u, SettingValueType.Binary, "AQID"),
            (3u, SettingValueType.String, "a <b> & \r\n c"), (4u, SettingValueType.AnsiString, "")
        }));
        var (plan, error) = _service.Preview(NipPath);
        Assert.That(error, Is.Null);
        Assert.That((plan!.Changes.Count, plan.Unchanged, plan.Skipped.Count), Is.EqualTo((0, 4, 0)), "Importing what was exported changes nothing");
    }

    [Test]
    public void AFileWrittenByXmlSerializerIsRead()
    {
        var profiles = new Profiles
        {
            new Profile { ProfileName = "Base Profile", Settings = [new() { SettingId = 9, SettingValue = "3" }] }
        };
        using (var writer = new StreamWriter(NipPath, false, Encoding.Unicode)) new XmlSerializer(typeof(Profiles)).Serialize(writer, profiles);
        Assert.That(_service.Preview(NipPath).Plan!.Changes.Single().To, Is.EqualTo(Dword(3)));
    }

    [Test]
    public void ImportWritesAndUndoRestoresExactly()
    {
        _driver.User[1] = Dword(10);
        _driver.Predefined[2] = Dword(20);
        _driver.User[5] = Dword(50);
        var plan = Plan(Nip(Setting("1", "11") + Setting("2", "20") + Setting("3", "31") + Setting("5", "50")));

        Assert.That(plan.Unchanged, Is.EqualTo(1));
        Assert.That(plan.Changes, Is.EqualTo(new[]
        {
            new NipChange(1, "Setting 1", Dword(10), true, Dword(11)),
            new NipChange(2, "Setting 2", Dword(20), false, Dword(20)), // becomes the user's own, even at the same number
            new NipChange(3, "S3", null, false, Dword(31))
        }));
        Assert.That(_driver.Saves, Is.Zero, "The preview writes nothing");
        var backedUp = false;
        _driver.OnWrite = () => backedUp = File.Exists(BackupPath);

        Assert.That(_service.Import(plan).Error, Is.Null);
        Assert.That(backedUp, Is.True, "The old values are on disk before the driver changes");
        Assert.That(_driver.User, Is.EquivalentTo(new Dictionary<uint, DrsData> { [1] = Dword(11), [2] = Dword(20), [3] = Dword(31), [5] = Dword(50) }));

        // A new service, as after a restart of the app.
        _service = new NipProfileService(_driver, BackupPath);
        Assert.That(_service.PreviewUndo().Plan!.Changes.Select(change => (change.Id, change.To)),
            Is.EquivalentTo(new (uint, DrsData?)[] { (1, Dword(10)), (2, null), (3, null) }));
        Assert.That(_service.Undo().Error, Is.Null);
        Assert.That(_driver.User, Is.EquivalentTo(new Dictionary<uint, DrsData> { [1] = Dword(10), [5] = Dword(50) }));
        Assert.That(_service.CanUndo, Is.False);
        Assert.That(_service.Undo().Error, Is.EqualTo(L.Get("Tweaks:NoBackupAvailable")));
    }

    [Test]
    public void WhatCannotBeImportedIsReported()
    {
        _driver.Unknown.Add(8);
        _driver.User[9] = new(DrsType.WString, "text");
        var plan = Plan(
            Nip(Setting("1", "1") + Setting("1", "2") + Setting("0", "1") + Setting("x", "1") + Setting("2", "-1") + Setting("3", "5", "Qword")
                + Setting("4", "not base64", "Binary") + Setting("8", "1") + Setting("9", "1")),
            Nip(Setting("5", "1") + Setting("6", "1"), "Some Game"),
            Nip(Setting("7", "1"), "Base Profile", "<string>game.exe</string>"));

        Assert.That(plan.Changes.Select(change => (change.Id, change.To)), Is.EqualTo(new[] { (1u, Dword(1)) }));
        Assert.That(plan.Skipped.Select(skipped => skipped.Reason), Is.EquivalentTo(new[]
        {
            NipSkipReason.Duplicate, NipSkipReason.InvalidId, NipSkipReason.InvalidId, NipSkipReason.InvalidValue, NipSkipReason.UnsupportedType,
            NipSkipReason.InvalidValue, NipSkipReason.UnknownToDriver, NipSkipReason.TypeMismatch, NipSkipReason.PerGameProfile, NipSkipReason.PerGameProfile
        }));
        Assert.That(plan.Skipped.Where(skipped => skipped.Reason == NipSkipReason.PerGameProfile).Sum(skipped => skipped.Count), Is.EqualTo(3));
    }

    [TestCase("not xml")]
    [TestCase("<Profiles/>")]
    [TestCase("<!DOCTYPE ArrayOfProfile [<!ENTITY a \"aaaa\">]><ArrayOfProfile/>")]
    [TestCase("<!DOCTYPE ArrayOfProfile SYSTEM \"file:///c:/windows/win.ini\"><ArrayOfProfile/>")]
    public void HostileOrForeignFilesAreRefused(string content)
    {
        File.WriteAllText(NipPath, content);
        var (plan, error) = _service.Preview(NipPath);
        Assert.That(plan, Is.Null);
        Assert.That(error, Does.StartWith(L.Format("Devices:NipInvalidFile", "")));
    }

    [Test]
    public void ASettingWithABlankNameIsListedByItsId()
    {
        var content = NipFile.Parse("<ArrayOfProfile><Profile><ProfileName>Base Profile</ProfileName><Settings><ProfileSetting>"
            + "<SettingNameInfo> </SettingNameInfo><SettingID>6505105</SettingID><SettingValue>1</SettingValue><ValueType>Dword</ValueType>"
            + "</ProfileSetting></Settings></Profile></ArrayOfProfile>", "Base Profile");
        Assert.That(content.Settings.Single().Name, Is.EqualTo("6505105"));
    }

    [Test]
    public void AHugeFileIsRefused()
    {
        File.WriteAllBytes(NipPath, new byte[NipFile.MaxBytes + 1]);
        Assert.That(_service.Preview(NipPath).Error, Is.Not.Null);
    }

    [Test]
    public void ASettingTheDriverRefusesIsReportedAndTheOthersAreUndoable()
    {
        _driver.Refused.Add(2);
        var result = _service.Import(Plan(Nip(Setting("1", "1") + Setting("2", "2"))));
        Assert.That(result.Error, Is.Null);
        Assert.That(result.Refused, Is.EqualTo(new[] { "S2" }));
        Assert.That(_driver.User.Keys, Is.EqualTo(new[] { 1u }));
        Assert.That(_service.PreviewUndo().Plan!.Changes.Select(change => change.Id), Is.EqualTo(new[] { 1u }));
    }

    [Test]
    public void AFailedImportKeepsTheUndoOfTheOneBefore()
    {
        _service.Import(Plan(Nip(Setting("1", "1"))));
        var next = Plan(Nip(Setting("2", "2")));
        _driver.SaveError = NvidiaDrsException.InvalidUserPrivilege;
        Assert.That(_service.Import(next).Error, Is.EqualTo(L.Get("Devices:NvidiaNeedsAdministrator")));
        _driver.SaveError = null;
        _driver.Refused.Add(2);
        Assert.That(_service.Import(next).Refused, Has.Count.EqualTo(1));

        Assert.That(_service.Undo().Error, Is.Null);
        Assert.That(_driver.User, Is.Empty);
    }

    [Test]
    public void WhatTheDriverDoesNotKeepIsNotReportedAsDone()
    {
        var plan = Plan(Nip(Setting("1", "1")));
        _driver.IgnoreSaves = true;
        Assert.That(_service.Import(plan).Error, Is.EqualTo(L.Get("Devices:NvidiaVerifyFailed")));
        Assert.That(_service.CanUndo, Is.True);
    }

    [Test]
    public void TheSettingLayoutCarriesEveryType()
    {
        foreach (var value in new[] { Dword(7), new DrsData(DrsType.Binary, "AQID"), new DrsData(DrsType.String, "ansi"), new DrsData(DrsType.WString, "wide è") })
        {
            var entry = NvidiaDrs.Layout.ParseEntry(NvidiaDrs.Layout.ForWrite(42, value));
            Assert.That(entry, Is.EqualTo(new DrsEntry(42, "", value, true)));
        }
    }

    [Test]
    public void TheRealDriverIsReadOnlyHereAndMayBeMissing()
    {
        using var session = new NvidiaDrs().Open();
        if (session is null) Assert.Pass("No NVIDIA driver");
        var entries = session!.Entries();
        Assert.That(session.BaseProfileName, Is.Not.Empty);
        Assert.That(entries.Select(entry => entry.Id), Is.Unique);
        Assert.That(entries.Where(entry => entry.IsUser).All(entry => session.Get(entry.Id) == entry), Is.True);
    }
}
