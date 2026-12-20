using System.IO;
using System.Security;
using System.Text.Json;
using System.Text.Json.Serialization;
using TweakHub.Localization;

namespace TweakHub.Services;

internal static class PlaybookPreviewCli
{
    internal const string Argument = "--preview-playbook";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        if (args is not [var path] || string.IsNullOrWhiteSpace(path) || path.StartsWith("--", StringComparison.Ordinal))
        {
            await error.WriteLineAsync($"Usage: TweakHub {Argument} <playbook.tweakhub-playbook.json>");
            return 2;
        }

        try
        {
            var service = PlaybookService.Instance;
            var package = service.Inspect(path);
            var preview = await JsonStore.ReadWithoutQuarantineAsync(() =>
            {
                RegistryService.Instance.InitializeForPreview();
                return service.PreviewPackageAsync(package);
            });
            var report = new
            {
                SchemaVersion = 1,
                PlaybookId = package.Playbook.Id,
                PlaybookName = package.Playbook.Name,
                preview.CanRun,
                preview.AdministratorSteps,
                Steps = preview.Steps.Select(step => new
                {
                    step.Index,
                    Type = package.Playbook.Steps[step.Index].Type,
                    step.Summary,
                    step.State,
                    step.Values,
                    step.Detail
                }),
                preview.Errors
            };
            await output.WriteLineAsync(JsonSerializer.Serialize(report, JsonOptions));
            return preview.CanRun ? 0 : 3;
        }
        catch (InvalidDataException ex)
        {
            await error.WriteLineAsync(ex.Message);
            return 3;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException
            or NotSupportedException or InvalidOperationException or TypeInitializationException or System.ComponentModel.Win32Exception)
        {
            await error.WriteLineAsync(ex.Message);
            return 1;
        }
    }
}
