using System.Text;
using System.Text.Json;
using SyncBridge.Core.Device;

namespace SyncBridge.CompatBench;

public static class ReportWriter
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static (string Markdown, string Json) Write(BenchReport r, DeviceProfile? d, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var jsonPath = Path.Combine(outDir, "report.json");
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(r, Json));

        var md = new StringBuilder();
        md.AppendLine("# SyncBridge Compatibility Report");
        md.AppendLine();
        md.AppendLine($"- Generated: {r.StartedAt:yyyy-MM-dd HH:mm zzz} by compat-bench {r.ToolVersion}");
        md.AppendLine($"- adb: {r.AdbVersion ?? "?"} · scrcpy: {r.ScrcpyVersion ?? "?"}");
        if (d is not null)
        {
            md.AppendLine($"- Device: **{d.Manufacturer} {d.Model}** (`{d.Device}`), Android {d.AndroidRelease} (API {d.SdkLevel})");
            md.AppendLine($"- OEM UI: {d.OemUi} {d.OemUiVersion} · SoC: {d.SocPlatform} · RAM: {d.RamMb} MB · Screen: {d.ScreenWidth}x{d.ScreenHeight} @ {d.DensityDpi} dpi");
            md.AppendLine($"- Security patch: {d.SecurityPatch}");
        }
        md.AppendLine();
        md.AppendLine("## System checks");
        md.AppendLine();
        md.AppendLine("| Check | Result | Detail |");
        md.AppendLine("|---|---|---|");
        foreach (var c in r.Checks)
        {
            md.AppendLine($"| {Esc(c.Title)} | {Icon(c.Verdict)} {c.Verdict} | {Esc(c.Detail)} |");
        }
        md.AppendLine();
        md.AppendLine("## App compatibility on a virtual display (Mode A)");
        md.AppendLine();
        md.AppendLine("| App | Installed | On virtual display | Main display kept busy app | VD dark ratio | Result | Notes |");
        md.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var a in r.Apps)
        {
            md.AppendLine($"| {Esc(a.Label)} (`{a.Package}`) | {YesNo(a.Installed)} | {YesNo(a.AppOnVirtualDisplay)}{(a.VirtualDisplayId is { } id ? $" (#{id})" : "")} | {YesNo(a.BusyAppStayedOnMain)} | {(a.DarkPixelRatio is { } dr ? dr.ToString("P0") : "–")} | {Icon(a.Verdict)} {a.Verdict} | {Esc(a.Notes)} |");
        }
        md.AppendLine();
        md.AppendLine("> `NeedsReview` means the automatic signal is not conclusive. Watch the recordings in this folder or rerun with `--interactive`.");
        md.AppendLine("> A black virtual display usually means the app uses `FLAG_SECURE`; SyncBridge does not and will not bypass it.");
        if (r.OemChecklist.Count > 0)
        {
            md.AppendLine();
            md.AppendLine("## OEM setup checklist");
            md.AppendLine();
            foreach (var item in r.OemChecklist) md.AppendLine($"- [ ] {item}");
        }

        var mdPath = Path.Combine(outDir, "report.md");
        File.WriteAllText(mdPath, md.ToString());
        return (mdPath, jsonPath);
    }

    private static string Icon(Verdict v) => v switch
    {
        Verdict.Pass => "✅",
        Verdict.Fail => "❌",
        Verdict.NeedsReview => "🟡",
        Verdict.Skipped => "⏭️",
        _ => "ℹ️",
    };

    private static string YesNo(bool? b) => b switch { true => "yes", false => "no", null => "–" };

    private static string Esc(string s) => s.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}
