using System.Windows;
using System.Windows.Controls;
using NUnit.Framework;
using TweakHub.Services;
using TweakHub.Views;

namespace TweakHub.Tests;

[Apartment(ApartmentState.STA)]
public class NvidiaDisplayPanelTests
{
    [OneTimeSetUp]
    public void LoadStyles()
    {
        if (Application.Current is not null) return;
        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    /// <summary>Builds the screen card without a window, so the panel never reads this computer.</summary>
    [Test]
    public void AScreenCardLoads()
    {
        var mode = new ScreenMode("id", @"\\.\DISPLAY1", true, 2560, 1440, 60, 144);
        var color = OutputColor.RgbWith(OutputColor.Limited, OutputColor.Bpc8);
        var state = new ScreenState(mode, color, [color, color with { Range = OutputColor.Full }], new(null, 0, 0, color with { Range = OutputColor.Full }));
        var panel = new NvidiaDisplayPanel();
        var list = (ItemsControl)panel.FindName("ScreenList");
        list.ItemsSource = new[] { new NvidiaDisplayPanel.Row(state, 1) };

        panel.Measure(new Size(900, 2000));
        panel.Arrange(new Rect(0, 0, 900, 2000));

        Assert.That(list.ActualHeight, Is.GreaterThan(100));
    }
}
