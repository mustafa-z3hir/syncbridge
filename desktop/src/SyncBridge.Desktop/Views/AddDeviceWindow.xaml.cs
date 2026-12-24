using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QRCoder;
using SyncBridge.Host;

namespace SyncBridge.Desktop.Views;

public partial class AddDeviceWindow : Window
{
    private readonly SyncBridgeServer _server;
    private readonly PairingService _pairingService;
    private readonly PairingTokenInfo _tokenInfo;
    private readonly DispatcherTimer _timer;

    public AddDeviceWindow(SyncBridgeServer server, PairingService pairingService)
    {
        InitializeComponent();
        _server = server;
        _pairingService = pairingService;
        _tokenInfo = _pairingService.CreateToken();

        var hosts = AddressProvider.GetCandidateHosts(_server.Settings.ExtraAddress);
        AddressCombo.ItemsSource = hosts;
        if (hosts.Count > 0)
            AddressCombo.SelectedIndex = 0;

        UpdateLinkAndQr();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => UpdateCountdown();
        _timer.Start();
        UpdateCountdown();

        _server.DevicePaired += OnDevicePaired;
        Closed += (_, _) =>
        {
            _timer.Stop();
            _server.DevicePaired -= OnDevicePaired;
            _pairingService.CancelToken(_tokenInfo.Token);
        };
    }

    private void OnDevicePaired(DeviceSession session)
    {
        Dispatcher.InvokeAsync(() =>
        {
            _timer.Stop();
            System.Windows.MessageBox.Show(
                $"'{session.Record.Name}' başarıyla eşleştirildi!",
                "Eşleştirme Tamamlandı",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Close();
        });
    }

    private void AddressCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateLinkAndQr();
    }

    private void UpdateLinkAndQr()
    {
        var selectedHost = AddressCombo.SelectedItem as string;
        var url = _server.BuildPairingUrl(_tokenInfo.Token, selectedHost);
        LinkBox.Text = url;

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        var pngQr = new PngByteQRCode(data);
        var bytes = pngQr.GetGraphic(10);

        using var ms = new MemoryStream(bytes);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        QrImage.Source = bmp;
    }

    private void UpdateCountdown()
    {
        var remaining = _tokenInfo.ExpiresAt - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            CountdownText.Text = "Süresi doldu";
            _timer.Stop();
        }
        else
        {
            CountdownText.Text = $"Kalan süre: {(int)remaining.TotalMinutes:D2}:{remaining.Seconds:D2}";
        }
    }

    private void CopyLink_Click(object sender, RoutedEventArgs e)
    {
        System.Windows.Clipboard.SetText(LinkBox.Text);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
