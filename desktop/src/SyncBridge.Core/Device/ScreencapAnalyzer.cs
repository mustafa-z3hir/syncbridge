namespace SyncBridge.Core.Device;

public sealed record FrameStats(int Width, int Height, double DarkPixelRatio, double MeanLuma)
{
    /// <summary>
    /// Heuristic: a frame that is almost entirely black usually means the window is protected by
    /// FLAG_SECURE (or nothing is rendered). It is reported as "needs review", never as proof.
    /// </summary>
    public bool LooksBlack => DarkPixelRatio > 0.98;
}

/// <summary>
/// Parses the raw output of <c>adb exec-out screencap</c> (no <c>-p</c>):
/// header = width(u32 LE), height(u32 LE), format(u32 LE) [, dataspace(u32 LE) on Android 9+],
/// followed by width*height*4 bytes RGBA_8888.
/// </summary>
public static class ScreencapAnalyzer
{
    public static FrameStats? Analyze(ReadOnlySpan<byte> raw, int sampleStep = 7)
    {
        if (raw.Length < 12) return null;
        var width = (int)BitConverter.ToUInt32(raw[..4]);
        var height = (int)BitConverter.ToUInt32(raw[4..8]);
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384) return null;

        long pixelBytes = (long)width * height * 4;
        long headerSize = raw.Length - pixelBytes;
        if (headerSize is not (12 or 16)) return null; // unknown format (e.g. not RGBA_8888)

        var pixels = raw[(int)headerSize..];
        long dark = 0, sampled = 0;
        double lumaSum = 0;
        for (long i = 0; i < (long)width * height; i += sampleStep)
        {
            var o = (int)(i * 4);
            var r = pixels[o];
            var g = pixels[o + 1];
            var b = pixels[o + 2];
            var luma = 0.2126 * r + 0.7152 * g + 0.0722 * b;
            lumaSum += luma;
            if (luma < 16) dark++;
            sampled++;
        }
        return new FrameStats(width, height, (double)dark / sampled, lumaSum / sampled);
    }
}
