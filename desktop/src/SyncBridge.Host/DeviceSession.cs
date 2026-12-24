using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using SyncBridge.Host.Protocol;

namespace SyncBridge.Host;

public sealed record FileTransferProgress(string TransferId, long BytesTransferred, long TotalBytes);

/// <summary>
/// High-level session API for a paired Android device.
/// Survives reconnects; delegates transport to the currently attached <see cref="DeviceConnection"/>.
/// </summary>
public sealed class DeviceSession
{
    private readonly DeviceRepository _repository;
    private readonly Lock _connLock = new();
    private DeviceConnection? _connection;

    private readonly ConcurrentDictionary<string, TaskCompletionSource<FilesResultDto>> _pendingFileLists = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<byte[]>> _pendingThumbnails = new();
    private readonly ConcurrentDictionary<string, DownloadState> _pendingDownloads = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<(bool Ok, string? Error)>> _pendingUploads = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<AppsResultDto>> _pendingApps = new();
    private readonly ConcurrentDictionary<string, NotificationDto> _notifications = new();

    public DeviceSession(DeviceRecord record, DeviceRepository repository)
    {
        Record = record;
        _repository = repository;
    }

    public string DeviceId => Record.Id;
    public DeviceRecord Record { get; private set; }
    public bool IsOnline { get { lock (_connLock) return _connection is { IsOpen: true }; } }
    public DeviceStatusDto? LastStatus { get; private set; }

    public IReadOnlyList<NotificationDto> Notifications =>
        _notifications.Values.OrderByDescending(n => n.Time).ToList();

    public event Action<DeviceSession, bool>? ConnectionChanged;
    public event Action<DeviceSession, DeviceStatusDto>? StatusUpdated;
    public event Action<DeviceSession, NotificationDto>? NotificationPosted;
    public event Action<DeviceSession, string>? NotificationRemoved;
    public event Action<DeviceSession, IReadOnlyList<NotificationDto>>? NotificationSnapshot;
    public event Action<DeviceSession, NotificationActionResultDto>? NotificationActionResult;
    public event Action<DeviceSession, byte[]>? ScreenFrameReceived;
    public event Action<DeviceSession, string>? InputUnavailable;
    public event Action<DeviceSession>? Unpaired;

    internal void UpdateRecord(DeviceRecord record) => Record = record;

    internal async Task<DeviceConnection?> AttachConnectionAsync(DeviceConnection connection)
    {
        DeviceConnection? previous;
        lock (_connLock)
        {
            previous = _connection;
            _connection = connection;
        }

        if (previous is not null && !ReferenceEquals(previous, connection))
        {
            await previous.CloseAsync(ProtocolCloseCodes.DuplicateConnection, "Replaced by new connection");
        }

        ConnectionChanged?.Invoke(this, true);
        return previous;
    }

    internal void DetachConnection(DeviceConnection connection)
    {
        var detached = false;
        lock (_connLock)
        {
            if (ReferenceEquals(_connection, connection))
            {
                _connection = null;
                detached = true;
            }
        }

        if (detached)
        {
            FailPendingRequests(new IOException("Device disconnected."));
            ConnectionChanged?.Invoke(this, false);
        }
    }

    private DeviceConnection? CurrentConnection
    {
        get { lock (_connLock) return _connection; }
    }

    private DeviceConnection RequireConnection()
    {
        var conn = CurrentConnection;
        if (conn is null || !conn.IsOpen)
            throw new InvalidOperationException("Cihaz bağlı değil.");
        return conn;
    }

    // --- Screen & Input ---

    public ValueTask StartScreenAsync(int maxSize = 1280, int fps = 12, int quality = 60, CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "screen_start", maxSize, fps, quality }, ct);

    public ValueTask StopScreenAsync(CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "screen_stop" }, ct);

    public ValueTask ConfigureScreenAsync(int maxSize, int fps, int quality, CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "screen_config", maxSize, fps, quality }, ct);

    public ValueTask TapAsync(double x, double y, CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "tap", x, y }, ct);

    public ValueTask LongPressAsync(double x, double y, int ms = 600, CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "longpress", x, y, ms }, ct);

    public ValueTask SwipeAsync(double x1, double y1, double x2, double y2, int ms = 250, CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "swipe", x1, y1, x2, y2, ms }, ct);

    public ValueTask ScrollAsync(double x, double y, int dy, CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "scroll", x, y, dy }, ct);

    public ValueTask KeyAsync(string key, CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "key", key }, ct);

    public ValueTask TextAsync(string text, CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "text", text }, ct);

    public ValueTask TextSetAsync(string text, CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "text_set", text }, ct);

    public ValueTask BackspaceAsync(CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "backspace" }, ct);

    public ValueTask EnterAsync(CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "enter" }, ct);

    // --- Notifications ---

    public ValueTask ReplyNotificationAsync(string key, int action, string text, CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "notif_reply", key, action, text }, ct);

    public ValueTask ActionNotificationAsync(string key, int action, CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "notif_action", key, action }, ct);

    public ValueTask DismissNotificationAsync(string key, CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "notif_dismiss", key }, ct);

    // --- Files ---

    public async Task<FilesResultDto> ListFilesAsync(string root, int offset = 0, int limit = 100, CancellationToken ct = default)
    {
        var conn = RequireConnection();
        var id = NewReqId("fl");
        var tcs = new TaskCompletionSource<FilesResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingFileLists[id] = tcs;

        using var reg = ct.Register(() =>
        {
            if (_pendingFileLists.TryRemove(id, out var pending))
                pending.TrySetCanceled(ct);
        });

        try
        {
            await conn.EnqueueJsonAsync(new { type = "files_list", id, root, offset, limit }, ct);
            return await tcs.Task;
        }
        finally
        {
            _pendingFileLists.TryRemove(id, out _);
        }
    }

    public async Task<byte[]> GetThumbnailAsync(string root, long itemId, CancellationToken ct = default)
    {
        var conn = RequireConnection();
        var id = NewReqId("th");
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingThumbnails[id] = tcs;

        using var reg = ct.Register(() =>
        {
            if (_pendingThumbnails.TryRemove(id, out var pending))
                pending.TrySetCanceled(ct);
        });

        try
        {
            await conn.EnqueueJsonAsync(new { type = "thumb_get", id, root, itemId }, ct);
            return await tcs.Task;
        }
        finally
        {
            _pendingThumbnails.TryRemove(id, out _);
        }
    }

    public async Task DownloadFileAsync(
        string root,
        long itemId,
        string destinationPath,
        IProgress<FileTransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        var conn = RequireConnection();
        var id = NewReqId("dl");
        var state = new DownloadState(id, destinationPath, progress);
        _pendingDownloads[id] = state;

        using var reg = ct.Register(() =>
        {
            if (_pendingDownloads.TryRemove(id, out var pending))
                pending.Tcs.TrySetCanceled(ct);
        });

        try
        {
            await conn.EnqueueJsonAsync(new { type = "file_get", id, root, itemId }, ct);
            await state.Tcs.Task;
        }
        finally
        {
            _pendingDownloads.TryRemove(id, out _);
            await state.DisposeAsync();
        }
    }

    public async Task UploadFileAsync(
        string sourcePath,
        string? mime = null,
        IProgress<FileTransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        var conn = RequireConnection();
        var fi = new FileInfo(sourcePath);
        if (!fi.Exists)
            throw new FileNotFoundException("Yüklenecek dosya bulunamadı.", sourcePath);

        var id = NewReqId("ul");
        var tcs = new TaskCompletionSource<(bool Ok, string? Error)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingUploads[id] = tcs;

        using var reg = ct.Register(() =>
        {
            if (_pendingUploads.TryRemove(id, out var pending))
                pending.TrySetCanceled(ct);
        });

        try
        {
            var resolvedMime = mime ?? GuessMimeType(fi.Extension);
            await conn.EnqueueJsonAsync(new
            {
                type = "file_put_begin",
                id,
                name = fi.Name,
                size = fi.Length,
                mime = resolvedMime
            }, ct);

            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var fs = File.OpenRead(sourcePath);
            var buffer = new byte[BinaryFraming.FileChunkSize];
            long sent = 0;

            while (true)
            {
                var read = await fs.ReadAsync(buffer, ct);
                if (read == 0)
                    break;

                sha.AppendData(buffer.AsSpan(0, read));
                var frame = BinaryFraming.EncodeWithId(BinaryFrameKind.FileUploadChunk, id, buffer.AsSpan(0, read));
                await conn.EnqueueBinaryAsync(frame, ct);

                sent += read;
                progress?.Report(new FileTransferProgress(id, sent, fi.Length));
            }

            var hashHex = Convert.ToHexStringLower(sha.GetHashAndReset());
            await conn.EnqueueJsonAsync(new { type = "file_put_end", id, sha256 = hashHex }, ct);

            var (ok, error) = await tcs.Task;
            if (!ok)
                throw new IOException($"Dosya yükleme hatası: {error ?? "bilinmeyen hata"}");
        }
        finally
        {
            _pendingUploads.TryRemove(id, out _);
        }
    }

    // --- Apps, ADB, Ring, Revoke ---

    public async Task<AppsResultDto> ListAppsAsync(CancellationToken ct = default)
    {
        var conn = RequireConnection();
        var id = NewReqId("ap");
        var tcs = new TaskCompletionSource<AppsResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingApps[id] = tcs;

        using var reg = ct.Register(() =>
        {
            if (_pendingApps.TryRemove(id, out var pending))
                pending.TrySetCanceled(ct);
        });

        try
        {
            await conn.EnqueueJsonAsync(new { type = "apps_list", id }, ct);
            return await tcs.Task;
        }
        finally
        {
            _pendingApps.TryRemove(id, out _);
        }
    }

    public ValueTask AdbEnableAsync(CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "adb_enable" }, ct);

    public ValueTask RingAsync(CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "ring" }, ct);

    public ValueTask OpenUrlAsync(string url, CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "open_url", url }, ct);

    public ValueTask MediaKeyAsync(string action, CancellationToken ct = default) =>
        SendIfConnectedAsync(new { type = "media_key", action }, ct);

    public async Task RevokeAsync()
    {
        _repository.RevokeDevice(DeviceId);
        var conn = CurrentConnection;
        if (conn is not null)
        {
            try
            {
                await conn.EnqueueJsonAsync(new
                {
                    type = "error",
                    code = "revoked",
                    message = "Device removed by host"
                });
                await Task.Delay(50);
                await conn.CloseAsync(ProtocolCloseCodes.AuthFailedOrRevoked, "Device revoked");
            }
            catch { }
        }
    }

    // --- Incoming message handlers ---

    internal void HandleTextMessage(JsonElement root, string type)
    {
        switch (type)
        {
            case "status":
            {
                var status = root.Deserialize<DeviceStatusDto>(ProtocolJson.Options);
                if (status is not null)
                {
                    LastStatus = status;
                    StatusUpdated?.Invoke(this, status);
                }
                break;
            }
            case "notif":
            {
                var notif = root.Deserialize<NotificationDto>(ProtocolJson.Options);
                if (notif is not null && !string.IsNullOrEmpty(notif.Key))
                {
                    _notifications[notif.Key] = notif;
                    NotificationPosted?.Invoke(this, notif);
                }
                break;
            }
            case "notif_removed":
            {
                var key = root.TryGetProperty("key", out var k) ? k.GetString() : null;
                if (!string.IsNullOrEmpty(key))
                {
                    _notifications.TryRemove(key, out _);
                    NotificationRemoved?.Invoke(this, key);
                }
                break;
            }
            case "notif_snapshot":
            {
                _notifications.Clear();
                var list = new List<NotificationDto>();
                if (root.TryGetProperty("items", out var itemsEl) && itemsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in itemsEl.EnumerateArray())
                    {
                        var notif = item.Deserialize<NotificationDto>(ProtocolJson.Options);
                        if (notif is not null && !string.IsNullOrEmpty(notif.Key))
                        {
                            _notifications[notif.Key] = notif;
                            list.Add(notif);
                        }
                    }
                }
                NotificationSnapshot?.Invoke(this, list);
                break;
            }
            case "notif_result":
            {
                var res = root.Deserialize<NotificationActionResultDto>(ProtocolJson.Options);
                if (res is not null)
                    NotificationActionResult?.Invoke(this, res);
                break;
            }
            case "input_unavailable":
            {
                var reason = root.TryGetProperty("reason", out var r) ? r.GetString() ?? "accessibility_disabled" : "accessibility_disabled";
                InputUnavailable?.Invoke(this, reason);
                break;
            }
            case "files_result":
            {
                var res = root.Deserialize<FilesResultDto>(ProtocolJson.Options);
                if (res is not null && _pendingFileLists.TryRemove(res.Id, out var tcs))
                    tcs.TrySetResult(res);
                break;
            }
            case "file_begin":
            {
                var id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                var size = root.TryGetProperty("size", out var sEl) ? sEl.GetInt64() : 0;
                if (_pendingDownloads.TryGetValue(id, out var dl))
                    dl.Begin(size);
                break;
            }
            case "file_end":
            {
                var id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                var sha = root.TryGetProperty("sha256", out var sEl) ? sEl.GetString() ?? "" : "";
                if (_pendingDownloads.TryRemove(id, out var dl))
                    dl.Complete(sha);
                break;
            }
            case "file_put_result":
            {
                var id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                var ok = root.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
                var err = root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.String
                    ? errEl.GetString()
                    : null;
                if (_pendingUploads.TryRemove(id, out var tcs))
                    tcs.TrySetResult((ok, err));
                break;
            }
            case "file_error":
            {
                var id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                var err = root.TryGetProperty("error", out var errEl) ? errEl.GetString() ?? "io" : "io";
                var ex = new IOException($"File error ({err})");

                if (_pendingDownloads.TryRemove(id, out var dl))
                    dl.Tcs.TrySetException(ex);
                if (_pendingThumbnails.TryRemove(id, out var th))
                    th.TrySetException(ex);
                if (_pendingFileLists.TryRemove(id, out var fl))
                    fl.TrySetException(ex);
                if (_pendingUploads.TryRemove(id, out var ul))
                    ul.TrySetResult((false, err));
                break;
            }
            case "apps_result":
            {
                var res = root.Deserialize<AppsResultDto>(ProtocolJson.Options);
                if (res is not null && _pendingApps.TryRemove(res.Id, out var tcs))
                    tcs.TrySetResult(res);
                break;
            }
            case "unpair":
            {
                _repository.DeleteDevice(DeviceId);
                Unpaired?.Invoke(this);
                break;
            }
        }
    }

    internal void HandleBinaryFrame(ReadOnlySpan<byte> frame)
    {
        if (!BinaryFraming.TryParseIdPayload(frame, out var kind, out var id, out var payload))
            return;

        switch (kind)
        {
            case BinaryFrameKind.ScreenFrame:
                ScreenFrameReceived?.Invoke(this, payload.ToArray());
                break;
            case BinaryFrameKind.FileDownloadChunk:
                if (_pendingDownloads.TryGetValue(id, out var dl))
                    dl.WriteChunk(payload);
                break;
            case BinaryFrameKind.Thumbnail:
                if (_pendingThumbnails.TryRemove(id, out var tcs))
                    tcs.TrySetResult(payload.ToArray());
                break;
        }
    }

    private ValueTask SendIfConnectedAsync(object msg, CancellationToken ct)
    {
        var conn = CurrentConnection;
        return conn is { IsOpen: true }
            ? conn.EnqueueJsonAsync(msg, ct)
            : ValueTask.CompletedTask;
    }

    private void FailPendingRequests(Exception ex)
    {
        foreach (var kv in _pendingFileLists)
            if (_pendingFileLists.TryRemove(kv.Key, out var tcs)) tcs.TrySetException(ex);
        foreach (var kv in _pendingThumbnails)
            if (_pendingThumbnails.TryRemove(kv.Key, out var tcs)) tcs.TrySetException(ex);
        foreach (var kv in _pendingDownloads)
            if (_pendingDownloads.TryRemove(kv.Key, out var dl)) dl.Tcs.TrySetException(ex);
        foreach (var kv in _pendingUploads)
            if (_pendingUploads.TryRemove(kv.Key, out var tcs)) tcs.TrySetException(ex);
        foreach (var kv in _pendingApps)
            if (_pendingApps.TryRemove(kv.Key, out var tcs)) tcs.TrySetException(ex);
    }

    private static string NewReqId(string prefix) =>
        $"{prefix}_{Guid.NewGuid():N}"[..14];

    private static string GuessMimeType(string ext) => ext.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".mp4" => "video/mp4",
        ".mp3" => "audio/mpeg",
        ".pdf" => "application/pdf",
        ".txt" => "text/plain",
        ".zip" => "application/zip",
        _ => "application/octet-stream"
    };

    private sealed class DownloadState : IAsyncDisposable
    {
        private readonly string _id;
        private readonly string _destinationPath;
        private readonly IProgress<FileTransferProgress>? _progress;
        private FileStream? _stream;
        private IncrementalHash? _sha;
        private long _totalBytes;
        private long _receivedBytes;

        public DownloadState(string id, string destinationPath, IProgress<FileTransferProgress>? progress)
        {
            _id = id;
            _destinationPath = destinationPath;
            _progress = progress;
        }

        public TaskCompletionSource Tcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Begin(long totalBytes)
        {
            _totalBytes = totalBytes;
            var dir = Path.GetDirectoryName(_destinationPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            _stream = File.Create(_destinationPath);
            _sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        }

        public void WriteChunk(ReadOnlySpan<byte> data)
        {
            if (_stream is null || _sha is null)
            {
                Begin(0);
            }

            _stream!.Write(data);
            _sha!.AppendData(data);
            _receivedBytes += data.Length;
            _progress?.Report(new FileTransferProgress(_id, _receivedBytes, _totalBytes));
        }

        public void Complete(string expectedSha256)
        {
            try
            {
                _stream?.Flush();
                _stream?.Dispose();
                _stream = null;

                if (_sha is null)
                {
                    Tcs.TrySetException(new IOException("İndirme başlatılmadan tamamlandı."));
                    return;
                }

                var actual = Convert.ToHexStringLower(_sha.GetHashAndReset());
                if (!string.IsNullOrEmpty(expectedSha256) &&
                    !string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(_destinationPath); } catch { }
                    Tcs.TrySetException(new InvalidDataException($"SHA-256 doğrulama hatası (beklenen: {expectedSha256}, gerçek: {actual})."));
                    return;
                }

                Tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                Tcs.TrySetException(ex);
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_stream is not null)
                await _stream.DisposeAsync();
            _sha?.Dispose();
        }
    }
}
