using System.IO;
using Microsoft.Win32;

namespace TweakHub.Services;

internal enum EnhancementResult { Off, Unavailable, Failed }

/// <summary>
/// "Disable all enhancements" of an audio device: PKEY_AudioEndpoint_Disable_SysFx in the endpoint's FxProperties, where the
/// classic Sound panel stores it. Windows lets standard users write it and the audio engine reads it on the next stream.
/// The value found is saved first, so that only what TweakHub changed is put back.
/// </summary>
internal sealed class AudioEnhancements
{
    private const string ValueName = "{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5";
    private readonly RegistryKey _audio;
    private readonly Func<string> _journalPath;

    public static AudioEnhancements Instance { get; } = new(
        RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64),
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio",
        () => Path.Combine(AppDataPath.UndoPath, "audio-enhancements.json"));

    private readonly string _root;

    internal AudioEnhancements(RegistryKey audio, string root, Func<string> journalPath) => (_audio, _root, _journalPath) = (audio, root, journalPath);

    public bool HasSaved => Load().Count > 0;

    // By endpoint id: the value before TweakHub's first change, null when there was none.
    private Dictionary<string, int?> Load() => JsonStore.Load<Dictionary<string, int?>>(_journalPath());

    // An endpoint id is "{0.0.<flow>.00000000}.{guid}", flow 1 being capture.
    private RegistryKey? Open(string endpointId)
    {
        var dot = endpointId.LastIndexOf('.');
        if (dot < 0 || !Guid.TryParseExact(endpointId[(dot + 1)..], "B", out var guid)) return null;
        var flow = endpointId.StartsWith("{0.0.1.", StringComparison.Ordinal) ? "Capture" : "Render";
        // Only these rights: asking for full write access would be denied to a standard user.
        return _audio.OpenSubKey($@"{_root}\{flow}\{guid:B}\FxProperties", RegistryKeyPermissionCheck.ReadWriteSubTree,
            System.Security.AccessControl.RegistryRights.QueryValues | System.Security.AccessControl.RegistryRights.SetValue);
    }

    /// <summary>Unavailable: the driver registers no effects for this endpoint, so there is nothing to turn off.</summary>
    public EnhancementResult TurnOff(string endpointId)
    {
        using var key = Open(endpointId);
        if (key is null) return EnhancementResult.Unavailable;
        var current = key.GetValue(ValueName);
        if (current is 1) return EnhancementResult.Off;
        // A value of another type could not be put back as it was.
        if (current is not (null or int)) return EnhancementResult.Failed;
        var saved = Load();
        if (saved.TryAdd(endpointId, current as int?)) JsonStore.Save(_journalPath(), saved);
        key.SetValue(ValueName, 1, RegistryValueKind.DWord);
        return key.GetValue(ValueName) is 1 ? EnhancementResult.Off : EnhancementResult.Failed;
    }

    /// <summary>Puts back what TurnOff found. A device changed since by the user is left as it is; false when one could not be restored.</summary>
    public bool Restore()
    {
        var saved = Load();
        var complete = true;
        foreach (var (endpointId, previous) in saved.ToList())
        {
            using var key = Open(endpointId);
            // A removed device keeps no setting to restore.
            if (key is not null && key.GetValue(ValueName) is 1)
            {
                if (previous is { } value) key.SetValue(ValueName, value, RegistryValueKind.DWord);
                else key.DeleteValue(ValueName, false);
                if (key.GetValue(ValueName) as int? != previous) { complete = false; continue; }
            }
            saved.Remove(endpointId);
        }
        JsonStore.Save(_journalPath(), saved);
        return complete;
    }
}
