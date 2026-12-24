using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace SyncBridge.Host;

/// <summary>
/// Discovers candidate IPv4 host addresses ordered by LAN private ranges,
/// Tailscale CGNAT (100.64.0.0/10), other non-virtual IPv4, and user-configured extra address.
/// </summary>
public static class AddressProvider
{
    private static readonly string[] VirtualAdapterHints =
    [
        "vethernet",
        "wsl",
        "virtualbox",
        "vmware",
        "hyper-v",
        "docker",
        "npcap",
        "vbox"
    ];

    public static IReadOnlyList<string> GetCandidateHosts(string? extraAddress = null)
    {
        var lan = new List<string>();
        var tailscale = new List<string>();
        var other = new List<string>();

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
                continue;
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            var nameAndDesc = $"{nic.Name} {nic.Description}".ToLowerInvariant();
            var isTailscaleAdapter = nameAndDesc.Contains("tailscale");
            var isVirtual = !isTailscaleAdapter && VirtualAdapterHints.Any(h => nameAndDesc.Contains(h));

            IPInterfaceProperties ipProps;
            try
            {
                ipProps = nic.GetIPProperties();
            }
            catch
            {
                continue;
            }

            foreach (var ua in ipProps.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork)
                    continue;

                var ip = ua.Address;
                if (IPAddress.IsLoopback(ip) || IsLinkLocal(ip))
                    continue;

                var ipStr = ip.ToString();
                if (IsTailscaleCgnat(ip))
                {
                    tailscale.Add(ipStr);
                }
                else if (isVirtual)
                {
                    continue;
                }
                else if (IsPrivateLan(ip))
                {
                    lan.Add(ipStr);
                }
                else if (nic.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                {
                    other.Add(ipStr);
                }
            }
        }

        var result = new List<string>();
        AddDistinct(result, lan);
        AddDistinct(result, tailscale);
        AddDistinct(result, other);

        if (!string.IsNullOrWhiteSpace(extraAddress))
        {
            var trimmed = extraAddress.Trim();
            if (!result.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                result.Add(trimmed);
        }

        if (result.Count == 0)
            result.Add("127.0.0.1");

        return result;
    }

    public static IReadOnlyList<string> GetCandidateHostPorts(int wssPort, string? extraAddress = null)
    {
        return GetCandidateHosts(extraAddress)
            .Select(h => h.Contains(':') ? h : $"{h}:{wssPort}")
            .ToList();
    }

    public static bool IsPrivateLan(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return b.Length == 4 && (
            b[0] == 10 ||
            (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
            (b[0] == 192 && b[1] == 168));
    }

    public static bool IsTailscaleCgnat(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return b.Length == 4 && b[0] == 100 && b[1] >= 64 && b[1] <= 127;
    }

    public static bool IsLinkLocal(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return b.Length == 4 && b[0] == 169 && b[1] == 254;
    }

    private static void AddDistinct(List<string> target, List<string> source)
    {
        foreach (var item in source)
        {
            if (!target.Contains(item, StringComparer.OrdinalIgnoreCase))
                target.Add(item);
        }
    }
}
