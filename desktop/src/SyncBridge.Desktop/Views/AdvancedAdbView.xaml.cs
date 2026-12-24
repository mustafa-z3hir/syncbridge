using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using QRCoder;
using SyncBridge.Core.Adb;
using SyncBridge.Core.Device;
using SyncBridge.Core.Scrcpy;
using SyncBridge.Desktop.ViewModels;
using SyncBridge.Host;
using SyncBridge.Host.Protocol;

namespace SyncBridge.Desktop.Views;

/// <summary>
/// Wireless ADB pairing (USB-free) and scrcpy Mode A / Mode B launcher.
/// </summary>
public partial class AdvancedAdbView : System.Windows.Controls.UserControl
{
    private CancellationTokenSource? _qrCts;
    private string? _connectedAdbTarget;

    public AdvancedAdbView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += (_, _) => CancelQrPolling();
    }

    private DeviceViewModel? Vm => DataContext as DeviceViewModel;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is DeviceViewModel oldVm)
            oldVm.Session.StatusUpdated -= OnStatusUpdated;

        if (e.NewValue is DeviceViewModel newVm)
        {
            newVm.Session.StatusUpdated += OnStatusUpdated;
            UpdateAdbStatus(newVm.Session.LastStatus);
        }
    }

    private void OnStatusUpdated(DeviceSession sender, DeviceStatusDto status)
    {
        Dispatcher.InvokeAsync(() => UpdateAdbStatus(status));
    }

    private void UpdateAdbStatus(DeviceStatusDto? status)
    {
        var adb = status?.Adb;
        if (adb is null)
        {
            AdbStatusText.Text = "ADB Durumu: Bilinmiyor";
            return;
        }

        if (adb.WifiEnabled && !string.IsNullOrEmpty(adb.Ip) && adb.Port > 0)
        {
            _connectedAdbTarget = $"{adb.Ip}:{adb.Port}";
            AdbStatusText.Text = $"ADB Hazır: {_connectedAdbTarget}";
        }
        else if (adb.WifiEnabled)
        {
            AdbStatusText.Text = "Kablosuz ADB açık (port keşfediliyor...)";
        }
        else
        {
            AdbStatusText.Text = "Kablosuz ADB kapalı";
        }
    }

    private async void EnableAdb_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        await Vm.Session.AdbEnableAsync();
        PairLogText.Text = "Telefona adb_enable komutu gönderildi (WRITE_SECURE_SETTINGS ve Wi-Fi gerekir).";
    }

    private async void StartQrPair_Click(object sender, RoutedEventArgs e)
    {
        CancelQrPolling();
        var qr = WirelessAdbHelper.CreateQrPayload();
        RenderQr(qr.QrPayload);
        QrPanel.Visibility = Visibility.Visible;
        QrWaitStatusText.Text = "mDNS üzerinden telefon bekleniyor (2 dakika)...";
        PairLogText.Text = "";

        _qrCts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = _qrCts.Token;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var services = await WirelessAdbHelper.DiscoverMdnsAsync(ct: ct);
                var match = services.FirstOrDefault(s =>
                    s.ServiceType == "_adb-tls-pairing._tcp" &&
                    s.InstanceName.Equals(qr.ServiceName, StringComparison.Ordinal));

                if (match is not null)
                {
                    QrWaitStatusText.Text = $"Telefon bulundu ({match.IpAddress}:{match.Port}), eşleştiriliyor...";
                    var pairRes = await WirelessAdbHelper.PairAsync(match.IpAddress, match.Port, qr.Password, ct: ct);
                    if (!pairRes.Success)
                    {
                        PairLogText.Text = "Eşleştirme başarısız: " + (pairRes.StdErr + " " + pairRes.StdOut).Trim();
                        QrPanel.Visibility = Visibility.Collapsed;
                        return;
                    }

                    await ConnectAndGrantAfterPairAsync(match.IpAddress, ct);
                    QrPanel.Visibility = Visibility.Collapsed;
                    return;
                }

                await Task.Delay(1500, ct);
            }
        }
        catch (OperationCanceledException)
        {
            QrWaitStatusText.Text = "QR eşleştirme zaman aşımına uğradı veya iptal edildi.";
        }
    }

    private void CancelQrPair_Click(object sender, RoutedEventArgs e)
    {
        CancelQrPolling();
        QrPanel.Visibility = Visibility.Collapsed;
    }

    private void CancelQrPolling()
    {
        _qrCts?.Cancel();
        _qrCts?.Dispose();
        _qrCts = null;
    }

    private async void ManualPair_Click(object sender, RoutedEventArgs e)
    {
        var ipPort = ManualIpPortBox.Text.Trim();
        var code = ManualCodeBox.Text.Trim();
        var parts = ipPort.Split(':', 2);
        if (parts.Length != 2 || !int.TryParse(parts[1], out var port) || string.IsNullOrEmpty(code))
        {
            PairLogText.Text = "Geçerli bir IP:Port ve 6 haneli eşleştirme kodu girin.";
            return;
        }

        PairLogText.Text = "Eşleştiriliyor...";
        var res = await WirelessAdbHelper.PairAsync(parts[0], port, code);
        if (!res.Success)
        {
            PairLogText.Text = "Eşleştirme hatası: " + (res.StdErr + " " + res.StdOut).Trim();
            return;
        }

        await ConnectAndGrantAfterPairAsync(parts[0], CancellationToken.None);
    }

    private async Task ConnectAndGrantAfterPairAsync(string ip, CancellationToken ct)
    {
        var services = await WirelessAdbHelper.DiscoverMdnsAsync(ct: ct);
        var connectSvc = services.FirstOrDefault(s =>
            s.ServiceType == "_adb-tls-connect._tcp" &&
            s.IpAddress == ip);

        var port = connectSvc?.Port ?? Vm?.Session.LastStatus?.Adb?.Port ?? 0;
        if (port <= 0)
        {
            PairLogText.Text = "Eşleştirme başarılı! Şimdi telefonda 'Kablosuz hata ayıklama' anahtarını açık tutun veya ADB'yi Aç'a basın.";
            return;
        }

        var connRes = await WirelessAdbHelper.ConnectAsync(ip, port, ct: ct);
        if (!connRes.Success)
        {
            PairLogText.Text = $"Eşleştirildi ama bağlanılamadı ({ip}:{port}): {connRes.StdErr}";
            return;
        }

        _connectedAdbTarget = $"{ip}:{port}";
        AdbStatusText.Text = $"ADB Bağlı: {_connectedAdbTarget}";

        var grant = await WirelessAdbHelper.GrantWriteSecureSettingsAsync(_connectedAdbTarget, ct: ct);
        PairLogText.Text = grant.Success
            ? $"ADB bağlandı ({_connectedAdbTarget}) ve WRITE_SECURE_SETTINGS izni verildi!"
            : $"ADB bağlandı ({_connectedAdbTarget}), ancak izin verilemedi: {grant.StdErr.Trim()}";
    }

    private async void LoadApps_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        ScrcpyStatusText.Text = "Uygulama listesi alınıyor...";
        var res = await Vm.Session.ListAppsAsync();
        var apps = res.Items;
        AppCombo.ItemsSource = apps;
        if (apps.Count > 0) AppCombo.SelectedIndex = 0;
        ScrcpyStatusText.Text = $"{apps.Count} uygulama yüklendi.";
    }

    private async void LaunchMirror_Click(object sender, RoutedEventArgs e)
        => await LaunchScrcpyAsync(ScreenMode.MirrorPhysical, turnScreenOff: false, startApp: null);

    private async void LaunchScreenOff_Click(object sender, RoutedEventArgs e)
        => await LaunchScrcpyAsync(ScreenMode.MirrorPhysical, turnScreenOff: true, startApp: null);

    private async void LaunchVirtualApp_Click(object sender, RoutedEventArgs e)
    {
        var app = AppCombo.SelectedItem as AppItemDto;
        if (app is null)
        {
            ScrcpyStatusText.Text = "Önce 'Uygulamaları Yükle'ye tıklayıp bir uygulama seçin.";
            return;
        }
        await LaunchScrcpyAsync(ScreenMode.VirtualDisplay, turnScreenOff: false, startApp: app.Pkg);
    }

    private async void QuickInstagram_Click(object sender, RoutedEventArgs e)
        => await LaunchScrcpyAsync(ScreenMode.VirtualDisplay, turnScreenOff: false, startApp: "com.instagram.android");

    private async void QuickWhatsApp_Click(object sender, RoutedEventArgs e)
        => await LaunchScrcpyAsync(ScreenMode.VirtualDisplay, turnScreenOff: false, startApp: "com.whatsapp");

    private async void QuickTelegram_Click(object sender, RoutedEventArgs e)
        => await LaunchScrcpyAsync(ScreenMode.VirtualDisplay, turnScreenOff: false, startApp: "org.telegram.messenger");

    private async Task LaunchScrcpyAsync(ScreenMode mode, bool turnScreenOff, string? startApp)
    {
        var target = await ResolveAdbTargetAsync();
        if (target is null)
        {
            ScrcpyStatusText.Text = "Bağlı ADB hedefi bulunamadı. Önce yukarıdan kablosuz ADB eşleştirin.";
            return;
        }

        var parts = target.Split(':', 2);
        var conn = await WirelessAdbHelper.ConnectAsync(parts[0], int.Parse(parts[1]));
        if (!conn.Success)
        {
            ScrcpyStatusText.Text = $"ADB bağlantısı kurulamadı ({target}): {conn.StdErr.Trim()}";
            return;
        }

        var rec = Vm?.Session.Record;
        var profile = new DeviceProfile
        {
            Serial = target,
            Manufacturer = rec?.Manufacturer ?? "",
            Brand = rec?.Manufacturer ?? "",
            Model = rec?.Model ?? "",
            Device = "",
            AndroidRelease = rec?.Android ?? "",
            SdkLevel = rec?.Sdk ?? 34,
            OemUi = OemDetector.Detect(new Dictionary<string, string>
            {
                ["ro.product.manufacturer"] = rec?.Manufacturer ?? ""
            }).Ui,
        };

        var opts = ScrcpyCommandBuilder.DefaultsFor(profile, mode, remoteLink: false) with
        {
            TurnScreenOff = turnScreenOff,
            StartApp = startApp,
            NoAudio = AudioCheck.IsChecked != true,
            NoVdDestroyContent = KeepOnCloseCheck.IsChecked == true,
            WindowTitle = startApp is not null ? $"SyncBridge Mod A — {startApp}" : $"SyncBridge — {profile.Model}",
        };

        if (mode == ScreenMode.VirtualDisplay &&
            VdPresetCombo.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            tag.Split(',') is [var ws, var hs, var ds] &&
            int.TryParse(ws, out var vw) &&
            int.TryParse(hs, out var vh) &&
            int.TryParse(ds, out var vdpi))
        {
            opts = opts with { VirtualWidth = vw, VirtualHeight = vh, VirtualDpi = vdpi };
        }

        var args = ScrcpyCommandBuilder.Build(target, opts, OemDetector.QuirksFor(profile.OemUi));
        try
        {
            ProcessRunner.StartDetached("scrcpy", args);
            ScrcpyStatusText.Text = $"scrcpy başlatıldı: scrcpy {string.Join(' ', args)}";
        }
        catch (Exception ex)
        {
            ScrcpyStatusText.Text = "scrcpy başlatılamadı (PATH'te scrcpy kurulu olduğundan emin olun): " + ex.Message;
        }
    }

    private async Task<string?> ResolveAdbTargetAsync()
    {
        if (!string.IsNullOrEmpty(_connectedAdbTarget))
            return _connectedAdbTarget;

        var adb = Vm?.Session.LastStatus?.Adb;
        if (adb is not null && !string.IsNullOrEmpty(adb.Ip) && adb.Port > 0)
            return $"{adb.Ip}:{adb.Port}";

        var services = await WirelessAdbHelper.DiscoverMdnsAsync();
        var connect = services.FirstOrDefault(s => s.ServiceType == "_adb-tls-connect._tcp");
        return connect is not null ? $"{connect.IpAddress}:{connect.Port}" : null;
    }

    private void RenderQr(string payload)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data);
        using var ms = new MemoryStream(png.GetGraphic(8));
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        AdbQrImage.Source = bmp;
    }
}
