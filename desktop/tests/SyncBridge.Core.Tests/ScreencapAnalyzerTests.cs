using SyncBridge.Core.Device;

namespace SyncBridge.Core.Tests;

public class ScreencapAnalyzerTests
{
    private static byte[] Frame(int w, int h, byte value, int header = 16)
    {
        var data = new byte[header + w * h * 4];
        BitConverter.GetBytes((uint)w).CopyTo(data, 0);
        BitConverter.GetBytes((uint)h).CopyTo(data, 4);
        BitConverter.GetBytes(1u).CopyTo(data, 8); // RGBA_8888
        for (var i = header; i < data.Length; i += 4)
        {
            data[i] = data[i + 1] = data[i + 2] = value;
            data[i + 3] = 255;
        }
        return data;
    }

    [Fact]
    public void Black_frame_is_flagged()
    {
        var s = ScreencapAnalyzer.Analyze(Frame(64, 128, 0));
        Assert.NotNull(s);
        Assert.True(s.LooksBlack);
        Assert.Equal(64, s.Width);
    }

    [Fact]
    public void Bright_frame_with_legacy_12_byte_header()
    {
        var s = ScreencapAnalyzer.Analyze(Frame(32, 32, 200, header: 12));
        Assert.NotNull(s);
        Assert.False(s.LooksBlack);
        Assert.InRange(s.MeanLuma, 199, 201);
    }

    [Fact]
    public void Garbage_returns_null()
    {
        Assert.Null(ScreencapAnalyzer.Analyze(new byte[5]));
        Assert.Null(ScreencapAnalyzer.Analyze(Frame(10, 10, 0)[..300]));
    }
}
