using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyncBridge.Core.Adb;
using SyncBridge.Core.Device;
using SyncBridge.Core.Scrcpy;
using SyncBridge.Host;
using SyncBridge.Host.Protocol;

namespace SyncBridge.Desktop.ViewModels;

public sealed partial class NotificationItemViewModel : ObservableObject
{
    private readonly DeviceSession _session;

    public NotificationItemViewModel(NotificationDto dto, DeviceSession session)
    {
        Dto = dto;
        _session = session;
        TimeText = DateTimeOffset.FromUnixTimeMilliseconds(dto.Time).LocalDateTime.ToString("HH:mm");
        ReplyAction = dto.Actions.FirstOrDefault(a => a.Reply);
        HasReply = ReplyAction is not null;
        OtherActions = dto.Actions.Where(a => !a.Reply).ToList();

        if (!string.IsNullOrEmpty(dto.Icon))
        {
            try
            {
                var bytes = Convert.FromBase64String(dto.Icon);
                IconImage = DecodeFrozenBitmap(bytes);
            }
            catch { }
        }
    }

    public NotificationDto Dto { get; }
    public string Key => Dto.Key;
    public string App => Dto.App;
    public string Title => Dto.Title;
    public string Text => Dto.Text;
    public string TimeText { get; }
    public BitmapSource? IconImage { get; }
    public NotificationActionDto? ReplyAction { get; }
    public bool HasReply { get; }
    public IReadOnlyList<NotificationActionDto> OtherActions { get; }

    [ObservableProperty]
    private string _replyText = "";

    [RelayCommand]
    private async Task SendReplyAsync()
    {
        if (ReplyAction is null || string.IsNullOrWhiteSpace(ReplyText))
            return;

        var text = ReplyText.Trim();
        ReplyText = "";
        await _session.ReplyNotificationAsync(Key, ReplyAction.I, text);
    }

    [RelayCommand]
    private async Task TriggerActionAsync(int actionIndex)
    {
        await _session.ActionNotificationAsync(Key, actionIndex);
    }

    [RelayCommand]
    private async Task DismissAsync()
    {
        await _session.DismissNotificationAsync(Key);
    }

    internal static BitmapSource? DecodeFrozenBitmap(byte[] bytes)
    {
        if (bytes.Length == 0)
            return null;

        using var ms = new MemoryStream(bytes);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}

public sealed partial class FileItemViewModel : ObservableObject
{
    public FileItemViewModel(FileItemDto dto, string root)
    {
        Dto = dto;
        Root = root;
        SizeText = FormatSize(dto.Size);
        ModifiedText = DateTimeOffset.FromUnixTimeMilliseconds(dto.Modified).LocalDateTime.ToString("dd.MM.yyyy HH:mm");
    }

    public FileItemDto Dto { get; }
    public string Root { get; }
    public long ItemId => Dto.ItemId;
    public string Name => Dto.Name;
    public string SizeText { get; }
    public string ModifiedText { get; }

    [ObservableProperty]
    private BitmapSource? _thumbnail;

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F1} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }
}

public sealed record FileRootOption(string Label, string RootKey);
public sealed record ScreenQualityPreset(string Label, int MaxSize, int Fps, int Quality);

public sealed partial class DeviceViewModel : ObservableObject
{
    private readonly DeviceSession _session;
    private readonly Dispatcher _dispatcher;
    private readonly StringBuilder _textBatch = new();
    private readonly DispatcherTimer _textBatchTimer;

    public static IReadOnlyList<ScreenQualityPreset> QualityPresets { get; } =
    [
        new("Düşük (720p, 8 fps)", 720, 8, 45),
        new("Orta (1280p, 12 fps)", 1280, 12, 60),
        new("Yüksek (1920p, 20 fps)", 1920, 20, 80)
    ];

    public static IReadOnlyList<FileRootOption> FileRoots { get; } =
    [
        new("Fotoğraflar", "images"),
        new("Videolar", "videos"),
        new("Müzik", "audio"),
        new("İndirilenler", "downloads")
    ];

    public DeviceViewModel(DeviceSession session, Dispatcher dispatcher)
    {
        _session = session;
        _dispatcher = dispatcher;

        _textBatchTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(40)
        };
        _textBatchTimer.Tick += async (_, _) =>
        {
            _textBatchTimer.Stop();
            if (_textBatch.Length == 0) return;
            var str = _textBatch.ToString();
            _textBatch.Clear();
            await _session.TextAsync(str);
        };

        _selectedQuality = QualityPresets[1];
        _selectedFileRoot = FileRoots[0];

        WireEvents();
        RefreshFromRecord();
    }

    public DeviceSession Session => _session;
    public string DeviceId => _session.DeviceId;

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _model = "";
    [ObservableProperty] private string _androidInfo = "";
    [ObservableProperty] private bool _isOnline;
    [ObservableProperty] private string _batteryText = "—";
    [ObservableProperty] private string _networkText = "—";
    [ObservableProperty] private string _lastSeenText = "—";
    [ObservableProperty] private string _screenState = "idle";
    [ObservableProperty] private bool _isAwaitingConsent;
    [ObservableProperty] private bool _isStreaming;
    [ObservableProperty] private bool _isInputUnavailable;
    [ObservableProperty] private bool _isAdbReady;
    [ObservableProperty] private string _urlToOpen = "";
    [ObservableProperty] private BitmapSource? _screenBitmap;
    [ObservableProperty] private ScreenQualityPreset _selectedQuality;
    [ObservableProperty] private FileRootOption _selectedFileRoot;
    [ObservableProperty] private FileItemViewModel? _selectedFile;
    [ObservableProperty] private int _fileOffset;
    [ObservableProperty] private int _fileTotal;
    [ObservableProperty] private string _fileStatusText = "";
    [ObservableProperty] private double _transferProgress;
    [ObservableProperty] private bool _isTransferring;

    // Permissions
    [ObservableProperty] private bool _permNotifications;
    [ObservableProperty] private bool _permAccessibility;
    [ObservableProperty] private bool _permBatteryUnrestricted;
    [ObservableProperty] private bool _permMedia;
    [ObservableProperty] private bool _permPostNotifications;
    [ObservableProperty] private bool _permOverlay;
    [ObservableProperty] private bool _permWriteSecureSettings;

    public ObservableCollection<NotificationItemViewModel> Notifications { get; } = [];
    public ObservableCollection<FileItemViewModel> Files { get; } = [];

    public event Action<DeviceViewModel, NotificationDto>? NewNotificationForTray;
    public event Action<DeviceViewModel>? DeviceRemoved;

    partial void OnSelectedQualityChanged(ScreenQualityPreset value)
    {
        if (IsStreaming && IsOnline)
        {
            _ = _session.ConfigureScreenAsync(value.MaxSize, value.Fps, value.Quality);
        }
    }

    partial void OnSelectedFileRootChanged(FileRootOption value)
    {
        FileOffset = 0;
        if (IsOnline)
            _ = LoadFilesAsync();
    }

    private void WireEvents()
    {
        _session.ConnectionChanged += (_, online) => _dispatcher.InvokeAsync(() =>
        {
            IsOnline = online;
            if (!online)
            {
                IsStreaming = false;
                IsAwaitingConsent = false;
                ScreenState = "idle";
            }
            RefreshFromRecord();
        });

        _session.StatusUpdated += (_, status) => _dispatcher.InvokeAsync(() => ApplyStatus(status));

        _session.NotificationSnapshot += (_, items) => _dispatcher.InvokeAsync(() =>
        {
            Notifications.Clear();
            foreach (var n in items.OrderByDescending(x => x.Time))
                Notifications.Add(new NotificationItemViewModel(n, _session));
        });

        _session.NotificationPosted += (_, notif) => _dispatcher.InvokeAsync(() =>
        {
            var existing = Notifications.FirstOrDefault(x => x.Key == notif.Key);
            if (existing is not null)
                Notifications.Remove(existing);

            Notifications.Insert(0, new NotificationItemViewModel(notif, _session));
            NewNotificationForTray?.Invoke(this, notif);
        });

        _session.NotificationRemoved += (_, key) => _dispatcher.InvokeAsync(() =>
        {
            var existing = Notifications.FirstOrDefault(x => x.Key == key);
            if (existing is not null)
                Notifications.Remove(existing);
        });

        _session.ScreenFrameReceived += (_, jpeg) =>
        {
            try
            {
                var bmp = NotificationItemViewModel.DecodeFrozenBitmap(jpeg);
                if (bmp is not null)
                {
                    _dispatcher.InvokeAsync(() =>
                    {
                        ScreenBitmap = bmp;
                        IsStreaming = true;
                        IsAwaitingConsent = false;
                    }, DispatcherPriority.Render);
                }
            }
            catch { }
        };

        _session.InputUnavailable += (_, _) => _dispatcher.InvokeAsync(() =>
        {
            IsInputUnavailable = true;
        });

        _session.Unpaired += _ => _dispatcher.InvokeAsync(() =>
        {
            DeviceRemoved?.Invoke(this);
        });
    }

    private void RefreshFromRecord()
    {
        var r = _session.Record;
        Name = string.IsNullOrWhiteSpace(r.Name) ? r.Model : r.Name;
        Model = $"{r.Manufacturer} {r.Model}".Trim();
        AndroidInfo = $"Android {r.Android} (SDK {r.Sdk})";
        IsOnline = _session.IsOnline;
        LastSeenText = r.LastSeen > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(r.LastSeen).LocalDateTime.ToString("dd.MM.yyyy HH:mm:ss")
            : "—";
    }

    private void ApplyStatus(DeviceStatusDto s)
    {
        BatteryText = s.Charging ? $"%{s.Battery} (Şarj oluyor)" : $"%{s.Battery}";
        NetworkText = s.Network switch
        {
            "wifi" => "Wi-Fi",
            "cellular" => "Hücresel",
            "ethernet" => "Ethernet",
            _ => "Yok"
        };
        ScreenState = s.Screen.State;
        IsAwaitingConsent = s.Screen.State == "awaiting_consent";
        IsStreaming = s.Screen.State == "streaming";

        PermNotifications = s.Permissions.Notifications;
        PermAccessibility = s.Permissions.Accessibility;
        PermBatteryUnrestricted = s.Permissions.BatteryUnrestricted;
        PermMedia = s.Permissions.Media;
        PermPostNotifications = s.Permissions.PostNotifications;
        PermOverlay = s.Permissions.Overlay;
        PermWriteSecureSettings = s.Permissions.WriteSecureSettings;
        IsInputUnavailable = !s.Permissions.Accessibility;
        IsAdbReady = s.Adb.WifiEnabled && !string.IsNullOrEmpty(s.Adb.Ip) && s.Adb.Port > 0;

        if (IsAdbReady)
        {
            var ip = s.Adb.Ip;
            var port = s.Adb.Port;
            _ = Task.Run(() => WirelessAdbHelper.ConnectAsync(ip, port));
        }

        RefreshFromRecord();
    }

    public void QueueTextInput(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        _textBatch.Append(text);
        _textBatchTimer.Stop();
        _textBatchTimer.Start();
    }

    [RelayCommand]
    private async Task StartScreenAsync()
    {
        if (!IsOnline) return;
        await _session.StartScreenAsync(SelectedQuality.MaxSize, SelectedQuality.Fps, SelectedQuality.Quality);
    }

    [RelayCommand]
    private async Task StopScreenAsync()
    {
        if (!IsOnline) return;
        await _session.StopScreenAsync();
        IsStreaming = false;
        IsAwaitingConsent = false;
    }

    [RelayCommand]
    private Task SendKeyAsync(string key) =>
        IsOnline ? _session.KeyAsync(key).AsTask() : Task.CompletedTask;

    [RelayCommand]
    private Task MediaKeyAsync(string action) =>
        IsOnline ? _session.MediaKeyAsync(action).AsTask() : Task.CompletedTask;

    [RelayCommand]
    private async Task OpenUrlAsync()
    {
        if (!IsOnline || string.IsNullOrWhiteSpace(UrlToOpen)) return;
        var url = UrlToOpen.Trim();
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = "https://" + url;
        }
        await _session.OpenUrlAsync(url);
        UrlToOpen = "";
    }

    [RelayCommand]
    private async Task LaunchScrcpyFastAsync()
    {
        var adb = _session.LastStatus?.Adb;
        if (adb is null || string.IsNullOrEmpty(adb.Ip) || adb.Port <= 0) return;

        var target = $"{adb.Ip}:{adb.Port}";
        await WirelessAdbHelper.ConnectAsync(adb.Ip, adb.Port);
        var r = _session.Record;
        var profile = new DeviceProfile
        {
            Serial = target,
            Manufacturer = r.Manufacturer,
            Brand = r.Manufacturer,
            Model = r.Model,
            Device = "",
            AndroidRelease = r.Android,
            SdkLevel = r.Sdk,
            OemUi = OemDetector.Detect(new Dictionary<string, string> { ["ro.product.manufacturer"] = r.Manufacturer }).Ui,
        };
        var opts = ScrcpyCommandBuilder.DefaultsFor(profile, ScreenMode.MirrorPhysical, remoteLink: false) with
        {
            WindowTitle = $"SyncBridge — {r.Name}"
        };
        var args = ScrcpyCommandBuilder.Build(target, opts, OemDetector.QuirksFor(profile.OemUi));
        ProcessRunner.StartDetached("scrcpy", args);
    }

    [RelayCommand]
    private async Task LoadFilesAsync()
    {
        if (!IsOnline) return;
        try
        {
            FileStatusText = "Yükleniyor...";
            var res = await _session.ListFilesAsync(SelectedFileRoot.RootKey, FileOffset, 50);
            FileTotal = res.Total;
            Files.Clear();
            foreach (var item in res.Items)
            {
                var vm = new FileItemViewModel(item, SelectedFileRoot.RootKey);
                Files.Add(vm);
            }
            FileStatusText = $"{Files.Count} / {FileTotal} öğe";

            // Lazy-load thumbnails for images/videos
            if (SelectedFileRoot.RootKey is "images" or "videos")
            {
                _ = LoadThumbnailsAsync(Files.ToList());
            }
        }
        catch (Exception ex)
        {
            FileStatusText = $"Hata: {ex.Message}";
        }
    }

    private async Task LoadThumbnailsAsync(IReadOnlyList<FileItemViewModel> items)
    {
        foreach (var item in items)
        {
            if (!IsOnline) break;
            try
            {
                var bytes = await _session.GetThumbnailAsync(item.Root, item.ItemId);
                var bmp = NotificationItemViewModel.DecodeFrozenBitmap(bytes);
                if (bmp is not null)
                    await _dispatcher.InvokeAsync(() => item.Thumbnail = bmp);
            }
            catch { }
        }
    }

    [RelayCommand]
    private async Task NextPageAsync()
    {
        if (FileOffset + 50 >= FileTotal) return;
        FileOffset += 50;
        await LoadFilesAsync();
    }

    [RelayCommand]
    private async Task PrevPageAsync()
    {
        if (FileOffset <= 0) return;
        FileOffset = Math.Max(0, FileOffset - 50);
        await LoadFilesAsync();
    }

    [RelayCommand]
    private async Task DownloadSelectedAsync()
    {
        if (!IsOnline || SelectedFile is null) return;

        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "İndirilen dosyanın kaydedileceği klasörü seçin"
        };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
            return;

        var destPath = Path.Combine(dialog.SelectedPath, SelectedFile.Name);
        IsTransferring = true;
        TransferProgress = 0;
        FileStatusText = $"İndiriliyor: {SelectedFile.Name}";

        try
        {
            var progress = new Progress<FileTransferProgress>(p =>
            {
                TransferProgress = p.TotalBytes > 0 ? (double)p.BytesTransferred / p.TotalBytes * 100.0 : 0;
            });
            await _session.DownloadFileAsync(SelectedFile.Root, SelectedFile.ItemId, destPath, progress);
            FileStatusText = $"İndirildi: {destPath}";
        }
        catch (Exception ex)
        {
            FileStatusText = $"İndirme hatası: {ex.Message}";
        }
        finally
        {
            IsTransferring = false;
        }
    }

    [RelayCommand]
    private async Task UploadViaDialogAsync()
    {
        if (!IsOnline) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Title = "Telefona yüklenecek dosyaları seçin"
        };
        if (dlg.ShowDialog() == true)
        {
            await UploadFilesAsync(dlg.FileNames);
        }
    }

    public async Task UploadFilesAsync(IEnumerable<string> paths)
    {
        if (!IsOnline) return;
        IsTransferring = true;
        try
        {
            foreach (var path in paths)
            {
                if (!File.Exists(path)) continue;
                TransferProgress = 0;
                FileStatusText = $"Yükleniyor: {Path.GetFileName(path)}";
                var progress = new Progress<FileTransferProgress>(p =>
                {
                    TransferProgress = p.TotalBytes > 0 ? (double)p.BytesTransferred / p.TotalBytes * 100.0 : 0;
                });
                await _session.UploadFileAsync(path, progress: progress);
                FileStatusText = $"Yüklendi: {Path.GetFileName(path)}";
            }
        }
        catch (Exception ex)
        {
            FileStatusText = $"Yükleme hatası: {ex.Message}";
        }
        finally
        {
            IsTransferring = false;
        }
    }

    [RelayCommand]
    private Task RingAsync() =>
        IsOnline ? _session.RingAsync().AsTask() : Task.CompletedTask;

    [RelayCommand]
    private async Task RemoveDeviceAsync()
    {
        var result = System.Windows.MessageBox.Show(
            $"'{Name}' cihazını kaldırmak istediğinize emin misiniz? Telefonun bu bilgisayarla olan eşleşmesi iptal edilecektir.",
            "Cihazı Kaldır",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes)
            return;

        await _session.RevokeAsync();
        DeviceRemoved?.Invoke(this);
    }
}
