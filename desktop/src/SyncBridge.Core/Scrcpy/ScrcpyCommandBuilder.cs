using System.Globalization;
using SyncBridge.Core.Device;

namespace SyncBridge.Core.Scrcpy;

public enum ScreenMode
{
    /// <summary>Mod B — mirror and control the real (physical) screen.</summary>
    MirrorPhysical,

    /// <summary>Mod A — create an independent virtual display (scrcpy --new-display).</summary>
    VirtualDisplay,
}

public sealed record ScrcpyOptions
{
    public ScreenMode Mode { get; init; } = ScreenMode.MirrorPhysical;
    public string? StartApp { get; init; }
    public bool ForceStopAppBeforeStart { get; init; }
    public int? VirtualWidth { get; init; }
    public int? VirtualHeight { get; init; }
    public int? VirtualDpi { get; init; }
    public bool FlexDisplay { get; init; }
    public bool TurnScreenOff { get; init; }
    public bool KeepActive { get; init; }
    public int? MaxSize { get; init; }
    public int? MaxFps { get; init; }
    public string? VideoBitRate { get; init; }   // e.g. "4M"
    public string? VideoCodec { get; init; }     // h264 | h265 | av1
    public bool NoAudio { get; init; }
    public bool NoWindow { get; init; }
    public bool NoControl { get; init; }
    public bool UhidInput { get; init; } = true;
    public string? RecordPath { get; init; }
    public int? TimeLimitSeconds { get; init; }
    public bool NoVdDestroyContent { get; init; }
    public string? WindowTitle { get; init; }
}

/// <summary>
/// Builds scrcpy argument lists. Only flags documented in the official scrcpy docs
/// (doc/virtual-display.md, doc/device.md, doc/video.md) are emitted.
/// </summary>
public static class ScrcpyCommandBuilder
{
    /// <summary>Picks sane defaults for a device (conservative on low-RAM devices and remote links).</summary>
    public static ScrcpyOptions DefaultsFor(DeviceProfile device, ScreenMode mode, bool remoteLink)
    {
        var low = device.IsLowRam || remoteLink;
        return new ScrcpyOptions
        {
            Mode = mode,
            MaxSize = low ? 1280 : 1920,
            MaxFps = low ? 30 : 60,
            VideoBitRate = remoteLink ? "3M" : (device.IsLowRam ? "6M" : "8M"),
            VideoCodec = "h264", // the most widely available hardware encoder
            VirtualWidth = mode == ScreenMode.VirtualDisplay ? (low ? 720 : 1080) : null,
            VirtualHeight = mode == ScreenMode.VirtualDisplay ? (low ? 1280 : 1920) : null,
            VirtualDpi = mode == ScreenMode.VirtualDisplay ? (low ? 240 : 320) : null,
            // --stay-awake has no effect over TCP/IP (Android behavior); --keep-active works everywhere.
            KeepActive = true,
        };
    }

    public static IReadOnlyList<string> Build(string serial, ScrcpyOptions o, OemQuirks? quirks = null)
    {
        var a = new List<string> { "--serial", serial };

        if (o.Mode == ScreenMode.VirtualDisplay)
        {
            a.Add("--new-display" + VirtualSpec(o));
            if (o.FlexDisplay || quirks?.PreferFlexDisplay == true) a.Add("--flex-display");
            if (quirks?.PreferLocalImePolicy ?? true) a.Add("--display-ime-policy=local");
            if (o.NoVdDestroyContent) a.Add("--no-vd-destroy-content");
        }

        if (!string.IsNullOrWhiteSpace(o.StartApp))
        {
            a.Add("--start-app=" + (o.ForceStopAppBeforeStart ? "+" : "") + o.StartApp);
        }

        if (o.MaxSize is { } ms) a.Add("--max-size=" + ms.ToString(CultureInfo.InvariantCulture));
        if (o.MaxFps is { } fps) a.Add("--max-fps=" + fps.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(o.VideoBitRate)) a.Add("--video-bit-rate=" + o.VideoBitRate);
        if (!string.IsNullOrWhiteSpace(o.VideoCodec)) a.Add("--video-codec=" + o.VideoCodec);
        if (o.NoAudio) a.Add("--no-audio");
        if (o.NoControl)
        {
            a.Add("--no-control");
        }
        else if (o.UhidInput)
        {
            a.Add("--keyboard=uhid");
            a.Add("--mouse=uhid");
        }
        // Turning the physical screen off only makes sense when mirroring it.
        if (o.TurnScreenOff && o.Mode == ScreenMode.MirrorPhysical) a.Add("--turn-screen-off");
        if (o.KeepActive) a.Add("--keep-active");
        if (o.NoWindow) a.Add("--no-window");
        if (!string.IsNullOrWhiteSpace(o.RecordPath)) a.Add("--record=" + o.RecordPath);
        if (o.TimeLimitSeconds is { } t) a.Add("--time-limit=" + t.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(o.WindowTitle)) a.Add("--window-title=" + o.WindowTitle);
        return a;
    }

    private static string VirtualSpec(ScrcpyOptions o)
    {
        var hasSize = o.VirtualWidth is not null && o.VirtualHeight is not null;
        if (!hasSize && o.VirtualDpi is null) return string.Empty;
        var spec = hasSize ? $"{o.VirtualWidth}x{o.VirtualHeight}" : string.Empty;
        if (o.VirtualDpi is { } dpi) spec += "/" + dpi.ToString(CultureInfo.InvariantCulture);
        return "=" + spec;
    }
}
