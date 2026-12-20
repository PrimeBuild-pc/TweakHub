using System.IO;
using System.Text.Json;

namespace TweakHub.Services;

internal sealed record FrameRun(int Frames, double Seconds, double Fps, double Median, double P95, double P99);
internal sealed record FrameCapture(string Name, string Process, string Driver, FrameRun[] Runs);
internal sealed record FrameComparison(string Fingerprint, string Scene, string Settings, string Resolution,
    FrameCapture[] Before, FrameCapture[] After);

internal static class FrameCaptureService
{
    internal static FrameCapture Read(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 96 * 1024 * 1024) throw new InvalidDataException();
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Runs", out var runs)
            || runs.ValueKind != JsonValueKind.Array || runs.GetArrayLength() is 0 or > 100)
            throw new InvalidDataException();

        var results = new List<FrameRun>();
        foreach (var run in runs.EnumerateArray())
        {
            if (run.ValueKind != JsonValueKind.Object || !run.TryGetProperty("CaptureData", out var capture)
                || capture.ValueKind != JsonValueKind.Object || !capture.TryGetProperty("MsBetweenPresents", out var times)
                || times.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException();

            var samples = times.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out var n) && double.IsFinite(n) && n > 0)
                .Select(e => e.GetDouble()).Order().ToArray();
            if (samples.Length < 100) throw new InvalidDataException();
            var total = samples.Sum();
            if (!double.IsFinite(total) || total < 1000) throw new InvalidDataException();
            results.Add(new(samples.Length, total / 1000, 1000 * samples.Length / total,
                Percentile(samples, .50), Percentile(samples, .95), Percentile(samples, .99)));
        }

        root.TryGetProperty("Info", out var info);
        return new(Path.GetFileName(path), GetString(info, "ProcessName"), GetString(info, "GPUDriverVersion"), results.ToArray());
    }

    private static double Percentile(double[] sorted, double p) => sorted[(int)Math.Ceiling(p * sorted.Length) - 1];

    private static string GetString(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty : string.Empty;
}
