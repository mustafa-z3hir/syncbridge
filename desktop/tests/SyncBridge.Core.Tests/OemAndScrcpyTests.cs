using SyncBridge.Core.Device;
using SyncBridge.Core.Scrcpy;

namespace SyncBridge.Core.Tests;

public class OemAndScrcpyTests
{
    private static DeviceProfile A15(int ramMb = 3_700) => new()
    {
        Serial = "R58X00TEST",
        Manufacturer = "samsung",
        Brand = "samsung",
        Model = "SM-A155F",
        Device = "a15",
        AndroidRelease = "14",
        SdkLevel = 34,
        OemUi = OemUi.OneUi,
        RamMb = ramMb,
    };

    [Theory]
    [InlineData("samsung", "ro.build.version.oneui", "60100", OemUi.OneUi, "6.1")]
    [InlineData("samsung", "ro.build.version.oneui", "70001", OemUi.OneUi, "7.0.1")]
    [InlineData("Xiaomi", "ro.mi.os.version.name", "OS2.0", OemUi.HyperOs, "OS2.0")]
    [InlineData("Xiaomi", "ro.miui.ui.version.name", "V14", OemUi.HyperOs, "MIUI V14")]
    [InlineData("OnePlus", "ro.build.version.oplusrom", "V15.0", OemUi.ColorOs, "V15.0")]
    [InlineData("Google", "ro.unrelated", "x", OemUi.Aosp, null)]
    public void Detects_oem_ui(string manufacturer, string key, string value, OemUi expected, string? version)
    {
        var props = new Dictionary<string, string> { ["ro.product.manufacturer"] = manufacturer, [key] = value };
        var (ui, v) = OemDetector.Detect(props);
        Assert.Equal(expected, ui);
        Assert.Equal(version, v);
    }

    [Fact]
    public void Virtual_display_command_for_low_ram_samsung()
    {
        var d = A15();
        var o = ScrcpyCommandBuilder.DefaultsFor(d, ScreenMode.VirtualDisplay, remoteLink: false) with { StartApp = "org.telegram.messenger" };
        var args = ScrcpyCommandBuilder.Build(d.Serial, o, OemDetector.QuirksFor(d.OemUi));

        Assert.Contains("--new-display=720x1280/240", args);
        Assert.Contains("--display-ime-policy=local", args);
        Assert.Contains("--start-app=org.telegram.messenger", args);
        Assert.Contains("--max-fps=30", args);
        Assert.Contains("--keep-active", args);
        Assert.DoesNotContain("--turn-screen-off", args);
        Assert.DoesNotContain("--stay-awake", args); // no effect over TCP/IP
    }

    [Fact]
    public void Mirror_command_with_screen_off_and_force_stop()
    {
        var d = A15(ramMb: 7_600);
        var o = ScrcpyCommandBuilder.DefaultsFor(d, ScreenMode.MirrorPhysical, remoteLink: true) with
        {
            TurnScreenOff = true,
            StartApp = "com.whatsapp",
            ForceStopAppBeforeStart = true,
        };
        var args = ScrcpyCommandBuilder.Build(d.Serial, o);

        Assert.Equal(["--serial", "R58X00TEST"], args.Take(2));
        Assert.Contains("--turn-screen-off", args);
        Assert.Contains("--start-app=+com.whatsapp", args);
        Assert.Contains("--video-bit-rate=3M", args); // remote link → conservative
        Assert.DoesNotContain(args, a => a.StartsWith("--new-display", StringComparison.Ordinal));
    }

    [Fact]
    public void New_display_without_size_uses_bare_flag()
    {
        var args = ScrcpyCommandBuilder.Build("x", new ScrcpyOptions { Mode = ScreenMode.VirtualDisplay, UhidInput = false });
        Assert.Contains("--new-display", args);
        Assert.DoesNotContain("--keyboard=uhid", args);
    }

    [Fact]
    public void No_control_suppresses_uhid()
    {
        var args = ScrcpyCommandBuilder.Build("x", new ScrcpyOptions { NoControl = true });
        Assert.Contains("--no-control", args);
        Assert.DoesNotContain("--mouse=uhid", args);
    }
}
