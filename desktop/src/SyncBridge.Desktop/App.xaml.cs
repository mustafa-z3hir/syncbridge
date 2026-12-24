using System.Drawing;
using System.Windows;
using SyncBridge.Desktop.ViewModels;
using SyncBridge.Desktop.Views;
using SyncBridge.Host;

namespace SyncBridge.Desktop;

public partial class App : System.Windows.Application
{
    private CertificateStore? _certStore;
    private DeviceRepository? _repository;
    private PairingService? _pairingService;
    private SyncBridgeServer? _server;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private MainWindow? _mainWindow;
    private bool _isExiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            LogError("DispatcherUnhandledException", args.Exception);
        };

        try
        {
            _certStore = new CertificateStore();
            _repository = new DeviceRepository();
            _pairingService = new PairingService();
            var settings = _repository.GetOrCreateSettings();

            _server = new SyncBridgeServer(
                _certStore,
                _repository,
                _pairingService,
                options: new SyncBridgeServerOptions
                {
                    HttpPort = settings.HttpPort,
                    WssPort = settings.WssPort,
                    ApkPathOverride = settings.ApkPath
                });

            await _server.StartAsync();

            var vm = new MainViewModel(_server, _repository, _pairingService, Dispatcher);
            vm.OpenAddDeviceRequested += () =>
            {
                var dlg = new AddDeviceWindow(_server, _pairingService)
                {
                    Owner = _mainWindow
                };
                dlg.ShowDialog();
            };
            vm.OpenSettingsRequested += () =>
            {
                var dlg = new SettingsWindow(_repository, _server)
                {
                    Owner = _mainWindow
                };
                dlg.ShowDialog();
            };
            vm.TrayBalloonRequested += (title, body) =>
            {
                _trayIcon?.ShowBalloonTip(4000, title, body, System.Windows.Forms.ToolTipIcon.Info);
            };

            _mainWindow = new MainWindow(vm);
            _mainWindow.Closing += (_, args) =>
            {
                if (!_isExiting && vm.MinimizeToTray)
                {
                    args.Cancel = true;
                    _mainWindow.Hide();
                }
            };

            SetupTrayIcon();
            _mainWindow.Show();
            _mainWindow.Activate();
        }
        catch (Exception ex)
        {
            LogError("StartupException", ex);
            System.Windows.MessageBox.Show(
                $"SyncBridge başlatılamadı:\n{ex.Message}",
                "SyncBridge Hatası",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static void LogError(string kind, Exception ex)
    {
        try
        {
            var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SyncBridge");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(dir, "error.log"),
                $"[{DateTime.Now:O}] {kind}: {ex}\n\n");
        }
        catch { }
    }

    private void SetupTrayIcon()
    {
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "SyncBridge",
            Visible = true
        };

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Aç", null, (_, _) => ShowMainWindow());
        menu.Items.Add("Çıkış", null, (_, _) => ExitApplication());
        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => ShowMainWindow();
    }

    private void ShowMainWindow()
    {
        if (_mainWindow is null) return;
        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
    }

    private void ExitApplication()
    {
        _isExiting = true;
        Shutdown();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }

        if (_server is not null)
            await _server.DisposeAsync();
        _certStore?.Dispose();

        base.OnExit(e);
    }
}
