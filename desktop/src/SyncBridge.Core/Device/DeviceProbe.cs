using System.Globalization;
using SyncBridge.Core.Adb;

namespace SyncBridge.Core.Device;

/// <summary>Collects a <see cref="DeviceProfile"/> from a connected device over adb.</summary>
public sealed class DeviceProbe
{
    private readonly AdbClient _adb;

    public DeviceProbe(AdbClient adb) => _adb = adb;

    public async Task<(DeviceProfile Profile, Dictionary<string, string> Props)> ProbeAsync(CancellationToken ct = default)
    {
        var propsOut = await _adb.ShellAsync("getprop", ct: ct);
        if (!propsOut.Success) throw new InvalidOperationException("getprop failed: " + propsOut.StdErr);
        var props = Parsers.ParseGetProp(propsOut.StdOut);

        var mem = await _adb.ShellAsync("cat /proc/meminfo", ct: ct);
        var size = await _adb.ShellAsync("wm size", ct: ct);
        var density = await _adb.ShellAsync("wm density", ct: ct);

        string Get(string k) => props.TryGetValue(k, out var v) ? v : string.Empty;
        var (ui, uiVersion) = OemDetector.Detect(props);
        var wh = Parsers.ParseWmSize(size.StdOut);

        var profile = new DeviceProfile
        {
            Serial = _adb.Serial ?? "default",
            Manufacturer = Get("ro.product.manufacturer"),
            Brand = Get("ro.product.brand"),
            Model = Get("ro.product.model"),
            Device = Get("ro.product.device"),
            AndroidRelease = Get("ro.build.version.release"),
            SdkLevel = int.TryParse(Get("ro.build.version.sdk"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sdk) ? sdk : 0,
            OemUi = ui,
            OemUiVersion = uiVersion,
            SocPlatform = FirstNonEmpty(Get("ro.soc.model"), Get("ro.board.platform"), Get("ro.hardware")),
            SecurityPatch = FirstNonEmpty(Get("ro.build.version.security_patch")),
            RamMb = Parsers.ParseMemTotalMb(mem.StdOut),
            ScreenWidth = wh?.Width,
            ScreenHeight = wh?.Height,
            DensityDpi = Parsers.ParseWmDensity(density.StdOut),
        };
        return (profile, props);
    }

    private static string? FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}
