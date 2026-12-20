using System.IO;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class WindowsAppsServiceTests
{
    [Test]
    public void BatchRemovalRequiresKnownFamilyUnprotectedPackageAndExactWindowsAppsDirectory()
    {
        const string family = "Microsoft.BingNews_8wekyb3d8bbwe";
        const string fullName = "Microsoft.BingNews_4.0.0.0_x64__8wekyb3d8bbwe";
        var location = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps", fullName);
        var app = new WindowsAppPackage("Microsoft.BingNews", "4.0.0.0", family, fullName, location, Protected: false);

        Assert.Multiple(() =>
        {
            Assert.That(app.CanRemove, Is.True);
            Assert.That(app.ManifestPath, Is.EqualTo(Path.Combine(location, "AppxManifest.xml")));
            Assert.That((app with { Family = "Microsoft.BingNews_anotherpublisher" }).CanRemove, Is.False);
            Assert.That((app with { Protected = true }).CanRemove, Is.False);
            Assert.That((app with { Location = Path.Combine(location, "another") }).CanRemove, Is.False);
            Assert.That((app with { FullName = @"..\another" }).ManifestPath, Is.Null);
        });
    }
}
