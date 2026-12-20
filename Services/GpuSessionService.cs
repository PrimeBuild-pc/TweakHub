using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace TweakHub.Services;

internal sealed record SessionGpu(string Id, string Name, string Provider)
{
    public override string ToString() => $"{Name} · {Provider}";
}

internal sealed record GpuSample(DateTimeOffset Time, int? Load, int? Temp, int? Clock, int? Gen, int? Width,
    int? MaxGen, int? MaxWidth, uint? Reasons);

internal static class GpuSessionService
{
    private static string? NvidiaSmi => new[]
    {
        Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe")
    }.FirstOrDefault(File.Exists);

    internal static async Task<SessionGpu[]> ListAsync(CancellationToken token)
    {
        var gpus = new List<SessionGpu>();
        if (NvidiaSmi is { } exe)
        {
            var output = await RunAsync(exe, ["--query-gpu=uuid,name", "--format=csv,noheader,nounits"], token);
            foreach (var line in (output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = line.Split(',', 2, StringSplitOptions.TrimEntries);
                if (fields.Length == 2 && fields[0].StartsWith("GPU-", StringComparison.Ordinal))
                    gpus.Add(new(fields[0], fields[1], "NVIDIA"));
            }
        }
        token.ThrowIfCancellationRequested();
        var links = await Task.Run(AdlxService.ReadLinks, token);
        if (links.Count > 0)
        {
            var devices = await DeviceService.Instance.GetDevicesAsync();
            var names = devices.GroupBy(d => d.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DisplayName, StringComparer.OrdinalIgnoreCase);
            gpus.AddRange(links.Keys.Select(id => new SessionGpu(id, names.GetValueOrDefault(id, id), "AMD ADLX")));
        }
        return gpus.ToArray();
    }

    internal static async Task SampleAsync(SessionGpu gpu, IProgress<GpuSample?> progress, CancellationToken token)
    {
        const string fields = "utilization.gpu,temperature.gpu,clocks.current.graphics,pcie.link.gen.current,pcie.link.width.current,pcie.link.gen.max,pcie.link.width.max";
        string? exe = NvidiaSmi;
        string? reasonsField = null;
        if (gpu.Provider == "NVIDIA" && exe is not null)
        {
            var help = await RunAsync(exe, ["--help-query-gpu"], token) ?? "";
            reasonsField = help.Contains("\"clocks_event_reasons.active\"", StringComparison.Ordinal)
                ? "clocks_event_reasons.active"
                : help.Contains("\"clocks_throttle_reasons.active\"", StringComparison.Ordinal) ? "clocks_throttle_reasons.active" : null;
        }
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        for (int i = 0; i < 15; i++)
        {
            token.ThrowIfCancellationRequested();
            GpuSample? sample = null;
            var time = DateTimeOffset.Now;
            if (gpu.Provider == "NVIDIA" && exe is not null)
            {
                var query = reasonsField is null ? fields : $"{fields},{reasonsField}";
                var output = await RunAsync(exe, ["-i", gpu.Id, $"--query-gpu={query}", "--format=csv,noheader,nounits"], token);
                if (output is not null) sample = ParseNvidiaSample(time, output);
            }
            else if (gpu.Provider == "AMD ADLX")
            {
                var links = await Task.Run(AdlxService.ReadLinks, token);
                if (links.TryGetValue(gpu.Id, out var link))
                    sample = new(time, null, null, null, link.Gen > 0 ? link.Gen : null, link.Width > 0 ? link.Width : null, null, null, null);
            }
            progress.Report(sample);
            if (i < 14) await timer.WaitForNextTickAsync(token);
        }
    }

    internal static GpuSample? ParseNvidiaSample(DateTimeOffset time, string output)
    {
        var fields = output.Trim().Split(',', StringSplitOptions.TrimEntries);
        if (fields.Length is not (7 or 8)) return null;
        var numbers = fields.Take(7).Select(field => int.TryParse(field, NumberStyles.Integer, CultureInfo.InvariantCulture,
            out var value) && value >= 0 ? (int?)value : null).ToArray();
        uint? flags = null;
        if (fields.Length == 8 && fields[7].StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(fields[7].AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
            flags = value;
        return new(time, numbers[0], numbers[1], numbers[2], numbers[3], numbers[4], numbers[5], numbers[6], flags);
    }

    private static async Task<string?> RunAsync(string executable, string[] arguments, CancellationToken token)
    {
        var options = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments) options.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = options };
        try { if (!process.Start()) return null; }
        catch (System.ComponentModel.Win32Exception) { return null; }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await errors;
            var text = await output;
            return process.ExitCode == 0 ? text : null;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            token.ThrowIfCancellationRequested();
            return null;
        }
    }
}
