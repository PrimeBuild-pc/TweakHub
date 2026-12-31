using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TweakHub.Services;

internal enum NvidiaAppFeature { Overlay, DriverDownload, GameOptimization, UsageData }

/// <summary>
/// Four switches of the NVIDIA App. NVIDIA documents none of them: the places were found by flipping each one in
/// NVIDIA App 11.0.9 and comparing. The App's background service keeps its own copy until Windows restarts.
/// </summary>
internal sealed class NvidiaAppSettingsService(string configPath, string accountPath, Func<string, int?> readOverlay, Action<string, int> writeOverlay)
{
    private const string OverlayKey = @"Software\NVIDIA Corporation\Global\ShadowPlay\NVSPCAPS";
    private static readonly string[] OverlayValues = ["IsShadowPlayEnabled", "IsShadowPlayEnabledUser"];

    // "Configuration, performance, and usage data" under Privacy: these two values are the ones seen, off and on.
    private const string DataOff = "RequiredOnly", DataOn = "RequiredFunctional";
    private static readonly Regex Privacy = new($"(\"privacySettings\"\\s*:\\s*\")({DataOff}|{DataOn})(\")");

    public static NvidiaAppSettingsService Instance { get; } = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"NVIDIA Corporation\NVIDIA app\NvBackend\config.xml"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"NVIDIA Corporation\NVIDIA app\NvAccount.json"),
        name =>
        {
            using var key = Registry.CurrentUser.OpenSubKey(OverlayKey);
            return key?.GetValue(name) is byte[] { Length: 4 } bytes ? BitConverter.ToInt32(bytes) : null;
        },
        (name, value) =>
        {
            using var key = Registry.CurrentUser.OpenSubKey(OverlayKey, writable: true) ?? throw new IOException(OverlayKey);
            key.SetValue(name, BitConverter.GetBytes(value), RegistryValueKind.Binary);
        });

    /// <summary>Whether the feature is on; null when this PC has nothing to switch.</summary>
    public bool? Read(NvidiaAppFeature feature)
    {
        if (feature == NvidiaAppFeature.Overlay)
            return readOverlay(OverlayValues[1]) is { } value ? value != 0 : null;
        if (feature == NvidiaAppFeature.UsageData)
        {
            if (!File.Exists(accountPath)) return null;
            var held = Privacy.Match(File.ReadAllText(accountPath));
            return held.Success ? held.Groups[2].Value == DataOn : null; // any other choice is left alone
        }
        if (!File.Exists(configPath)) return null;
        var match = Pattern(feature).Match(File.ReadAllText(configPath));
        return match.Success ? match.Groups[2].Value != "0" : null;
    }

    public void Write(NvidiaAppFeature feature, bool on)
    {
        if (feature == NvidiaAppFeature.Overlay)
        {
            foreach (var name in OverlayValues) writeOverlay(name, on ? 1 : 0);
            return;
        }
        if (feature == NvidiaAppFeature.UsageData)
        {
            var account = File.ReadAllText(accountPath);
            if (!Privacy.IsMatch(account)) throw new IOException(accountPath);
            // In place: the file's own permissions let the user change it, not replace it through a new one.
            File.WriteAllText(accountPath, Privacy.Replace(account, match => match.Groups[1].Value + (on ? DataOn : DataOff) + match.Groups[3].Value), new UTF8Encoding(false));
            return;
        }

        var text = File.ReadAllText(configPath);
        var pattern = Pattern(feature);
        if (!pattern.IsMatch(text)) throw new IOException(configPath);
        // Only the digit changes; the rest of NVIDIA's file stays byte for byte.
        var temporary = configPath + ".tweakhub";
        File.WriteAllText(temporary, pattern.Replace(text, match => match.Groups[1].Value + (on ? '1' : '0') + match.Groups[3].Value), new UTF8Encoding(false));
        File.Move(temporary, configPath, overwrite: true);
    }

    private static Regex Pattern(NvidiaAppFeature feature) => new(
        $"(<Setting name='{(feature == NvidiaAppFeature.DriverDownload ? "EnableAutomaticDriverDownload" : "EnableAutomaticApplyOPS")}' value=')(\\d+)(' />)");
}
