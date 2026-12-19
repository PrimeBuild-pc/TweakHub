using TweakHub.Localization;
using TweakHub.Services;

namespace TweakHub;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is [PlaybookPreviewCli.Argument, ..])
        {
            L.Initialize("en");
            return PlaybookPreviewCli.RunAsync(args[1..], Console.Out, Console.Error).GetAwaiter().GetResult();
        }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
