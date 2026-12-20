using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace TweakHub.Services;

internal sealed record WingetCatalogPackage(string Name, string Id)
{
    public string Source => WingetCatalog.Source;
}

internal static class WingetCatalog
{
    public const string Source = "winget";
    private const int NoPackagesFound = unchecked((int)0x8A150014);
    private const int EastAsianWidth = 0x1004;
    private const int Fullwidth = 3;
    private const int Wide = 5;
    private static readonly Regex TableHeader = new(@"(?<!\S)id +(?<version>\S+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LocalizedHeader = new(@"^\S+(?: +\S+)*? +(?<id>\S+) +(?<version>\S+)(?: +\S+)? *$");
    private static readonly Regex PackageId = new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{1,127}\z");
    private static readonly Regex AnsiEscape = new(@"\x1B\[[0-?]*[ -/]*[@-~]");

    public static async Task<IReadOnlyList<WingetCatalogPackage>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        var result = await RunAsync(["search", $"--query={query}", "--count", "25"], TimeSpan.FromSeconds(25), cancellationToken);
        return ParseSearch(result.ExitCode, result.Output);
    }

    public static async Task<string?> GetPublisherAsync(string id, CancellationToken cancellationToken)
    {
        UserDataService.ValidateWingetId(id);
        try
        {
            var args = new[] { "show", "--id", id, "--exact", "--output-locale", "en-US" };
            var result = await RunAsync(args, TimeSpan.FromSeconds(5), cancellationToken);
            if (result.ExitCode != 0) return null;
            const string label = "Publisher:";
            var publisher = result.Output.Split('\n').FirstOrDefault(line => line.StartsWith(label, StringComparison.Ordinal));
            return publisher?[label.Length..].Trim();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or TimeoutException)
        {
            return null;
        }
    }

    // The CLI prints a localized table. Use the header's column offsets and ignore ellipsized or
    // misaligned identifiers rather than adding an approximate identifier to a playbook.
    internal static IReadOnlyList<WingetCatalogPackage> ParseSearch(int exitCode, string output)
    {
        if (exitCode == NoPackagesFound) return [];
        if (exitCode != 0) throw new InvalidOperationException($"WinGet (0x{exitCode:X8})");
        var lines = AnsiEscape.Replace(output, string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var divider = Array.FindIndex(lines, line => line.Length >= 10 && line.All(character => character == '-'));
        if (divider < 1) throw new InvalidDataException("WinGet");
        var headerLine = lines[divider - 1];
        var header = TableHeader.Match(headerLine);
        var idOffset = header.Index;
        if (!header.Success)
        {
            header = LocalizedHeader.Match(headerLine);
            if (!header.Success) throw new InvalidDataException("WinGet");
            idOffset = header.Groups["id"].Index;
        }
        var idColumn = ColumnWidth(headerLine[..idOffset]);
        var versionColumn = ColumnWidth(headerLine[..header.Groups["version"].Index]);
        var catalog = new List<WingetCatalogPackage>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(divider + 1))
        {
            var idStart = ColumnIndex(line, idColumn);
            var versionStart = ColumnIndex(line, versionColumn);
            if (idStart < 1 || versionStart <= idStart || versionStart >= line.Length ||
                line[idStart - 1] != ' ' || line[versionStart - 1] != ' ')
                continue;
            var id = line[idStart..versionStart].TrimEnd();
            var name = line[..idStart].Trim();
            if (!PackageId.IsMatch(id) || id.EndsWith("...", StringComparison.Ordinal) || name.Length == 0 || !ids.Add(id))
                continue;
            catalog.Add(new WingetCatalogPackage(name, id));
        }
        if (catalog.Count == 0) throw new InvalidDataException("WinGet");
        return catalog;
    }

    // WinGet aligns text by ICU grapheme widths, rather than UTF-16 indices.
    private static int ColumnWidth(string value)
    {
        int width = 0;
        var elements = StringInfo.GetTextElementEnumerator(value);
        while (elements.MoveNext()) width += ElementWidth(value, elements.ElementIndex);
        return width;
    }

    private static int ColumnIndex(string line, int target)
    {
        int column = 0;
        var elements = StringInfo.GetTextElementEnumerator(line);
        while (elements.MoveNext() && column <= target)
        {
            if (column == target) return elements.ElementIndex;
            column += ElementWidth(line, elements.ElementIndex);
        }
        return -1;
    }

    private static int ElementWidth(string value, int index) =>
        value[index] < 128 ? 1 :
        GetUnicodeProperty(Rune.GetRuneAt(value, index).Value, EastAsianWidth) is Fullwidth or Wide ? 2 : 1;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("icu.dll", EntryPoint = "u_getIntPropertyValue", CallingConvention = CallingConvention.Cdecl)]
    private static extern int GetUnicodeProperty(int codePoint, int property);

    private static async Task<(int ExitCode, string Output)> RunAsync(string[] arguments, TimeSpan duration, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(duration);
        var processInfo = new ProcessStartInfo(SystemTools.Winget)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) processInfo.ArgumentList.Add(argument);
        processInfo.ArgumentList.Add("--source");
        processInfo.ArgumentList.Add(Source);
        processInfo.ArgumentList.Add("--disable-interactivity");
        using var process = Process.Start(processInfo) ?? throw new InvalidOperationException("WinGet");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            await Task.WhenAll(output, process.StandardError.ReadToEndAsync(timeout.Token), process.WaitForExitAsync(timeout.Token));
            return (process.ExitCode, await output);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { Debug.WriteLine(ex.Message); }
            token.ThrowIfCancellationRequested();
            throw new TimeoutException("WinGet");
        }
    }
}
