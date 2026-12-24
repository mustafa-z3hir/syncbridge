using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace SyncBridge.Core.Adb;

public sealed record AdbMdnsService(string InstanceName, string ServiceType, string IpAddress, int Port);

public sealed record WirelessPairingQr(string ServiceName, string Password, string QrPayload);

/// <summary>
/// Helpers for USB-free Android 11+ Wireless Debugging pairing via QR code or pairing code,
/// plus parsing <c>adb mdns services</c> output.
/// </summary>
public static partial class WirelessAdbHelper
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";

    /// <summary>
    /// Creates an Android Studio-compatible Wireless Debugging QR payload:
    /// <c>WIFI:T:ADB;S:&lt;serviceName&gt;;P:&lt;password&gt;;;</c>
    /// </summary>
    public static WirelessPairingQr CreateQrPayload()
    {
        var serviceName = "studio-" + RandomToken(10);
        var password = RandomToken(12);
        var payload = $"WIFI:T:ADB;S:{serviceName};P:{password};;";
        return new WirelessPairingQr(serviceName, password, payload);
    }

    // Example line from `adb mdns services`:
    // adb-R58X00TEST-abc123._adb-tls-connect._tcp.    192.168.1.25:41235
    // studio-XYZ._adb-tls-pairing._tcp.               192.168.1.25:37111
    [GeneratedRegex(@"^(?<name>\S+)\.(?<type>_adb-tls-(?:pairing|connect)\._tcp)\.\s+(?<ip>\d{1,3}(?:\.\d{1,3}){3}):(?<port>\d+)\s*$")]
    private static partial Regex MdnsLine();

    public static List<AdbMdnsService> ParseMdnsServices(string output)
    {
        var list = new List<AdbMdnsService>();
        foreach (var raw in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var m = MdnsLine().Match(raw.Trim());
            if (!m.Success) continue;
            if (int.TryParse(m.Groups["port"].Value, out var port))
            {
                list.Add(new AdbMdnsService(
                    m.Groups["name"].Value,
                    m.Groups["type"].Value,
                    m.Groups["ip"].Value,
                    port));
            }
        }
        return list;
    }

    public static async Task<IReadOnlyList<AdbMdnsService>> DiscoverMdnsAsync(
        string adbPath = "adb",
        CancellationToken ct = default)
    {
        var res = await ProcessRunner.RunAsync(adbPath, ["mdns", "services"], TimeSpan.FromSeconds(5), ct);
        if (!res.Success) return [];
        return ParseMdnsServices(res.StdOut);
    }

    public static async Task<ProcessResult> PairAsync(
        string ip,
        int port,
        string pairingCode,
        string adbPath = "adb",
        CancellationToken ct = default)
        => await ProcessRunner.RunAsync(adbPath, ["pair", $"{ip}:{port}", pairingCode], TimeSpan.FromSeconds(15), ct);

    public static async Task<ProcessResult> ConnectAsync(
        string ip,
        int port,
        string adbPath = "adb",
        CancellationToken ct = default)
        => await ProcessRunner.RunAsync(adbPath, ["connect", $"{ip}:{port}"], TimeSpan.FromSeconds(10), ct);

    public static async Task<ProcessResult> GrantWriteSecureSettingsAsync(
        string serial,
        string packageName = "dev.syncbridge.agent",
        string adbPath = "adb",
        CancellationToken ct = default)
        => await new AdbClient(adbPath, serial).ShellAsync(
            $"pm grant {packageName} android.permission.WRITE_SECURE_SETTINGS",
            TimeSpan.FromSeconds(10),
            ct);

    private static string RandomToken(int length)
    {
        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }
        return new string(chars);
    }
}
