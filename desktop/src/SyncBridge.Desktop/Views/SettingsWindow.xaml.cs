using System.Windows;
using Microsoft.Win32;
using SyncBridge.Host;

namespace SyncBridge.Desktop.Views;

public partial class SettingsWindow : Window
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRunName = "SyncBridge";

    private readonly DeviceRepository _repository;
    private readonly HostSettings _current;

    public SettingsWindow(DeviceRepository repository, SyncBridgeServer server)
    {
        InitializeComponent();
        _repository = repository;
        _current = _repository.GetOrCreateSettings();

        PcNameBox.Text = _current.PcName;
        ExtraAddressBox.Text = _current.ExtraAddress ?? "";
        StartupCheck.IsChecked = IsStartupEnabled();

        InfoText.Text = $"HTTP Port: {server.ActualHttpPort} • WSS Port: {server.ActualWssPort}\n" +
                        $"Sertifika Parmak İzi: {server.FingerprintHex[..16]}...";
    }

    private static bool IsStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(AppRunName) is string s && !string.IsNullOrEmpty(s);
        }
        catch
        {
            return false;
        }
    }

    private static void SetStartupEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null) return;
            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                    key.SetValue(AppRunName, $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue(AppRunName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Ignore registry permission errors
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var pcName = string.IsNullOrWhiteSpace(PcNameBox.Text) ? Environment.MachineName : PcNameBox.Text.Trim();
        var extra = string.IsNullOrWhiteSpace(ExtraAddressBox.Text) ? "" : ExtraAddressBox.Text.Trim();

        _repository.SaveSettings(_current with
        {
            PcName = pcName,
            ExtraAddress = extra,
        });

        SetStartupEnabled(StartupCheck.IsChecked == true);
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
