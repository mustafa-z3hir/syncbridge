using System.Diagnostics;

namespace SyncBridge.Host;

public static class FirewallHelper
{
    public static bool AddPrivateFirewallRules(int httpPort, int wssPort, out string? error)
    {
        error = null;
        try
        {
            var args = $"/c netsh advfirewall firewall add rule name=\"SyncBridge HTTP ({httpPort})\" dir=in action=allow protocol=TCP localport={httpPort} profile=private && " +
                       $"netsh advfirewall firewall add rule name=\"SyncBridge WSS ({wssPort})\" dir=in action=allow protocol=TCP localport={wssPort} profile=private";

            var psi = new ProcessStartInfo("cmd.exe", args)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                error = "İşlem başlatılamadı.";
                return false;
            }

            proc.WaitForExit(15_000);
            if (proc.ExitCode != 0)
            {
                error = $"netsh çıkış kodu: {proc.ExitCode}";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
