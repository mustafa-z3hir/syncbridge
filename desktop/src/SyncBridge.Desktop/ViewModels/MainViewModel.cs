using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyncBridge.Host;
using SyncBridge.Host.Protocol;

namespace SyncBridge.Desktop.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly SyncBridgeServer _server;
    private readonly DeviceRepository _repository;
    private readonly PairingService _pairingService;
    private readonly Dispatcher _dispatcher;

    public MainViewModel(
        SyncBridgeServer server,
        DeviceRepository repository,
        PairingService pairingService,
        Dispatcher dispatcher)
    {
        _server = server;
        _repository = repository;
        _pairingService = pairingService;
        _dispatcher = dispatcher;

        _minimizeToTray = _repository.GetOrCreateSettings().MinimizeToTray;

        foreach (var session in _server.Sessions)
        {
            AddOrUpdateSession(session);
        }

        SelectedDevice = Devices.FirstOrDefault();

        _server.DevicePaired += session => _dispatcher.InvokeAsync(() =>
        {
            var vm = AddOrUpdateSession(session);
            SelectedDevice = vm;
        });

        _server.DeviceUnpaired += session => _dispatcher.InvokeAsync(() =>
        {
            var existing = Devices.FirstOrDefault(d => d.DeviceId == session.DeviceId);
            if (existing is not null)
                Devices.Remove(existing);
            if (SelectedDevice == existing)
                SelectedDevice = Devices.FirstOrDefault();
        });
    }

    public ObservableCollection<DeviceViewModel> Devices { get; } = [];

    [ObservableProperty]
    private DeviceViewModel? _selectedDevice;

    [ObservableProperty]
    private bool _minimizeToTray;

    public event Action<string, string>? TrayBalloonRequested;
    public event Action? OpenAddDeviceRequested;
    public event Action? OpenSettingsRequested;

    partial void OnMinimizeToTrayChanged(bool value)
    {
        var s = _repository.GetOrCreateSettings();
        _repository.SaveSettings(s with { MinimizeToTray = value });
    }

    private DeviceViewModel AddOrUpdateSession(DeviceSession session)
    {
        var existing = Devices.FirstOrDefault(d => d.DeviceId == session.DeviceId);
        if (existing is not null)
            return existing;

        var vm = new DeviceViewModel(session, _dispatcher);
        vm.NewNotificationForTray += (dev, notif) =>
        {
            TrayBalloonRequested?.Invoke($"{dev.Name} • {notif.App}", $"{notif.Title}: {notif.Text}");
        };
        vm.DeviceRemoved += dev =>
        {
            Devices.Remove(dev);
            if (SelectedDevice == dev)
                SelectedDevice = Devices.FirstOrDefault();
        };
        Devices.Add(vm);
        return vm;
    }

    [RelayCommand]
    private void OpenAddDevice()
    {
        OpenAddDeviceRequested?.Invoke();
    }

    [RelayCommand]
    private void OpenSettings()
    {
        OpenSettingsRequested?.Invoke();
    }

    [RelayCommand]
    private void AddFirewallRule()
    {
        var s = _server.Settings;
        var ok = FirewallHelper.AddPrivateFirewallRules(_server.ActualHttpPort > 0 ? _server.ActualHttpPort : s.HttpPort,
            _server.ActualWssPort > 0 ? _server.ActualWssPort : s.WssPort,
            out var err);

        if (ok)
        {
            System.Windows.MessageBox.Show(
                "Özel ağlar için Windows Güvenlik Duvarı kuralları başarıyla eklendi.",
                "SyncBridge",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        else
        {
            System.Windows.MessageBox.Show(
                $"Güvenlik duvarı kuralı eklenemedi: {err}",
                "SyncBridge",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }
}
