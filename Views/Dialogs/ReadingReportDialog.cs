using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub.Views.Dialogs;

internal static class ReadingReportDialog
{
    public static async Task ExportAsync(Button button, string source, object? reading)
    {
        var owner = Window.GetWindow(button);
        var title = L.Get("UI:HardwareReportTitle");
        var caption = button.Content;
        button.IsEnabled = false;
        button.SetCurrentValue(ContentControl.ContentProperty, L.Get("UI:ReadingReportSaving"));
        try
        {
            var (path, hasHardware) = await HardwareReportService.ExportReadingAsync(source, reading);
            var message = L.Format("UI:ReadingReportShare", path);
            if (!hasHardware) message += "\n\n" + L.Get("UI:ReadingReportPartial");
            var choice = await AppDialog.ConfirmWithAlternativeAsync(owner, title, message,
                L.Get("UI:HardwareReportOpenIssue"), L.Get("UI:DiscordServer"));
            if (choice is not { } discord) return;

            var url = discord ? "https://discord.gg/FCKQz3yXA4" : "https://github.com/PrimeBuild-pc/TweakHub/issues/new?template=bug_report.yml";
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                await AppDialog.ShowErrorAsync(owner, title, L.Get("UI:ReadingReportOpenFailed"));
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Reading report export failed: {0}", ex.GetType().Name);
            await AppDialog.ShowErrorAsync(owner, title, L.Get("UI:ReadingReportFailed"));
        }
        finally
        {
            button.SetCurrentValue(ContentControl.ContentProperty, caption);
            button.IsEnabled = true;
        }
    }
}
