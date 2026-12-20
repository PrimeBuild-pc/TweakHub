using System.IO;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class WingetCatalogTests
{
    [Test]
    public void SearchResultUsesTheIdentifierColumnAndRejectsTruncation()
    {
        var output = string.Join('\n',
            $"{"Name",-11}{"Id",-15}Version",
            new string('-', 34),
            $"{"Example",-11}{"Company.App",-15}1.0",
            $"{"你好"}{new string(' ', 7)}{"Company.Cjk",-15}1.0",
            $"{"Duplicate",-11}{"company.app",-15}1.0",
            $"{"Truncated",-11}{"Company.Trun…",-15}1.0",
            $"{"Truncated",-11}{"Company.Tru...",-15}1.0",
            "<additional entries truncated due to result limit>");
        var results = WingetCatalog.ParseSearch(0, output);
        Assert.That(results.Select(result => (result.Name, result.Id, result.Source)), Is.EqualTo(new[]
        {
            ("Example", "Company.App", "winget"),
            ("你好", "Company.Cjk", "winget")
        }));
    }

    [Test]
    public void NoPackageExitCodeIsDistinctFromUnavailableOrUnreadableOutput()
    {
        Assert.That(WingetCatalog.ParseSearch(unchecked((int)0x8A150014), ""), Is.Empty);
        Assert.Throws<InvalidOperationException>(() => WingetCatalog.ParseSearch(1, ""));
        Assert.Throws<InvalidDataException>(() => WingetCatalog.ParseSearch(0, "WinGet data unavailable"));
    }
}
