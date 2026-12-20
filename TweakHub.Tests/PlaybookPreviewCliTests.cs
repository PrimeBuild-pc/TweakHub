using System.IO;
using System.Text.Json;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class PlaybookPreviewCliTests
{
    [Test]
    public async Task PackagedScriptIsResolvedAndReportedWithoutRunningIt()
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, """
                {
                  "Version": 1,
                  "Playbook": {
                    "Id": "lab",
                    "Name": "Lab",
                    "Steps": [{ "Type": 2, "Name": "Lab script", "ReferenceId": "preview-lab-script" }]
                  },
                  "CustomScripts": [{
                    "Id": "preview-lab-script",
                    "Name": "Lab script",
                    "Content": "throw 'Preview must not execute this script'"
                  }]
                }
                """);
            using var output = new StringWriter();
            using var error = new StringWriter();

            var exitCode = await PlaybookPreviewCli.RunAsync([file], output, error);

            Assert.That(exitCode, Is.Zero, error.ToString());
            using var json = JsonDocument.Parse(output.ToString());
            var report = json.RootElement;
            var step = report.GetProperty("steps")[0];
            Assert.Multiple(() =>
            {
                Assert.That(report.GetProperty("schemaVersion").GetInt32(), Is.EqualTo(1));
                Assert.That(report.GetProperty("canRun").GetBoolean(), Is.True);
                Assert.That(step.GetProperty("index").GetInt32(), Is.Zero);
                Assert.That(step.GetProperty("type").GetString(), Is.EqualTo("script"));
                Assert.That(step.GetProperty("state").GetString(), Is.EqualTo("unknown"));
            });
        }
        finally { File.Delete(file); }
    }

    [Test]
    public async Task InvalidArgumentsAndInvalidPackageHaveDistinctExitCodes()
    {
        var file = Path.GetTempFileName();
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            await File.WriteAllTextAsync(file, "{");

            Assert.That(await PlaybookPreviewCli.RunAsync([], output, error), Is.EqualTo(2));
            Assert.That(await PlaybookPreviewCli.RunAsync([file], output, error), Is.EqualTo(3));
            Assert.That(output.ToString(), Is.Empty);
            Assert.That(error.ToString(), Does.Contain("Usage:"));
        }
        finally { File.Delete(file); }
    }
}
