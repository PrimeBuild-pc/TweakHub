using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using NUnit.Framework;
using TweakHub.Models;
using TweakHub.Services;
using TweakHub.Views;
using TweakHub.Views.Controls;
using TweakHub.Views.Dialogs;

namespace TweakHub.Tests;

/// <summary>A confirmation is skipped only when Undo puts back exactly what was there (docs/less-friction.md).</summary>
[Apartment(ApartmentState.STA)]
public class UndoTests
{
    [OneTimeSetUp]
    public void LoadStyles()
    {
        if (Application.Current is not null) return;
        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    [Test]
    public void UndoRunsOnceAndTheBarGoesAway()
    {
        var bar = new UndoBar();
        var button = (Button)bar.FindName("UndoButton");
        var runs = 0;
        Assert.That(bar.Visibility, Is.EqualTo(Visibility.Collapsed));
        bar.Show("done", () => { runs++; return Task.CompletedTask; });
        Assert.That((bar.Visibility, button.Visibility), Is.EqualTo((Visibility.Visible, Visibility.Visible)));
        Click(button);
        Click(button);
        Assert.That((runs, bar.Visibility), Is.EqualTo((1, Visibility.Collapsed)));

        bar.Show("restored", undo: null);
        Assert.That(button.Visibility, Is.EqualTo(Visibility.Collapsed));
        bar.Show("done", () => { runs++; return Task.CompletedTask; });
        bar.Hide();
        Click(button);
        Assert.That(runs, Is.EqualTo(1), "a new action withdraws the old offer");
    }

    [TestCase(2, 4, false, true, null)] // first change: the saved original
    [TestCase(3, 4, true, true, 3)] // changed again: the mode before
    [TestCase(4, null, true, true, 4)] // restoring is undone too
    [TestCase(2, 4, true, false, 2)] // somebody set it back to automatic: the original may differ
    public void ServiceUndoIsExactOrTheQuestionStays(int start, int? change, bool managed, bool exact, int? mode)
    {
        var now = new OptionalService("RetailDemo", start, 0, "Stopped", true);
        var undo = OptionalServicesService.UndoOf(now, change, managed, canChange: true);
        Assert.That(undo.Exact, Is.EqualTo(exact));
        if (exact) Assert.That(undo.Mode, Is.EqualTo(mode));
        if (managed) Assert.That(OptionalServicesService.UndoOf(now, change, managed, canChange: false).Exact, Is.False);
    }

    [TestCase(true, false, 1, 0, true)]
    [TestCase(true, false, 3, 0, false)] // moderate risk
    [TestCase(true, true, 1, 0, false)] // an older backup would restore something else
    [TestCase(true, false, 1, 1, false)] // installs an extension
    [TestCase(false, false, 1, 0, false)]
    [TestCase(null, true, 1, 0, false)]
    public void BrowserSettingsAskUnlessUndoIsExact(bool? on, bool managed, int risk, int installs, bool expected)
    {
        var row = new BrowserSettingRow(new BrowserSetting { Id = "test", Risk = risk }, BrowserSettingState.NotApplied, managed, false, [], [], false);
        Assert.That(BrowserHardeningView.CanUndoExactly(on, [row], installs), Is.EqualTo(expected));
    }

    [Test]
    public void PlaybookReviewOffersARestorePointOnlyForSeveralSteps()
    {
        var dialog = new PlaybookReviewDialog(new Playbook { Name = "test" });
        try
        {
            var option = (CheckBox)dialog.FindName("RestorePoint");
            Assert.That(option.IsChecked, Is.True);
            Assert.That(dialog.CreateRestorePoint, Is.False, "hidden until several steps are selected");
            option.Visibility = Visibility.Visible;
            Assert.That(dialog.CreateRestorePoint, Is.True);
            option.IsChecked = false;
            Assert.That(dialog.CreateRestorePoint, Is.False);
        }
        finally { dialog.Close(); }
    }
}
