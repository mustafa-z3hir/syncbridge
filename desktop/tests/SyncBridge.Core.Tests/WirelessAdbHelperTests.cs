using SyncBridge.Core.Adb;

namespace SyncBridge.Core.Tests;

public class WirelessAdbHelperTests
{
    [Fact]
    public void CreateQrPayload_matches_android_studio_format()
    {
        var qr = WirelessAdbHelper.CreateQrPayload();
        Assert.StartsWith("studio-", qr.ServiceName);
        Assert.Equal(12, qr.Password.Length);
        Assert.Equal($"WIFI:T:ADB;S:{qr.ServiceName};P:{qr.Password};;", qr.QrPayload);
    }

    [Fact]
    public void ParseMdnsServices_parses_pairing_and_connect_entries()
    {
        const string output = """
            List of discovered mdns services
            studio-ABC123._adb-tls-pairing._tcp.    192.168.1.42:37891
            adb-R58X00TEST-xyz._adb-tls-connect._tcp.   192.168.1.42:41235
            some-other._http._tcp.                  192.168.1.1:80
            """;

        var services = WirelessAdbHelper.ParseMdnsServices(output);
        Assert.Equal(2, services.Count);
        Assert.Contains(services, s => s.ServiceType == "_adb-tls-pairing._tcp" && s.InstanceName == "studio-ABC123" && s.Port == 37891);
        Assert.Contains(services, s => s.ServiceType == "_adb-tls-connect._tcp" && s.IpAddress == "192.168.1.42" && s.Port == 41235);
    }
}
