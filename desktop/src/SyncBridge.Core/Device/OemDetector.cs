using System.Globalization;

namespace SyncBridge.Core.Device;

public sealed record OemQuirks(
    OemUi Ui,
    IReadOnlyList<string> SetupChecklist,
    bool PreferFlexDisplay,
    bool PreferLocalImePolicy);

public static class OemDetector
{
    public static (OemUi Ui, string? Version) Detect(IReadOnlyDictionary<string, string> props)
    {
        string Get(string k) => props.TryGetValue(k, out var v) ? v : string.Empty;
        var manufacturer = Get("ro.product.manufacturer").ToLowerInvariant();

        // Samsung exposes One UI as e.g. "60100" => 6.1.0 (major*10000 + minor*100 + patch).
        var oneUi = Get("ro.build.version.oneui");
        if (oneUi.Length > 0 || manufacturer == "samsung")
        {
            return (OemUi.OneUi, DecodeOneUi(oneUi));
        }

        var hyperOs = Get("ro.mi.os.version.name");
        if (hyperOs.Length > 0) return (OemUi.HyperOs, hyperOs);
        var miui = Get("ro.miui.ui.version.name");
        if (miui.Length > 0) return (OemUi.HyperOs, "MIUI " + miui);

        var oplus = Get("ro.build.version.oplusrom");
        if (oplus.Length > 0 || manufacturer is "oppo" or "oneplus" or "realme") return (OemUi.ColorOs, NullIfEmpty(oplus));

        var vivo = Get("ro.vivo.os.version");
        if (vivo.Length > 0 || manufacturer == "vivo") return (OemUi.FuntouchOs, NullIfEmpty(vivo));

        var magic = Get("ro.build.version.magic");
        if (magic.Length > 0 || manufacturer == "honor") return (OemUi.MagicOs, NullIfEmpty(magic));

        var emui = Get("ro.build.version.emui");
        if (emui.Length > 0 || manufacturer == "huawei") return (OemUi.Emui, NullIfEmpty(emui));

        if (manufacturer.Length > 0) return (OemUi.Aosp, null);
        return (OemUi.Unknown, null);
    }

    public static string? DecodeOneUi(string raw)
    {
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n <= 0) return null;
        var major = n / 10000;
        var minor = n / 100 % 100;
        var patch = n % 100;
        return patch == 0 ? $"{major}.{minor}" : $"{major}.{minor}.{patch}";
    }

    public static OemQuirks QuirksFor(OemUi ui) => ui switch
    {
        OemUi.OneUi => new(ui,
        [
            "Settings > Apps > SyncBridge > Battery: set to 'Unrestricted'",
            "Settings > Battery > Background usage limits: add SyncBridge to 'Never sleeping apps'",
            "Sideloaded app: App info > ⋮ > 'Allow restricted settings' before enabling notification access",
        ], PreferFlexDisplay: false, PreferLocalImePolicy: true),

        OemUi.HyperOs => new(ui,
        [
            "Developer options: enable 'USB debugging (Security settings)' — required for input injection",
            "App info > Autostart: enable",
            "App info > Battery saver: 'No restrictions'",
        ], PreferFlexDisplay: false, PreferLocalImePolicy: true),

        OemUi.ColorOs => new(ui,
        [
            "Developer options: enable 'Disable permission monitoring' if input injection fails",
            "App info > Battery usage: allow background activity and auto launch",
        ], PreferFlexDisplay: false, PreferLocalImePolicy: true),

        OemUi.FuntouchOs or OemUi.MagicOs or OemUi.Emui => new(ui,
        [
            "Allow auto-start / background activity for SyncBridge in the OEM battery manager",
        ], PreferFlexDisplay: false, PreferLocalImePolicy: true),

        _ => new(ui,
        [
            "Settings > Apps > SyncBridge > Battery: 'Unrestricted'",
        ], PreferFlexDisplay: false, PreferLocalImePolicy: true),
    };

    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;
}
