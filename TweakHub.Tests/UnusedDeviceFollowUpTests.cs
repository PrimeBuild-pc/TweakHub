using System.IO;
using Microsoft.Win32;
using NUnit.Framework;
using TweakHub.Services;

namespace TweakHub.Tests;

public class UnusedDeviceFollowUpTests
{
    private static PnpDeviceInfo D(string id, string name, string cls, string service = "") =>
        new(id, name, cls, "OK", true, 0, "", service, "") { Rule = DeviceService.MatchRule(id, name, service) };

    [Test]
    public void PrintersCamerasAndCardReadersAreReviewOnly()
    {
        var devices = new List<PnpDeviceInfo>
        {
            D(@"SWD\PRINTENUM\{1}", "Microsoft Print to PDF", "PrintQueue"),
            D(@"USB\VID_046D&PID_0893&MI_00\1", "Logitech StreamCam", "Image", "usbvideo"),
            D(@"USB\VID_1234&PID_0001\1", "Integrated Camera", "Camera", "usbvideo"),
            D(@"PCI\VEN_1217&DEV_8621\1", "O2Micro SD host", "SDHost", "sdbus"),
            D(@"USB\VID_05E3&PID_0751\1", "Genesys USB2.0 Card Reader", "USB", "GeneStor"),
            D(@"PCI\VEN_10EC&DEV_525A\1", "Realtek PCIE CardReader", "SCSIAdapter", "RtsPer"),
        };
        var plan = UnusedDevicePlanner.Plan(devices, new(false, false, new HashSet<string>(), true), DevicePreset.Gaming, null, new(null, null, true));

        Assert.That(plan.Select(item => item.Device.Id), Is.EquivalentTo(devices.Select(device => device.Id)));
        Assert.That(plan.Select(item => item.Decision), Is.All.EqualTo(PlanDecision.Review));
        Assert.That(plan.Select(item => item.CautionKey), Has.None.Null);
        Assert.That(plan.Select(item => DeviceService.TickedByDefault(item.ReasonKey)), Is.All.False);
    }

    [Test]
    public void ScannersAndSmartCardReadersAreNotListed()
    {
        var context = new DeviceService.UsageContext(false, false, new HashSet<string>(), true);
        Assert.That(DeviceService.UnusedReason(D(@"USB\VID_04A9&PID_0001\1", "Flatbed scanner", "Image", "usbscan"), context), Is.Null);
        Assert.That(DeviceService.UnusedReason(D(@"USB\VID_058F&PID_9540\1", "USB Smart Card Reader", "USB"), context), Is.Null);
    }

    [Test]
    public void OnlyOneProcessAtATimeHoldsTheOperationLock()
    {
        var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid().ToString("N"), "device-operation.lock");
        using (var held = DeviceService.TryLock(path))
        {
            Assert.That(held, Is.Not.Null);
            Assert.That(DeviceService.TryLock(path), Is.Null);
        }
        using var again = DeviceService.TryLock(path);
        Assert.That(again, Is.Not.Null);
    }

    [Test]
    public void EnhancementsAreTurnedOffAndOnlyTweakHubsChangeIsUndone()
    {
        const string value = "{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5";
        var root = @"Software\TweakHubTests\" + Guid.NewGuid().ToString("N");
        var journal = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid().ToString("N") + ".json");
        var absent = Guid.NewGuid();
        var alreadyOff = Guid.NewGuid();
        var capture = Guid.NewGuid();
        string Id(Guid guid, int flow = 0) => $"{{0.0.{flow}.00000000}}.{guid:B}";
        try
        {
            using var audio = Registry.CurrentUser.CreateSubKey(root);
            RegistryKey Effects(string flow, Guid guid) => audio.CreateSubKey($@"{flow}\{guid:B}\FxProperties");
            using var render = Effects("Render", absent);
            using var off = Effects("Render", alreadyOff);
            using var mic = Effects("Capture", capture);
            off.SetValue(value, 1, RegistryValueKind.DWord);
            mic.SetValue(value, 0, RegistryValueKind.DWord);
            var enhancements = new AudioEnhancements(Registry.CurrentUser, root, () => journal);

            Assert.That(enhancements.TurnOff(Id(absent)), Is.EqualTo(EnhancementResult.Off));
            Assert.That(enhancements.TurnOff(Id(alreadyOff)), Is.EqualTo(EnhancementResult.Off));
            Assert.That(enhancements.TurnOff(Id(capture, 1)), Is.EqualTo(EnhancementResult.Off));
            Assert.That(enhancements.TurnOff(Id(Guid.NewGuid())), Is.EqualTo(EnhancementResult.Unavailable));
            // A second run must not replace the saved original with TweakHub's own value.
            enhancements.TurnOff(Id(absent));

            Assert.That(enhancements.Restore(), Is.True);
            Assert.That(render.GetValue(value), Is.Null);
            Assert.That(off.GetValue(value), Is.EqualTo(1));
            Assert.That(mic.GetValue(value), Is.EqualTo(0));
            Assert.That(enhancements.HasSaved, Is.False);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, false);
        }
    }
}
