using System.Diagnostics;
using System.Text.RegularExpressions;
using SyncBridge.Core.Adb;
using SyncBridge.Core.Device;
using SyncBridge.Core.Scrcpy;

namespace SyncBridge.CompatBench;

public sealed record BenchOptions
{
    public string Adb { get; init; } = "adb";
    public string Scrcpy { get; init; } = "scrcpy";
    public string? Serial { get; init; }
    public List<(string Package, string Label)> Apps { get; init; } = [];
    public string? BusyApp { get; init; } = "com.google.android.youtube";
    public bool Interactive { get; init; }
    public int Seconds { get; init; } = 10;
    public required string OutDir { get; init; }
    public bool SkipScreenOff { get; init; }
}

public sealed partial class Bench
{
    private readonly BenchOptions _o;
    private readonly AdbClient _adb;
    private readonly BenchReport _report;
    private DeviceProfile? _device;

    public Bench(BenchOptions o, BenchReport report)
    {
        _o = o;
        _report = report;
        _adb = new AdbClient(o.Adb, o.Serial);
    }

    public DeviceProfile? Device => _device;

    public async Task RunAsync(CancellationToken ct)
    {
        await CheckDeviceAsync(ct);
        if (_device is null) return;

        await CheckEncodersAsync(ct);
        await CheckSettingsAsync(ct);
        await CheckPhysicalCaptureAsync(ct);
        if (!_o.SkipScreenOff) await CheckScreenOffAsync(ct);
        await CheckAppsAsync(ct);
    }

    // ---------------------------------------------------------------- device

    private async Task CheckDeviceAsync(CancellationToken ct)
    {
        var state = await _adb.RunAsync(["get-state"], TimeSpan.FromSeconds(10), ct);
        if (!state.Success || !state.StdOut.Contains("device", StringComparison.Ordinal))
        {
            Add("device.connected", "Device connected and authorized", Verdict.Fail,
                "adb get-state did not return 'device'. Enable USB debugging, accept the RSA prompt on the phone, " +
                "or pass --serial. stderr: " + state.StdErr.Trim());
            return;
        }

        var (profile, _) = await new DeviceProbe(_adb).ProbeAsync(ct);
        _device = profile with { Serial = _o.Serial ?? (await GetSerialAsync(ct)) ?? "default" };
        Add("device.connected", "Device connected and authorized", Verdict.Pass, _device.DisplayName);
        Add("device.virtual_display_api", "Android ≥ 10 (virtual display app launch)",
            _device.VirtualDisplayApiAvailable ? Verdict.Pass : Verdict.Fail, $"API {_device.SdkLevel}");
        Add("device.ram", "RAM", Verdict.Info,
            _device.RamMb is { } mb ? $"{mb} MB{(_device.IsLowRam ? " (low-RAM profile: 720p@30 virtual display recommended)" : "")}" : "unknown");
        Add("device.connection", "Connection type", Verdict.Info, _device.IsTcpConnection ? "TCP/IP (wireless)" : "USB");
    }

    private async Task<string?> GetSerialAsync(CancellationToken ct)
    {
        var r = await _adb.RunAsync(["get-serialno"], TimeSpan.FromSeconds(10), ct);
        return r.Success ? r.StdOut.Trim() : null;
    }

    // ---------------------------------------------------------------- encoders

    private async Task CheckEncodersAsync(CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(_o.Scrcpy, ["--serial", _device!.Serial, "--list-encoders"], TimeSpan.FromSeconds(40), ct);
        var encoders = Parsers.ParseScrcpyEncoders(r.StdOut + "\n" + r.StdErr);
        var video = encoders.Where(e => e.Kind == EncoderKind.Video).ToList();
        if (video.Count == 0)
        {
            Add("media.encoders", "Hardware video encoders", Verdict.Fail, "scrcpy --list-encoders returned nothing. " + r.StdErr.Trim());
            return;
        }
        string Hw(string codec) => string.Join(", ", video.Where(v => v.Codec == codec && v.IsHardware && !v.IsAlias).Select(v => v.Name));
        var h264 = Hw("h264");
        var h265 = Hw("h265");
        var av1 = Hw("av1");
        Add("media.h264", "H.264 hardware encoder", h264.Length > 0 ? Verdict.Pass : Verdict.Fail, h264.Length > 0 ? h264 : "none (software fallback)");
        Add("media.h265", "H.265 hardware encoder", h265.Length > 0 ? Verdict.Pass : Verdict.Info, h265.Length > 0 ? h265 : "none");
        Add("media.av1", "AV1 hardware encoder", av1.Length > 0 ? Verdict.Pass : Verdict.Info, av1.Length > 0 ? av1 : "none");
    }

    // ---------------------------------------------------------------- settings

    private async Task CheckSettingsAsync(CancellationToken ct)
    {
        var wifiAdb = (await _adb.ShellAsync("settings get global adb_wifi_enabled", ct: ct)).StdOut.Trim();
        Add("adb.wireless", "Wireless debugging enabled (adb_wifi_enabled)", wifiAdb == "1" ? Verdict.Pass : Verdict.Info,
            $"value={wifiAdb}. Note: Android disables wireless debugging on reboot and it only runs on Wi-Fi.");

        var ime = (await _adb.ShellAsync("settings get secure default_input_method", ct: ct)).StdOut.Trim();
        Add("input.ime", "Default IME", Verdict.Info, ime);
    }

    // ---------------------------------------------------------------- physical capture

    private async Task CheckPhysicalCaptureAsync(CancellationToken ct)
    {
        var raw = await _adb.ExecOutBinaryAsync("screencap", TimeSpan.FromSeconds(20), ct);
        var stats = raw.Success ? ScreencapAnalyzer.Analyze(raw.StdOut) : null;
        if (stats is null)
        {
            Add("capture.physical", "Physical display capture", Verdict.NeedsReview, "screencap failed or unknown pixel format. " + raw.StdErr.Trim());
            return;
        }
        Add("capture.physical", "Physical display capture", stats.LooksBlack ? Verdict.NeedsReview : Verdict.Pass,
            $"{stats.Width}x{stats.Height}, dark={stats.DarkPixelRatio:P0}" + (stats.LooksBlack ? " (screen off/locked or secure window on top?)" : ""));
    }

    // ---------------------------------------------------------------- screen off

    private async Task CheckScreenOffAsync(CancellationToken ct)
    {
        var rec = Path.Combine(_o.OutDir, "screen-off-test.mp4");
        var opts = ScrcpyCommandBuilder.DefaultsFor(_device!, ScreenMode.MirrorPhysical, _device!.IsTcpConnection) with
        {
            TurnScreenOff = true,
            NoAudio = true,
            NoWindow = true,
            RecordPath = rec,
            TimeLimitSeconds = _o.Seconds,
        };
        var args = ScrcpyCommandBuilder.Build(_device.Serial, opts);
        using var p = ProcessRunner.StartDetached(_o.Scrcpy, args);
        await Task.Delay(TimeSpan.FromSeconds(Math.Min(5, _o.Seconds - 1)), ct);

        var power = (await _adb.ShellAsync("dumpsys power", ct: ct)).StdOut;
        var awake = power.Contains("mWakefulness=Awake", StringComparison.Ordinal);
        var displayOff = DisplayStateOff().IsMatch(power);

        await WaitOrKill(p, TimeSpan.FromSeconds(_o.Seconds + 15), ct);
        var recorded = File.Exists(rec) && new FileInfo(rec).Length > 10_000;

        var verdict = awake && recorded ? (displayOff ? Verdict.Pass : Verdict.NeedsReview) : Verdict.Fail;
        Add("screen.off", "Mirror while physical screen is off (--turn-screen-off)", verdict,
            $"wakefulness awake={awake}, power HAL display OFF={displayOff}, stream recorded={recorded}. " +
            "Display power state reported by dumpsys may stay 'ON' because scrcpy turns the panel off via SurfaceControl — check the phone visually.",
            recorded ? rec : null);
    }

    [GeneratedRegex(@"Display Power: state=OFF|mDisplayState=OFF|mScreenState=OFF")]
    private static partial Regex DisplayStateOff();

    // ---------------------------------------------------------------- apps / virtual display

    private async Task CheckAppsAsync(CancellationToken ct)
    {
        var pkgs = Parsers.ParsePackageList((await _adb.ShellAsync("pm list packages", ct: ct)).StdOut);

        foreach (var (pkg, label) in _o.Apps)
        {
            if (!pkgs.Contains(pkg))
            {
                _report.Apps.Add(new AppResult(pkg, label, false, null, null, null, null, null, Verdict.Skipped, "Not installed on device."));
                continue;
            }
            Console.WriteLine($"  → {label} ({pkg}) virtual display test...");
            _report.Apps.Add(await TestAppOnVirtualDisplayAsync(pkg, label, pkgs, ct));
        }
    }

    private async Task<AppResult> TestAppOnVirtualDisplayAsync(string pkg, string label, HashSet<string> installed, CancellationToken ct)
    {
        // 1. Put a "busy" app on the physical display to emulate "watching a video on the phone".
        var busy = _o.BusyApp is { } b && b != pkg && installed.Contains(b) ? b : null;
        if (busy is not null)
        {
            await _adb.ShellAsync($"monkey -p {busy} -c android.intent.category.LAUNCHER 1", ct: ct);
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
        }

        // 2. Start the target app on a new virtual display.
        var rec = _o.Interactive ? null : Path.Combine(_o.OutDir, $"vd-{pkg}.mp4");
        var opts = ScrcpyCommandBuilder.DefaultsFor(_device!, ScreenMode.VirtualDisplay, _device!.IsTcpConnection) with
        {
            StartApp = pkg,
            NoAudio = true,
            NoWindow = !_o.Interactive,
            RecordPath = rec,
            TimeLimitSeconds = _o.Interactive ? null : _o.Seconds,
            WindowTitle = $"SyncBridge compat-bench: {label} (virtual display)",
        };
        var quirks = OemDetector.QuirksFor(_device.OemUi);
        var args = ScrcpyCommandBuilder.Build(_device.Serial, opts, quirks);
        using var p = ProcessRunner.StartDetached(_o.Scrcpy, args);
        await Task.Delay(TimeSpan.FromSeconds(Math.Min(7, Math.Max(3, _o.Seconds - 2))), ct);

        // 3. Where are the activities now?
        var dump = (await _adb.ShellAsync("dumpsys activity activities", TimeSpan.FromSeconds(20), ct)).StdOut;
        var byDisplay = Parsers.ParseActivitiesByDisplay(dump);
        var vdId = byDisplay.Where(kv => kv.Key != 0 && kv.Value.Contains(pkg)).Select(kv => (int?)kv.Key).FirstOrDefault();
        var onVd = vdId is not null;
        bool? busyStayed = busy is null ? null : byDisplay.TryGetValue(0, out var main) && main.Contains(busy);

        // 4. Try to capture the virtual display to detect FLAG_SECURE (black). Best effort only.
        double? dark = null;
        if (vdId is { } id)
        {
            var raw = await _adb.ExecOutBinaryAsync($"screencap -d {id}", TimeSpan.FromSeconds(15), ct);
            dark = raw.Success ? ScreencapAnalyzer.Analyze(raw.StdOut)?.DarkPixelRatio : null;
        }

        // 5. Human verification (interactive mode) — the only reliable way to confirm session + usability.
        Dictionary<string, string>? answers = null;
        if (_o.Interactive && !p.HasExited)
        {
            answers = new()
            {
                ["visible"] = Ask($"[{label}] Is the app visible in the scrcpy window (not black)?"),
                ["session"] = Ask($"[{label}] Is your existing account still logged in (no login screen)?"),
                ["input"] = Ask($"[{label}] Can you click, scroll and type with mouse/keyboard?"),
                ["physical_free"] = Ask($"[{label}] Is the phone's physical screen still free for other use?"),
            };
            try { p.Kill(entireProcessTree: true); } catch { /* exited */ }
        }
        await WaitOrKill(p, TimeSpan.FromSeconds(_o.Seconds + 15), ct);

        var recorded = rec is not null && File.Exists(rec) && new FileInfo(rec).Length > 10_000;
        var (verdict, notes) = Judge(onVd, busy, busyStayed, dark, recorded, answers, p.ExitCode);
        return new AppResult(pkg, label, true, vdId, onVd, busyStayed, dark, recorded ? rec : null, verdict, notes, answers);
    }

    private static (Verdict, string) Judge(bool onVd, string? busy, bool? busyStayed, double? dark, bool recorded,
        Dictionary<string, string>? answers, int exitCode)
    {
        var notes = new List<string>();
        if (!onVd) notes.Add("App activity was NOT found on a secondary display (OEM may block multi-display launch, or app refused).");
        if (busy is not null && busyStayed == false) notes.Add($"Busy app '{busy}' did not stay on the main display.");
        if (dark is > 0.98) notes.Add("Virtual display capture is ~fully black → likely FLAG_SECURE or nothing rendered.");
        if (dark is null && onVd) notes.Add("Could not screencap the virtual display (expected on many builds) — review recording.");
        if (!recorded && answers is null) notes.Add($"No usable recording produced (scrcpy exit code {exitCode}).");

        if (answers is not null)
        {
            var allYes = answers.Values.All(v => v == "yes");
            var anyNo = answers.Values.Any(v => v == "no");
            notes.Add("Human answers: " + string.Join(", ", answers.Select(kv => $"{kv.Key}={kv.Value}")));
            return (allYes && onVd ? Verdict.Pass : anyNo ? Verdict.Fail : Verdict.NeedsReview, string.Join(" ", notes));
        }

        if (!onVd) return (Verdict.Fail, string.Join(" ", notes));
        // Automatic mode can prove placement, but not that the UI is usable / logged in.
        notes.Add("Placement verified automatically; usability/session must be confirmed by watching the recording or using --interactive.");
        return (Verdict.NeedsReview, string.Join(" ", notes));
    }

    // ---------------------------------------------------------------- helpers

    private static string Ask(string question)
    {
        while (true)
        {
            Console.Write($"    {question} [y/n/s=skip]: ");
            var k = Console.ReadLine()?.Trim().ToLowerInvariant();
            switch (k)
            {
                case "y" or "yes" or "e" or "evet": return "yes";
                case "n" or "no" or "h" or "hayir" or "hayır": return "no";
                case "s" or "skip" or "": return "skip";
            }
        }
    }

    private static async Task WaitOrKill(Process p, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { /* exited */ }
            if (ct.IsCancellationRequested) throw;
        }
    }

    private void Add(string id, string title, Verdict v, string detail, string? evidence = null)
    {
        _report.Checks.Add(new CheckResult(id, title, v, detail, evidence));
        Console.WriteLine($"  [{v,-11}] {title}: {detail}");
    }
}
