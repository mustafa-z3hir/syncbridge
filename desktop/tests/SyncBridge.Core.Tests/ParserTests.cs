using SyncBridge.Core.Device;

namespace SyncBridge.Core.Tests;

public class ParserTests
{
    [Fact]
    public void GetProp_parses_key_values()
    {
        const string output = """
            [ro.product.manufacturer]: [samsung]
            [ro.product.model]: [SM-A155F]
            [ro.build.version.sdk]: [34]
            [ro.build.version.oneui]: [60100]
            garbage line
            [empty.value]: []
            """;
        var p = Parsers.ParseGetProp(output);
        Assert.Equal("samsung", p["ro.product.manufacturer"]);
        Assert.Equal("SM-A155F", p["ro.product.model"]);
        Assert.Equal("34", p["ro.build.version.sdk"]);
        Assert.Equal("", p["empty.value"]);
        Assert.Equal(5, p.Count);
    }

    [Fact]
    public void MemInfo_returns_megabytes()
    {
        Assert.Equal(5_720, Parsers.ParseMemTotalMb("MemTotal:        5857792 kB\nMemFree: 1 kB"));
        Assert.Null(Parsers.ParseMemTotalMb("nothing here"));
    }

    [Fact]
    public void WmSize_prefers_override()
    {
        Assert.Equal((1080, 2340), Parsers.ParseWmSize("Physical size: 1080x2340"));
        Assert.Equal((720, 1560), Parsers.ParseWmSize("Physical size: 1080x2340\r\nOverride size: 720x1560"));
        Assert.Equal(450, Parsers.ParseWmDensity("Physical density: 450"));
        Assert.Equal(320, Parsers.ParseWmDensity("Physical density: 450\nOverride density: 320"));
    }

    [Fact]
    public void PackageList_parses()
    {
        var set = Parsers.ParsePackageList("package:com.whatsapp\r\npackage:org.telegram.messenger\r\n\r\n");
        Assert.Contains("com.whatsapp", set);
        Assert.Contains("org.telegram.messenger", set);
        Assert.Equal(2, set.Count);
    }

    [Fact]
    public void ScrcpyEncoders_parses_hw_flags()
    {
        const string output = """
            [server] INFO: List of video encoders:
                --video-codec=h264 --video-encoder=c2.mtk.avc.encoder        (hw) [vendor]
                --video-codec=h264 --video-encoder=OMX.MTK.VIDEO.ENCODER.AVC (hw) (alias for c2.mtk.avc.encoder) [vendor]
                --video-codec=h265 --video-encoder=c2.mtk.hevc.encoder       (hw) [vendor]
                --video-codec=h264 --video-encoder=c2.android.avc.encoder    (sw)
            [server] INFO: List of audio encoders:
                --audio-codec=opus --audio-encoder=c2.android.opus.encoder   (sw)
            """;
        var list = Parsers.ParseScrcpyEncoders(output);
        Assert.Equal(5, list.Count);
        Assert.Contains(list, e => e is { Codec: "h264", Name: "c2.mtk.avc.encoder", IsHardware: true, IsAlias: false });
        Assert.Contains(list, e => e is { Name: "OMX.MTK.VIDEO.ENCODER.AVC", IsAlias: true });
        Assert.Contains(list, e => e is { Name: "c2.android.avc.encoder", IsHardware: false });
        Assert.Contains(list, e => e is { Kind: EncoderKind.Audio, Codec: "opus" });
    }

    [Fact]
    public void Activities_are_grouped_by_display()
    {
        const string dump = """
            ACTIVITY MANAGER ACTIVITIES (dumpsys activity activities)
            Display #0 (activities from top to bottom):
              * Task{1a2b #120 type=standard A=10150:com.google.android.youtube}
                * Hist  #0: ActivityRecord{9f8e7d u0 com.google.android.youtube/.app.WatchWhileActivity t120}
              * Task{3c4d #1 type=home}
                * Hist  #0: ActivityRecord{1111aa u0 com.sec.android.app.launcher/.activities.LauncherActivity t1}
            Display #7 (activities from top to bottom):
              * Task{5e6f #130 type=standard A=10222:com.instagram.android}
                * Hist  #0: ActivityRecord{abcdef u0 com.instagram.android/.activity.MainTabActivity t130}
            """;
        var map = Parsers.ParseActivitiesByDisplay(dump);
        Assert.Contains("com.google.android.youtube", map[0]);
        Assert.Contains("com.sec.android.app.launcher", map[0]);
        Assert.Equal(["com.instagram.android"], map[7]);
    }
}
