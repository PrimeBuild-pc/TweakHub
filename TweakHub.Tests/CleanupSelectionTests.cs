using System.IO;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class CleanupSelectionTests
{
    private static CleanupItem Item(string id, CleanupGroup group = CleanupGroup.Safe, bool preselected = true) =>
        new(id, group, id, "")
        {
            Preselected = preselected,
            Clean = _ => Task.FromResult(new CleanupResult(CleanupActionStatus.Completed, new()))
        };

    [Test]
    public void SavedChoiceReplacesTheDefaultAfterAReload()
    {
        var folder = Directory.CreateTempSubdirectory("TweakHub-selection-tests-");
        try
        {
            var path = Path.Combine(folder.FullName, "selection.json");
            CleanupSelection.Save(path, new Dictionary<string, bool> { ["UserTemp"] = false, ["ShaderCache"] = true });
            var saved = CleanupSelection.Load(path);

            Assert.Multiple(() =>
            {
                Assert.That(CleanupSelection.Initial(Item("UserTemp"), saved), Is.False);
                Assert.That(CleanupSelection.Initial(Item("ShaderCache", CleanupGroup.Games, false), saved), Is.True);
                Assert.That(CleanupSelection.Initial(Item("WindowsTemp"), saved), Is.True);
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    [Test]
    public void AnOldChoiceNeverTicksPersonalFilesWarningsOrRowsWithNothingToClean()
    {
        var saved = new Dictionary<string, bool> { ["RecycleBin"] = true, ["Browser"] = true, ["Empty"] = true };

        Assert.Multiple(() =>
        {
            Assert.That(CleanupSelection.Initial(Item("RecycleBin", CleanupGroup.Review, false), saved), Is.False);
            Assert.That(CleanupSelection.Initial(Item("Browser", CleanupGroup.Browsers, false) with { Note = "running" }, saved), Is.False);
            Assert.That(CleanupSelection.Initial(Item("Empty") with { Clean = null }, saved), Is.False);
            Assert.That(CleanupSelection.Remembers(Item("Duplicates") with { PickEntries = true }), Is.False);
        });
    }
}
