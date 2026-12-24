using System.Diagnostics;
using System.Text;

namespace SyncBridge.Core.Adb;

public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut)
{
    public bool Success => ExitCode == 0 && !TimedOut;
}

public sealed record BinaryProcessResult(int ExitCode, byte[] StdOut, string StdErr, bool TimedOut)
{
    public bool Success => ExitCode == 0 && !TimedOut;
}

/// <summary>
/// Thin wrapper around the adb executable. Every call is scoped to one device serial.
/// Arguments are passed as an argument list (no shell string concatenation on the host side).
/// </summary>
public sealed class AdbClient
{
    private readonly string _adbPath;

    public AdbClient(string adbPath = "adb", string? serial = null)
    {
        _adbPath = adbPath;
        Serial = serial;
    }

    public string? Serial { get; }

    public AdbClient ForDevice(string serial) => new(_adbPath, serial);

    public Task<ProcessResult> RunAsync(IEnumerable<string> args, TimeSpan? timeout = null, CancellationToken ct = default)
        => ProcessRunner.RunAsync(_adbPath, WithSerial(args), timeout ?? TimeSpan.FromSeconds(30), ct);

    public Task<ProcessResult> ShellAsync(string command, TimeSpan? timeout = null, CancellationToken ct = default)
        => RunAsync(["shell", command], timeout, ct);

    public Task<BinaryProcessResult> ExecOutBinaryAsync(string command, TimeSpan? timeout = null, CancellationToken ct = default)
        => ProcessRunner.RunBinaryAsync(_adbPath, WithSerial(["exec-out", command]), timeout ?? TimeSpan.FromSeconds(30), ct);

    private List<string> WithSerial(IEnumerable<string> args)
    {
        var list = new List<string>();
        if (!string.IsNullOrEmpty(Serial))
        {
            list.Add("-s");
            list.Add(Serial);
        }
        list.AddRange(args);
        return list;
    }
}

public static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(string exe, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct = default)
    {
        using var p = Create(exe, args);
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };

        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        var timedOut = !await WaitAsync(p, timeout, ct);
        if (!timedOut)
        {
            p.WaitForExit(); // flush async readers
        }
        return new ProcessResult(timedOut ? -1 : p.ExitCode, stdout.ToString(), stderr.ToString(), timedOut);
    }

    public static async Task<BinaryProcessResult> RunBinaryAsync(string exe, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct = default)
    {
        using var p = Create(exe, args);
        p.Start();
        using var ms = new MemoryStream();
        var copy = p.StandardOutput.BaseStream.CopyToAsync(ms, ct);
        var err = p.StandardError.ReadToEndAsync(ct);

        var timedOut = !await WaitAsync(p, timeout, ct);
        if (!timedOut)
        {
            await copy;
        }
        var stderr = timedOut ? string.Empty : await err;
        return new BinaryProcessResult(timedOut ? -1 : p.ExitCode, ms.ToArray(), stderr, timedOut);
    }

    /// <summary>Starts a long-running process (e.g. scrcpy) and returns it without waiting.</summary>
    public static Process StartDetached(string exe, IEnumerable<string> args)
    {
        var p = Create(exe, args);
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return p;
    }

    private static Process Create(string exe, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }
        return new Process { StartInfo = psi, EnableRaisingEvents = true };
    }

    private static async Task<bool> WaitAsync(Process p, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await p.WaitForExitAsync(cts.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { /* already exited */ }
            if (ct.IsCancellationRequested) throw;
            return false;
        }
    }
}
