using System.IO;
using System.Windows;
using System.Windows.Controls;
using NUnit.Framework;
using TweakHub.Services;
using TweakHub.Views;
using TweakHub.Views.Controls;

namespace TweakHub.Tests;

public class NvidiaViewTests
{
    [TestCase(1200, 3)]
    [TestCase(700, 2)]
    [TestCase(400, 1)]
    public void CardsShareARowAndOpenDetailsGoUnderIt(double width, int columns)
    {
        var panel = new CardRowsPanel();
        for (var i = 0; i < 15; i++)
        {
            panel.Children.Add(new Border { Height = 50 });
            panel.Children.Add(new Border { Height = 80, Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed });
        }
        panel.Measure(new Size(width, double.PositiveInfinity));
        panel.Arrange(new Rect(panel.DesiredSize));

        Rect Slot(int child) => System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot((FrameworkElement)panel.Children[child]);
        Assert.Multiple(() =>
        {
            Assert.That(panel.DesiredSize.Height, Is.EqualTo(Math.Ceiling(15.0 / columns) * 50 + 80));
            Assert.That(Slot(0).Width, Is.EqualTo(width / columns).Within(0.01));
            Assert.That(Slot(1), Is.EqualTo(new Rect(0, 50, width, 80)), "Full width under the first row, which keeps its height");
            Assert.That(Slot(columns * 2).Top, Is.EqualTo(130), "The next row starts under the details");
        });
    }

    [Test]
    public void TheInspectorButtonNamesTheCatalogueEntry()
    {
        ShortcutService.Instance.Initialize();
        Assert.That(ShortcutService.Instance.ExternalTools.Single(tool => tool.Name == NvidiaSettingsView.InspectorName).WingetId,
            Is.EqualTo("Orbmu2k.nvidiaProfileInspector"));
    }
}
