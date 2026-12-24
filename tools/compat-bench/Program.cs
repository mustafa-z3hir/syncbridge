using System.Reflection;
using SyncBridge.CompatBench;
using SyncBridge.Core.Adb;
using SyncBridge.Core.Device;

var defaultApps = new List<(string, string)>
{
    ("org.telegram.messenger", "Telegram"),
    ("com.whatsapp", "WhatsApp"),
    ("com.instagram.android", "Instagram"),
    ("com.snapchat.android", "Snapchat"),
};

if (args.Contains("--help") || args.Contains("-h"))
{
    Console.WriteLine("""
        SyncBridge compat-bench — measures what really works on a given Android device.

        Usage: compat-bench [options]
          --serial <id>        adb serial (required if several devices are connected)
          --apps <list>        comma separated package[=Label] list (default: Telegram, WhatsApp, Instagram, Snapchat)
          --busy-app <pkg>     app kept on the physical display during tests (default: com.google.android.youtube, 'none' to disable)
          --interactive        show the scrcpy window and ask you to confirm visibility, session and input per app
          --seconds <n>        recording length per test (default: 10)
          --skip-screen-off    skip the --turn-screen-off test
          --adb <path>         adb executable (default: adb)
          --scrcpy <path>      scrcpy executable (default: scrcpy)
          --out <dir>          output directory (default: ./reports/<model>-<timestamp>)

        Nothing is sent anywhere: results stay in the output directory.
        """);
    return 0;
}

string? Opt(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

var apps = Opt("--apps") is { } list
    ? list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(s => s.Split('=', 2) is var p && p.Length == 2 ? (p[0], p[1]) : (s, s)).ToList()
    : defaultApps;

var adbPath = Opt("--adb") ?? "adb";
var scrcpyPath = Opt("--scrcpy") ?? "scrcpy";
var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.0";

// Tool availability
async Task<string?> VersionOf(string exe, string arg)
{
    try
    {
        var r = await ProcessRunner.RunAsync(exe, [arg], TimeSpan.FromSeconds(15));
        return (r.StdOut + r.StdErr).Split('\n').FirstOrDefault()?.Trim();
    }
    catch (System.ComponentModel.Win32Exception)
    {
        return null;
    }
}

var adbVersion = await VersionOf(adbPath, "version");
var scrcpyVersion = await VersionOf(scrcpyPath, "--version");
if (adbVersion is null || scrcpyVersion is null)
{
    Console.Error.WriteLine($"Missing tools. adb: {adbVersion ?? "NOT FOUND"}, scrcpy: {scrcpyVersion ?? "NOT FOUND"}");
    Console.Error.WriteLine("Install with: winget install Genymobile.scrcpy   (ships adb), or pass --adb / --scrcpy.");
    return 2;
}

var serial = Opt("--serial");
if (serial is null)
{
    var devices = await ProcessRunner.RunAsync(adbPath, ["devices"], TimeSpan.FromSeconds(15));
    var ready = Parsers.SplitLines(devices.StdOut).Skip(1)
        .Select(l => l.Split('\t'))
        .Where(p => p.Length == 2 && p[1].Trim() == "device")
        .Select(p => p[0]).ToList();
    if (ready.Count == 0)
    {
        Console.Error.WriteLine("No authorized device found. Connect via USB (or `adb connect`), enable USB debugging and accept the prompt.");
        return 3;
    }
    if (ready.Count > 1)
    {
        Console.Error.WriteLine("Several devices connected, pass --serial. Found: " + string.Join(", ", ready));
        return 3;
    }
    serial = ready[0];
}

var started = DateTimeOffset.Now;
var tempOut = Opt("--out") ?? Path.Combine("reports", $"pending-{started:yyyyMMdd-HHmmss}");
Directory.CreateDirectory(tempOut);

var report = new BenchReport { StartedAt = started, ToolVersion = version, AdbVersion = adbVersion, ScrcpyVersion = scrcpyVersion };
var options = new BenchOptions
{
    Adb = adbPath,
    Scrcpy = scrcpyPath,
    Serial = serial,
    Apps = apps,
    BusyApp = Opt("--busy-app") is "none" ? null : Opt("--busy-app") ?? "com.google.android.youtube",
    Interactive = args.Contains("--interactive"),
    Seconds = int.TryParse(Opt("--seconds"), out var s) && s >= 5 ? s : 10,
    SkipScreenOff = args.Contains("--skip-screen-off"),
    OutDir = Path.GetFullPath(tempOut),
};

Console.WriteLine($"SyncBridge compat-bench {version} — {adbVersion} — {scrcpyVersion}");
Console.WriteLine($"Device: {serial}");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

var bench = new Bench(options, report);
try
{
    await bench.RunAsync(cts.Token);
}
catch (OperationCanceledException)
{
    Console.WriteLine("Cancelled — writing partial report.");
}

var device = bench.Device;
var finalReport = report;
if (device is not null)
{
    finalReport.Device = device;
    finalReport.OemChecklist = OemDetector.QuirksFor(device.OemUi).SetupChecklist.ToList();
}

// Rename output folder after the device model, now that we know it.
var outDir = options.OutDir;
if (Opt("--out") is null && device is not null)
{
    var safe = string.Concat($"{device.Manufacturer}-{device.Model}".Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_'));
    var target = Path.GetFullPath(Path.Combine("reports", $"{safe}-{started:yyyyMMdd-HHmmss}"));
    try { Directory.Move(outDir, target); outDir = target; } catch (IOException) { /* keep pending name */ }
}

var (md, json) = ReportWriter.Write(finalReport, device, outDir);
Console.WriteLine();
Console.WriteLine($"Report: {md}");
Console.WriteLine($"JSON:   {json}");
return finalReport.Checks.Any(c => c.Id == "device.connected" && c.Verdict == Verdict.Fail) ? 1 : 0;
