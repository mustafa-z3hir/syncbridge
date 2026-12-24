using System.Globalization;
using System.Text.RegularExpressions;

namespace SyncBridge.Core.Device;

/// <summary>Pure, side-effect free parsers for adb shell output. All are unit-tested with fixtures.</summary>
public static partial class Parsers
{
    // [ro.product.model]: [SM-A155F]
    [GeneratedRegex(@"^\[(?<k>[^\]]+)\]:\s*\[(?<v>.*)\]\s*$")]
    private static partial Regex GetPropLine();

    public static Dictionary<string, string> ParseGetProp(string output)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in SplitLines(output))
        {
            var m = GetPropLine().Match(raw);
            if (m.Success)
            {
                map[m.Groups["k"].Value] = m.Groups["v"].Value;
            }
        }
        return map;
    }

    /// <summary>Returns MemTotal in MB from /proc/meminfo, or null.</summary>
    public static int? ParseMemTotalMb(string meminfo)
    {
        foreach (var line in SplitLines(meminfo))
        {
            if (!line.StartsWith("MemTotal:", StringComparison.Ordinal)) continue;
            var digits = new string(line.Where(char.IsDigit).ToArray());
            if (long.TryParse(digits, out var kb)) return (int)(kb / 1024);
        }
        return null;
    }

    // "Physical size: 1080x2340"  /  "Override size: 720x1560"
    [GeneratedRegex(@"(?<kind>Physical|Override) size:\s*(?<w>\d+)x(?<h>\d+)")]
    private static partial Regex WmSize();

    public static (int Width, int Height)? ParseWmSize(string output)
    {
        (int, int)? physical = null;
        foreach (Match m in WmSize().Matches(output))
        {
            var size = (int.Parse(m.Groups["w"].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture));
            if (m.Groups["kind"].Value == "Override") return size;
            physical = size;
        }
        return physical;
    }

    [GeneratedRegex(@"(?<kind>Physical|Override) density:\s*(?<d>\d+)")]
    private static partial Regex WmDensity();

    public static int? ParseWmDensity(string output)
    {
        int? physical = null;
        foreach (Match m in WmDensity().Matches(output))
        {
            var d = int.Parse(m.Groups["d"].Value, CultureInfo.InvariantCulture);
            if (m.Groups["kind"].Value == "Override") return d;
            physical = d;
        }
        return physical;
    }

    // "package:com.whatsapp"
    public static HashSet<string> ParsePackageList(string output)
        => SplitLines(output)
            .Where(l => l.StartsWith("package:", StringComparison.Ordinal))
            .Select(l => l["package:".Length..].Trim())
            .Where(p => p.Length > 0)
            .ToHashSet(StringComparer.Ordinal);

    // scrcpy --list-encoders:
    //     --video-codec=h264 --video-encoder=c2.mtk.avc.encoder         (hw) [vendor]
    [GeneratedRegex(@"--(?<type>video|audio)-codec=(?<codec>\S+)\s+--(?:video|audio)-encoder=(?<enc>\S+)(?<rest>.*)$")]
    private static partial Regex EncoderLine();

    public static List<EncoderInfo> ParseScrcpyEncoders(string output)
    {
        var list = new List<EncoderInfo>();
        foreach (var line in SplitLines(output))
        {
            var m = EncoderLine().Match(line);
            if (!m.Success) continue;
            var rest = m.Groups["rest"].Value;
            list.Add(new EncoderInfo(
                m.Groups["type"].Value == "video" ? EncoderKind.Video : EncoderKind.Audio,
                m.Groups["codec"].Value,
                m.Groups["enc"].Value,
                IsHardware: rest.Contains("(hw)", StringComparison.Ordinal),
                IsAlias: rest.Contains("(alias", StringComparison.Ordinal)));
        }
        return list;
    }

    // dumpsys activity activities:
    //   Display #0 (activities from top to bottom):
    //     * Hist  #0: ActivityRecord{a1b2c3 u0 com.whatsapp/.HomeActivity t123}
    //   Newer Android also prints "* Task{... #12 type=standard A=10234:com.whatsapp ... displayId=2}"
    [GeneratedRegex(@"^\s*Display #(?<id>\d+)")]
    private static partial Regex DisplayHeader();

    [GeneratedRegex(@"ActivityRecord\{[0-9a-f]+ u\d+ (?<pkg>[A-Za-z0-9_\.]+)/")]
    private static partial Regex ActivityRecord();

    /// <summary>Maps display id → set of packages that have an activity on that display.</summary>
    public static Dictionary<int, HashSet<string>> ParseActivitiesByDisplay(string dumpsys)
    {
        var result = new Dictionary<int, HashSet<string>>();
        int? current = null;
        foreach (var line in SplitLines(dumpsys))
        {
            var header = DisplayHeader().Match(line);
            if (header.Success)
            {
                current = int.Parse(header.Groups["id"].Value, CultureInfo.InvariantCulture);
                if (!result.ContainsKey(current.Value)) result[current.Value] = new HashSet<string>(StringComparer.Ordinal);
                continue;
            }
            if (current is null) continue;
            foreach (Match m in ActivityRecord().Matches(line))
            {
                result[current.Value].Add(m.Groups["pkg"].Value);
            }
        }
        return result;
    }

    public static IEnumerable<string> SplitLines(string s)
        => s.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
}

public enum EncoderKind { Video, Audio }

public sealed record EncoderInfo(EncoderKind Kind, string Codec, string Name, bool IsHardware, bool IsAlias);
