using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using TweakHub.Localization;

namespace TweakHub.Services;

/// <summary>
/// The printable battery report. It is written as one HTML page with vector charts and printed to PDF by the browser
/// engine Windows already has, so text stays selectable and every interface language is shaped correctly.
/// </summary>
public static class BatteryReportDocument
{
    private const int ChartWidth = 680, ChartHeight = 190, PlotLeft = 44, PlotRight = 80, PlotTop = 12, PlotBottom = 24;
    private const int MaxColumns = 16;

    /// <summary>Writes the report as PDF, or as HTML beside it when no browser can print. Returns the file written.</summary>
    public static async Task<string> SaveAsync(BatteryReport report, IReadOnlyList<BatteryFinding> findings, string pdfPath)
    {
        var html = BuildHtml(report, findings);
        if (FindBrowser() is { } browser && await PrintAsync(browser, html, pdfPath)) return pdfPath;
        var fallback = FallbackPath(pdfPath);
        await File.WriteAllTextAsync(fallback, html, new UTF8Encoding(false));
        return fallback;
    }

    // The save dialog only asked about the PDF: a page with the same name may be something else.
    internal static string FallbackPath(string pdfPath)
    {
        var path = Path.ChangeExtension(pdfPath, ".html");
        for (var number = 2; File.Exists(path); number++) path = $"{Path.ChangeExtension(pdfPath, null)} ({number}).html";
        return path;
    }

    internal static string? FindBrowser()
    {
        var roots = new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }.Select(Environment.GetFolderPath);
        return new[] { @"Microsoft\Edge\Application\msedge.exe", @"Google\Chrome\Application\chrome.exe" }
            .SelectMany(browser => roots.Select(root => Path.Combine(root, browser))).FirstOrDefault(File.Exists);
    }

    internal static async Task<bool> PrintAsync(string browser, string html, string pdfPath)
    {
        // Its own profile: with the user's one a running Edge would take the request over and print nothing.
        var folder = Path.Combine(AppDataPath.GetTemporaryDirectory(), $"{AppDataPath.TemporaryFilePrefix}{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(folder);
            var page = Path.Combine(folder, "report.html");
            var output = Path.Combine(folder, "report.pdf");
            await File.WriteAllTextAsync(page, html, new UTF8Encoding(false));
            var start = new ProcessStartInfo(browser) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var argument in new[]
                     {
                         "--headless", "--disable-gpu", "--no-first-run", "--disable-extensions", "--disable-sync",
                         // Edge drops administrator rights by starting again, and the process waited for would end too early.
                         "--do-not-de-elevate", $"--user-data-dir={Path.Combine(folder, "profile")}",
                         "--no-pdf-header-footer", $"--print-to-pdf={output}", new Uri(page).AbsoluteUri
                     })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null) return false;
            process.OutputDataReceived += (_, _) => { };
            process.ErrorDataReceived += (_, _) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                return false;
            }
            if (!File.Exists(output) || new FileInfo(output).Length < 1000) return false;
            File.Copy(output, pdfPath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
        finally
        {
            await DeleteFolderAsync(folder);
        }
    }

    // The browser's helper processes release the profile a moment after the main one ends.
    private static async Task DeleteFolderAsync(string folder)
    {
        for (var attempt = 0; attempt < 10 && Directory.Exists(folder); attempt++)
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Task.Delay(300); }
        }
    }

    // The charts stay left to right in every language, so a right-to-left label needs its own direction.
    private static string Isolate(string text) => L.IsRightToLeft ? $"\u2068{text}\u2069" : text;

    private static string E(string text) => WebUtility.HtmlEncode(text);
    private static string T(string key) => E(L.Get("Battery:" + key));
    private static string F(string key, params object?[] values) => E(L.Format("Battery:" + key, values));
    private static string N(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    private static string Wh(int milliwattHours) => F("UnitWh", milliwattHours / 1000.0);
    internal static string Hours(double hours) => L.Format("Battery:UnitHours", (int)hours, (int)(hours * 60) % 60);
    private static string Date(DateTime date) => E(date.ToString("d", L.Culture));
    private static string Period(BatteryPeriod period) =>
        period.Start.Date == period.End.Date ? Date(period.End) : $"<span>{Date(period.Start)}</span> – <span>{Date(period.End)}</span>";
    private static string ShortDate(DateTime date) => E(date.ToString(L.Culture.DateTimeFormat.MonthDayPattern.StartsWith('d') ? "d/M" : "M/d", CultureInfo.InvariantCulture));

    internal static string BuildHtml(BatteryReport report, IReadOnlyList<BatteryFinding> findings)
    {
        var unknown = L.Get("Battery:Unknown");
        var html = new StringBuilder();
        html.Append($$"""
            <!DOCTYPE html><html lang="{{L.Culture.Name}}" dir="{{(L.IsRightToLeft ? "rtl" : "ltr")}}"><head><meta charset="utf-8"><title>{{T("ReportTitle")}}</title><style>
            @page { size: A4; margin: 14mm 15mm; }
            * { box-sizing: border-box; -webkit-print-color-adjust: exact; print-color-adjust: exact; }
            body { font: 10.5pt/1.45 "Segoe UI Variable Text", "Segoe UI", "Microsoft YaHei UI", "Yu Gothic UI", "Malgun Gothic", sans-serif; color: #191919; margin: 0 auto; max-width: 180mm; }
            header { display: flex; justify-content: space-between; align-items: flex-end; border-bottom: 1px solid #ddd; padding-bottom: 10px; margin-bottom: 16px; }
            h1 { font-size: 21pt; font-weight: 600; margin: 0; line-height: 1.2; } h2 { font-size: 13pt; font-weight: 600; margin: 22px 0 2px; break-after: avoid; }
            .muted, .note { color: #666; } .note { margin: 0 0 8px; font-size: 9.5pt; break-after: avoid; }
            .hero { display: flex; gap: 22px; align-items: center; margin-bottom: 14px; } .hero b { font-size: 40pt; font-weight: 600; line-height: 1; white-space: nowrap; }
            .hero .bar { flex: 1; } .track { height: 12px; border-radius: 4px; background: #e9edf2; overflow: hidden; } .track i { display: block; height: 100%; background: #257de0; border-radius: 4px; }
            .tiles { display: grid; grid-template-columns: repeat(4, 1fr); gap: 10px; } .tile { background: #f6f7f9; border-radius: 6px; padding: 10px 12px; } .tile b { display: block; font-size: 15pt; font-weight: 600; } .tile span { font-size: 9pt; color: #666; }
            .finding { display: flex; gap: 11px; padding: 9px 0; border-top: 1px solid #eee; break-inside: avoid; } .finding p { margin: 1px 0 0; color: #444; }
            .mark { flex: none; width: 20px; height: 20px; border-radius: 50%; color: #fff; text-align: center; font: 700 12px/20px "Segoe UI"; margin-top: 1px; }
            .Good { background: #0f7b0f; } .Info { background: #005fb8; } .Warning { background: #9d5d00; } .Critical { background: #c42b1c; }
            figure { margin: 0; break-inside: avoid; } svg { width: 100%; height: auto; display: block; direction: ltr; } svg text { font: 10px "Segoe UI", sans-serif; fill: #666; } svg .value { fill: #191919; font-weight: 600; }
            table { width: 100%; border-collapse: collapse; font-size: 9.5pt; } th { text-align: start; font-weight: 600; border-bottom: 1px solid #bbb; padding: 5px 6px; vertical-align: bottom; } td { border-bottom: 1px solid #eee; padding: 5px 6px; font-variant-numeric: tabular-nums; } tr { break-inside: avoid; } thead { display: table-header-group; }
            td, td span { white-space: nowrap; } td:first-child { white-space: normal; } .tile b.text { font-size: 11pt; line-height: 1.9; }
            section { break-inside: avoid; } footer { margin-top: 18px; color: #666; font-size: 8.5pt; }
            </style></head><body>
            <header><div><h1>{{T("ReportTitle")}}</h1><div class="muted">{{E(report.Model)}}</div></div><div class="muted">{{E(report.Created.ToString("g", L.Culture))}}</div></header>
            <div class="hero"><b>{{F("UnitPercent", report.Health)}}</b><div class="bar"><div><strong>{{T("Health")}}</strong></div><div class="track"><i style="width:{{N(Math.Min(100, report.Health))}}%"></i></div>
            <div class="muted">{{F("CapacityOf", report.FullCapacity / 1000.0, report.DesignCapacity / 1000.0)}}</div></div></div>
            <div class="tiles">
            """);
        Tile("Runtime", report.RuntimeHours is { } runtime ? Hours(runtime) : unknown);
        Tile("RuntimeNew", report.RuntimeHoursWhenNew is { } whenNew ? Hours(whenNew) : unknown);
        Tile("Consumption", report.ActiveWatts is { } watts ? L.Format("Battery:UnitWatts", watts) : unknown);
        Tile("Cycles", report.Cycles?.ToString(L.Culture) ?? unknown);
        Tile("StandbyLoss", report.StandbyPercentPerHour is { } standby ? L.Format("Battery:UnitPercentHour", standby) : unknown);
        Tile("NearlyFull", report.TimeNearlyFull is { } full ? L.Format("Battery:UnitPercent", full) : unknown);
        Tile("DeepDischarges", report.Samples.Count > 0 ? report.DeepDischarges.ToString(L.Culture) : unknown);
        Tile("Projection", report.ReachesEightyPercent is { } date ? date.ToString("Y", L.Culture) : L.Get(report.Health <= 80 ? "Battery:ProjectionReached" : "Battery:ProjectionUnknown"));
        html.Append($"</div><h2>{T("FindingsTitle")}</h2>");
        foreach (var finding in findings)
            html.Append($"""<div class="finding"><div class="mark {finding.Level}">{(finding.Level switch { BatteryFindingLevel.Good => "✓", BatteryFindingLevel.Info => "i", _ => "!" })}</div><div><strong>{E(finding.Title)}</strong><p>{E(finding.Text)}</p></div></div>""");

        if (report.History.Count > 1)
            html.Append($"""<section><h2>{T("ChartHealth")}</h2><p class="note">{T("ChartHealthNote")}</p><figure>{HealthChart(report.History)}</figure></section>""");
        var columns = Group(report.History);
        if (columns.Count(period => period.RuntimeHours is not null) > 1)
            html.Append($"""<section><h2>{T("ChartRuntime")}</h2><p class="note">{T("ChartRuntimeNote")}</p><figure>{RuntimeChart(columns)}</figure></section>""");
        if (report.Samples.Count > 1)
            html.Append($"""<section><h2>{T("ChartLevel")}</h2><p class="note">{T("ChartLevelNote")}</p><figure>{LevelChart(report.Samples)}</figure></section>""");

        html.Append($"<h2>{T("BatteryDetails")}</h2><table><thead><tr><th>{T("ColumnBattery")}</th><th>{T("ColumnChemistry")}</th><th>{T("ColumnDesign")}</th><th>{T("ColumnFull")}</th><th>{T("Health")}</th><th>{T("Cycles")}</th></tr></thead><tbody>");
        foreach (var pack in report.Packs)
            html.Append($"<tr><td>{E($"{pack.Manufacturer} {pack.Name}".Trim())}</td><td>{E(pack.Chemistry)}</td><td>{Wh(pack.DesignCapacity)}</td><td>{Wh(pack.FullCapacity)}</td><td>{F("UnitPercent", pack.Health)}</td><td>{E(pack.Cycles?.ToString(L.Culture) ?? unknown)}</td></tr>");
        html.Append("</tbody></table>");
        if (columns.Count > 0)
        {
            html.Append($"<h2>{T("HistoryDetails")}</h2><table><thead><tr><th>{T("ColumnPeriod")}</th><th>{T("ColumnFull")}</th><th>{T("Health")}</th><th>{T("ColumnOnBattery")}</th><th>{T("ColumnPluggedIn")}</th><th>{T("Consumption")}</th><th>{T("Runtime")}</th></tr></thead><tbody>");
            foreach (var period in columns.Reverse())
                html.Append($"<tr><td>{Period(period)}</td><td>{Wh(period.FullCapacity)}</td><td>{F("UnitPercent", period.Health)}</td><td>{E(Hours(period.ActiveOnBattery.TotalHours))}</td><td>{E(Hours(period.PluggedIn.TotalHours))}</td><td>{(period.RuntimeHours is null ? "–" : F("UnitWatts", period.ActiveEnergy / 1000.0 / period.ActiveOnBattery.TotalHours))}</td><td>{(period.RuntimeHours is { } hours ? E(Hours(hours)) : "–")}</td></tr>");
            html.Append("</tbody></table>");
        }
        return html.Append($"<footer>{T("ReportFooter")}</footer></body></html>").ToString();

        void Tile(string label, string value) => html.Append($"""<div class="tile"><b{(char.IsAsciiDigit(value[0]) ? "" : " class=\"text\"")}>{E(value)}</b><span>{T(label)}</span></div>""");
    }

    /// <summary>Years of weekly rows become months, so the charts and the table stay readable.</summary>
    internal static IReadOnlyList<BatteryPeriod> Group(IReadOnlyList<BatteryPeriod> history)
    {
        if (history.Count <= MaxColumns) return history;
        return history.GroupBy(period => (period.End.Year, period.End.Month)).Select(month => new BatteryPeriod(
                month.First().Start, month.Last().End, month.Last().DesignCapacity, month.Last().FullCapacity, month.Last().Cycles,
                Sum(month, period => period.ActiveOnBattery), Sum(month, period => period.StandbyOnBattery), Sum(month, period => period.PluggedIn),
                month.Sum(period => period.ActiveEnergy), month.Sum(period => period.StandbyEnergy)))
            .TakeLast(MaxColumns).ToList();

        static TimeSpan Sum(IEnumerable<BatteryPeriod> periods, Func<BatteryPeriod, TimeSpan> select) =>
            TimeSpan.FromTicks(periods.Sum(period => select(period).Ticks));
    }

    private static double PlotWidth => ChartWidth - PlotLeft - PlotRight;
    private static double PlotHeight => ChartHeight - PlotTop - PlotBottom;

    private static StringBuilder Frame(double low, double high, double step, Func<double, string> label)
    {
        var svg = new StringBuilder($"""<svg viewBox="0 0 {ChartWidth} {ChartHeight}" role="img">""");
        for (var tick = low; tick <= high + step / 100; tick += step)
        {
            var y = N(Y(tick, low, high));
            svg.Append($"""<line x1="{PlotLeft}" x2="{ChartWidth - PlotRight}" y1="{y}" y2="{y}" stroke="#e6e6e6"/><text x="{PlotLeft - 6}" y="{y}" dy="3.5" text-anchor="end">{E(Isolate(label(tick)))}</text>""");
        }
        return svg;
    }

    private static double Y(double value, double low, double high) => PlotTop + PlotHeight * (1 - (value - low) / (high - low));

    private static string PercentLabel(double value) => L.Format("Battery:UnitPercentAxis", value);

    private static string HealthChart(IReadOnlyList<BatteryPeriod> history)
    {
        // A line may start above zero; the axis always reaches the 80% mark so the distance to it is visible.
        var low = Math.Min(70, Math.Floor(history.Min(period => period.Health) / 10) * 10);
        var high = Math.Max(100, Math.Ceiling(history.Max(period => period.Health) / 10) * 10);
        var svg = Frame(low, high, high - low > 50 ? 20 : 10, PercentLabel);
        var (first, last) = (history[0].End, history[^1].End);
        var span = Math.Max(1, (last - first).TotalHours);
        double X(DateTime date) => PlotLeft + PlotWidth * (date - first).TotalHours / span;
        Reference(svg, Y(80, low, high), L.Format("Battery:ChartWornLine", 80));
        svg.Append($"""<polyline fill="none" stroke="#257de0" stroke-width="2" stroke-linejoin="round" stroke-linecap="round" points="{string.Join(' ', history.Select(period => $"{N(X(period.End))},{N(Y(period.Health, low, high))}"))}"/>""");
        var end = Y(history[^1].Health, low, high);
        svg.Append($"""<circle cx="{N(X(last))}" cy="{N(end)}" r="5" fill="#257de0" stroke="#fff" stroke-width="2"/><text class="value" x="{N(X(last) + 9)}" y="{N(end)}" dy="3.5">{F("UnitPercent", history[^1].Health)}</text>""");
        TimeAxis(svg, first, last);
        return svg.Append("</svg>").ToString();
    }

    private static string RuntimeChart(IReadOnlyList<BatteryPeriod> periods)
    {
        var top = periods.Max(period => period.RuntimeHours ?? 0);
        var step = top > 16 ? 5 : top > 6 ? 2 : 1;
        var high = Math.Max(step, Math.Ceiling(top / step) * step);
        var svg = Frame(0, high, step, value => L.Format("Battery:UnitHoursAxis", value));
        var slot = PlotWidth / periods.Count;
        var width = Math.Min(24, slot - 4);
        for (var index = 0; index < periods.Count; index++)
        {
            var center = PlotLeft + slot * (index + 0.5);
            svg.Append($"""<text x="{N(center)}" y="{ChartHeight - 8}" text-anchor="middle">{ShortDate(periods[index].End)}</text>""");
            if (periods[index].RuntimeHours is not { } hours) continue;
            var (y, left, right, floor) = (Y(hours, 0, high), center - width / 2, center + width / 2, Y(0, 0, high));
            svg.Append($"""<path fill="#257de0" d="M{N(left)} {N(floor)}V{N(y + 4)}q0-4 4-4H{N(right - 4)}q4 0 4 4V{N(floor)}Z"/>""");
            svg.Append($"""<text class="value" x="{N(center)}" y="{N(y - 4)}" text-anchor="middle">{E(hours.ToString("0.0", L.Culture))}</text>""");
        }
        return svg.Append("</svg>").ToString();
    }

    private static string LevelChart(IReadOnlyList<BatterySample> samples)
    {
        var svg = Frame(0, 100, 25, PercentLabel);
        var (first, last) = (samples[0].Start, samples[^1].End);
        var span = Math.Max(1, (last - first).TotalHours);
        double X(DateTime date) => PlotLeft + PlotWidth * (date - first).TotalHours / span;
        var points = string.Join('L', samples.Select(sample => $"{N(X(sample.Start))} {N(Y(sample.Level, 0, 100))}")
            .Append($"{N(X(last))} {N(Y(samples[^1].EndLevel, 0, 100))}"));
        var floor = N(Y(0, 0, 100));
        Reference(svg, Y(80, 0, 100), PercentLabel(80));
        Reference(svg, Y(30, 0, 100), PercentLabel(30));
        svg.Append($"""<path fill="#257de0" fill-opacity=".1" d="M{N(X(first))} {floor}L{points}L{N(X(last))} {floor}Z"/><path fill="none" stroke="#257de0" stroke-width="2" stroke-linejoin="round" d="M{points}"/>""");
        TimeAxis(svg, first, last);
        return svg.Append("</svg>").ToString();
    }

    private static void Reference(StringBuilder svg, double y, string label) =>
        svg.Append($"""<line x1="{PlotLeft}" x2="{ChartWidth - PlotRight}" y1="{N(y)}" y2="{N(y)}" stroke="#666" stroke-width="1.5" stroke-dasharray="6 4"/><text x="{ChartWidth - PlotRight + 6}" y="{N(y)}" dy="3.5">{E(Isolate(label))}</text>""");

    private static void TimeAxis(StringBuilder svg, DateTime first, DateTime last)
    {
        const int ticks = 5;
        for (var tick = 0; tick < ticks; tick++)
        {
            var date = first + (last - first) * tick / (ticks - 1);
            var text = (last - first).TotalDays > 300 ? E(date.ToString("MM/yyyy", CultureInfo.InvariantCulture)) : ShortDate(date);
            svg.Append($"""<text x="{N(PlotLeft + PlotWidth * tick / (ticks - 1))}" y="{ChartHeight - 8}" text-anchor="middle">{text}</text>""");
        }
    }
}
