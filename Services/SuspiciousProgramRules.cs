using System.IO;
using System.Text.RegularExpressions;
using TweakHub.Localization;

namespace TweakHub.Services;

public enum SuspicionLevel { Check, Warning }

/// <summary>A program worth a look, with why. Reasons are Security:CheckReason* keys: facts, never a malware verdict.</summary>
public sealed record SuspiciousProgram(
    string Path, SuspicionLevel Level, IReadOnlyList<(string Key, string Detail)> Reasons, TrustState Trust, string Signer,
    IReadOnlyList<NetworkConnection> PublicConnections, IReadOnlyList<StartupEntry> Startup)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string LevelText => L.Get($"Security:CheckLevel{Level}");
    public bool IsWarning => Level == SuspicionLevel.Warning;
    public string TrustText => SystemTriageService.TrustText(Trust, Signer);
    public string ReasonsText => string.Join("\n", Reasons.Select(reason => "• " + L.Format($"Security:CheckReason{reason.Key}", reason.Detail)));
    public bool HasConnections => PublicConnections.Count > 0;
    public bool HasStartup => Startup.Count > 0;
    /// <summary>The whole command line: the arguments often say more than the program.</summary>
    public string StartupText => string.Join("\n", Startup.Select(entry => $"{entry.KindText} · {entry.Name}: {entry.Command}"));
}

/// <summary>
/// Crosses what the System scan already collected. Only combinations count: being unsigned, being online or starting
/// with Windows is ordinary on its own, and what cannot be read is never reported.
/// </summary>
public static class SuspiciousProgramRules
{
    private const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');

    private static readonly string[] SystemFolders = [Windows + @"\System32", Windows + @"\SysWOW64"];
    private static readonly string[] WbemFolders = [Windows + @"\System32\wbem", Windows + @"\SysWOW64\wbem"];

    // Names malware borrows, with the folders Windows runs them from (the first one is shown to the user).
    private static readonly Dictionary<string, string[]> SystemProcesses = new[]
        {
            "svchost", "lsass", "lsaiso", "csrss", "smss", "wininit", "winlogon", "services", "spoolsv", "taskhostw",
            "dwm", "conhost", "dllhost", "rundll32", "sihost", "fontdrvhost", "ctfmon", "audiodg", "RuntimeBroker"
        }.ToDictionary(name => name + ".exe", _ => SystemFolders, StringComparer.OrdinalIgnoreCase)
        .Concat([new("explorer.exe", [Windows, Windows + @"\SysWOW64"]), new("wmiprvse.exe", WbemFolders)])
        .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);

    private static readonly string[] ScriptHosts = ["powershell.exe", "pwsh.exe", "cmd.exe", "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe"];

    private static readonly Regex DoubleExtension = new(
        @"\.(?:pdf|docx?|xlsx?|pptx?|txt|rtf|csv|html?|jpe?g|png|gif|mp3|mp4|avi|mov|zip|rar)\s*\.(?:exe|scr|com|pif|bat|cmd|vbs|vbe|js|jse|wsf|hta|ps1)$", Loose);
    private static readonly Regex Script = new(@"\.(?:bat|cmd|vbs|vbe|js|jse|ps1|wsf|hta)$", Loose);
    private static readonly Regex TempOrAppData = new(@"[\\/](?:AppData|Temp)(?=[\\/""'\s]|$)|\$env:(?:APPDATA|LOCALAPPDATA|TEMP|TMP)\b", Loose);

    public static IReadOnlyList<SuspiciousProgram> Evaluate(SystemTriage triage)
    {
        var connections = triage.Connections.Where(c => c.Path.Length > 0).ToLookup(c => c.Path, StringComparer.OrdinalIgnoreCase);
        // A disabled entry starts nothing.
        var startup = triage.Startup.Where(s => s.Enabled && !s.IsMissing && s.Path.Length > 0)
            .ToLookup(s => s.Path, StringComparer.OrdinalIgnoreCase);

        return connections.Select(group => group.Key).Concat(startup.Select(group => group.Key))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            // A bare "powershell.exe" stays unresolved (it is not in System32) and is still a script host.
            .Where(path => System.IO.Path.IsPathFullyQualified(path) || IsScriptHost(path))
            .Select(path => Judge(path, connections[path].ToList(), startup[path].ToList()))
            .OfType<SuspiciousProgram>()
            .OrderByDescending(program => program.Level).ThenBy(program => program.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static SuspiciousProgram? Judge(string path, List<NetworkConnection> connections, List<StartupEntry> startup)
    {
        var (trust, signer, status) = startup.Count > 0
            ? (startup[0].Trust, startup[0].Signer, startup[0].SignatureStatus)
            : (connections[0].Trust, connections[0].Signer, connections[0].SignatureStatus);
        var online = connections.Where(c => c.HasPublicRemote).DistinctBy(c => c.RemoteText).ToList();
        var warnings = new List<(string, string)>();
        var checks = new List<(string, string)>();

        if (SystemProcesses.TryGetValue(System.IO.Path.GetFileName(path), out var folders)
            && !folders.Contains(System.IO.Path.GetDirectoryName(path), StringComparer.OrdinalIgnoreCase))
            warnings.Add(("SystemName", folders[0]));
        if (status == "HashMismatch") warnings.Add(("BadSignature", ""));
        if (path.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase)) warnings.Add(("RecycleBin", ""));
        if (DoubleExtension.IsMatch(path)) warnings.Add(("DoubleExtension", ""));

        // UnknownError without a certificate is a file that could not be read; with one, an untrusted (self-made) signature.
        var unsigned = status is "NotSigned" or "NotTrusted" || status == "UnknownError" && signer.Length > 0;
        if (unsigned)
        {
            if (InTemp(path)) checks.Add(("UnsignedTemp", ""));
            if (InWritableFolder(path))
            {
                if (online.Count > 0) checks.Add(("UnsignedNetwork", ""));
                if (startup.Count > 0) checks.Add(("UnsignedStartup", ""));
            }
        }

        var scripted = new List<StartupEntry>();
        foreach (var entry in startup.Where(entry => !entry.IsWindowsComponent))
        {
            var found = checks.Count;
            var host = IsScriptHost(entry.Path);
            // A script in the Startup folder is run by its host without naming it.
            if (host ? TempOrAppData.IsMatch(Arguments(entry)) : Script.IsMatch(entry.Path) && TempOrAppData.IsMatch(entry.Path))
                checks.Add(("ScriptPath", entry.Name));
            if (host && StartupEntry.EncodedCommand.IsMatch(entry.Command))
                checks.Add(("ScriptEncoded", entry.Name));
            if (checks.Count > found) scripted.Add(entry);
        }
        // Many unrelated entries share one host: list only those that gave a reason.
        if (warnings.Count == 0 && IsScriptHost(path)) startup = scripted;

        if (warnings.Count == 0 && checks.Count == 0) return null;
        return new SuspiciousProgram(path, warnings.Count > 0 ? SuspicionLevel.Warning : SuspicionLevel.Check,
            warnings.Concat(checks).Distinct().ToList(), trust, signer, online, startup);
    }

    // The command may name the host without ".exe".
    private static bool IsScriptHost(string path)
    {
        var name = System.IO.Path.GetFileName(path);
        return ScriptHosts.Contains(System.IO.Path.HasExtension(name) ? name : name + ".exe", StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The command line without the program itself.</summary>
    private static string Arguments(StartupEntry entry)
    {
        var command = Environment.ExpandEnvironmentVariables(entry.Command).Trim();
        if (entry.SeveralActions) return command;
        var quoted = command.StartsWith('"');
        var end = quoted ? command.IndexOf('"', 1) : command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (end >= 0) return command[(end + (quoted ? 1 : 4))..];
        var space = command.IndexOf(' ');
        return space < 0 ? string.Empty : command[space..];
    }

    private static bool InTemp(string path) => path.Contains(@"\Temp\", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(System.IO.Path.GetTempPath(), StringComparison.OrdinalIgnoreCase);

    private static bool InWritableFolder(string path) =>
        StartupEntry.WritableRoots.Concat(StartupEntry.UserWritableWindowsFolders.Select(folder => $@"{Windows}\{folder}\"))
            .Any(root => path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        || path.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase) || InTemp(path);
}
