using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SyncBridge.Host.Protocol;

namespace SyncBridge.Host;

public sealed class SyncBridgeServerOptions
{
    public int HttpPort { get; init; } = 47800;
    public int WssPort { get; init; } = 47801;
    public TimeSpan AuthTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan OfflineTimeout { get; init; } = TimeSpan.FromSeconds(60);
    public string? ApkPathOverride { get; init; }
}

/// <summary>
/// Embedded Kestrel HTTP (pairing landing + APK) and HTTPS/WSS (protocol v1) server.
/// </summary>
public sealed class SyncBridgeServer : IAsyncDisposable
{
    private readonly CertificateStore _certStore;
    private readonly DeviceRepository _repository;
    private readonly PairingService _pairingService;
    private readonly TimeProvider _timeProvider;
    private readonly SyncBridgeServerOptions _options;
    private readonly ConcurrentDictionary<string, DeviceSession> _sessions = new();
    private WebApplication? _app;

    public SyncBridgeServer(
        CertificateStore certStore,
        DeviceRepository repository,
        PairingService pairingService,
        TimeProvider? timeProvider = null,
        SyncBridgeServerOptions? options = null)
    {
        _certStore = certStore;
        _repository = repository;
        _pairingService = pairingService;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _options = options ?? new SyncBridgeServerOptions();

        foreach (var dev in _repository.ListDevices(includeRevoked: false))
        {
            var session = new DeviceSession(dev, _repository);
            WireSessionEvents(session);
            _sessions[dev.Id] = session;
        }
    }

    public int ActualHttpPort { get; private set; }
    public int ActualWssPort { get; private set; }
    public string FingerprintHex => _certStore.FingerprintHex;
    public HostSettings Settings => _repository.GetOrCreateSettings();

    public event Action<DeviceSession>? DevicePaired;
    public event Action<DeviceSession, bool>? DeviceConnectionChanged;
    public event Action<DeviceSession>? DeviceUnpaired;

    public IReadOnlyList<DeviceSession> Sessions => _sessions.Values.ToList();

    public DeviceSession? GetSession(string deviceId) =>
        _sessions.TryGetValue(deviceId, out var s) ? s : null;

    public async Task StartAsync(CancellationToken ct = default)
    {
        if (_app is not null)
            return;

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.ListenAnyIP(_options.HttpPort);
            kestrel.ListenAnyIP(_options.WssPort, listenOpts =>
            {
                listenOpts.UseHttps(_certStore.Certificate);
            });
        });

        var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions
        {
            KeepAliveInterval = TimeSpan.FromSeconds(30)
        });

        app.MapGet("/p/{token}", HandlePairingPage);
        app.MapGet("/p/{token}/apk", HandleApkDownload);
        app.Map("/ws", HandleWebSocketAsync);

        await app.StartAsync(ct);
        _app = app;

        var addresses = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()?.Addresses ?? [];

        foreach (var addr in addresses)
        {
            var normalized = addr.Replace("[::]", "127.0.0.1").Replace("0.0.0.0", "127.0.0.1");
            if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri))
            {
                if (uri.Scheme == "http")
                    ActualHttpPort = uri.Port;
                else if (uri.Scheme == "https")
                    ActualWssPort = uri.Port;
            }
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (_app is null)
            return;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await _app.StopAsync(cts.Token);
        }
        catch (OperationCanceledException) { }
        await _app.DisposeAsync();
        _app = null;
    }

    public string BuildPairingUrl(string token, string? preferredHost = null)
    {
        var host = !string.IsNullOrWhiteSpace(preferredHost)
            ? preferredHost
            : AddressProvider.GetCandidateHosts(Settings.ExtraAddress).FirstOrDefault() ?? "127.0.0.1";
        var port = ActualHttpPort > 0 ? ActualHttpPort : _options.HttpPort;
        return $"http://{host}:{port}/p/{token}";
    }

    private IResult HandlePairingPage(string token)
    {
        var status = _pairingService.GetTokenStatus(token);
        if (status != PairingTokenStatus.Valid)
        {
            return Results.Content(
                LandingPageRenderer.RenderExpiredPage(status),
                "text/html; charset=utf-8",
                statusCode: StatusCodes.Status410Gone);
        }

        var settings = _repository.GetOrCreateSettings();
        var wssPort = ActualWssPort > 0 ? ActualWssPort : settings.WssPort;
        var hostPorts = AddressProvider.GetCandidateHostPorts(wssPort, settings.ExtraAddress);
        var apkPath = LandingPageRenderer.ResolveApkPath(_options.ApkPathOverride ?? settings.ApkPath);
        var apkSha = apkPath is not null ? LandingPageRenderer.ComputeFileSha256Hex(apkPath) : null;

        var html = LandingPageRenderer.RenderPairingPage(
            token,
            settings.PcName,
            _certStore.FingerprintHex,
            hostPorts,
            apkPath,
            apkSha);

        return Results.Content(html, "text/html; charset=utf-8", statusCode: StatusCodes.Status200OK);
    }

    private IResult HandleApkDownload(string token)
    {
        var status = _pairingService.GetTokenStatus(token);
        if (status != PairingTokenStatus.Valid)
        {
            return Results.Content(
                LandingPageRenderer.RenderExpiredPage(status),
                "text/html; charset=utf-8",
                statusCode: StatusCodes.Status410Gone);
        }

        var settings = _repository.GetOrCreateSettings();
        var apkPath = LandingPageRenderer.ResolveApkPath(_options.ApkPathOverride ?? settings.ApkPath);
        if (apkPath is null || !File.Exists(apkPath))
        {
            return Results.NotFound("SyncBridge.apk bulunamadı.");
        }

        return Results.File(
            apkPath,
            contentType: "application/vnd.android.package-archive",
            fileDownloadName: "SyncBridge.apk");
    }

    private async Task HandleWebSocketAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var ws = await context.WebSockets.AcceptWebSocketAsync();
        var remoteIp = context.Connection.RemoteIpAddress?.ToString() ?? "";

        // 1. Wait for first message (pair or hello) within AuthTimeout (10s)
        // Do NOT pass the timeout token directly to ReceiveAsync, as cancelling ReceiveAsync aborts the WebSocket.
        byte[]? firstPayload;
        WebSocketMessageType? firstType;
        bool tooBig;
        try
        {
            var receiveTask = DeviceConnection.ReceiveFullMessageAsync(
                ws, BinaryFraming.MaxFrameSize, context.RequestAborted);
            var delayTask = Task.Delay(_options.AuthTimeout, _timeProvider, context.RequestAborted);
            var completed = await Task.WhenAny(receiveTask, delayTask);
            if (completed != receiveTask)
            {
                await CloseRawAsync(ws, ProtocolCloseCodes.MissingAuth, "Auth timeout");
                return;
            }

            (firstType, firstPayload, tooBig) = await receiveTask;
        }
        catch
        {
            await CloseRawAsync(ws, ProtocolCloseCodes.MissingAuth, "Auth timeout");
            return;
        }

        if (tooBig || firstType != WebSocketMessageType.Text || firstPayload is null)
        {
            await CloseRawAsync(ws, ProtocolCloseCodes.MissingAuth, "Expected pair or hello");
            return;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(firstPayload);
        }
        catch
        {
            await CloseRawAsync(ws, ProtocolCloseCodes.MissingAuth, "Invalid JSON");
            return;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String)
            {
                await CloseRawAsync(ws, ProtocolCloseCodes.MissingAuth, "Missing type");
                return;
            }

            var msgType = typeEl.GetString();
            if (msgType == "pair")
            {
                await HandlePairFlowAsync(ws, root, remoteIp, context.RequestAborted);
            }
            else if (msgType == "hello")
            {
                await HandleHelloFlowAsync(ws, root, remoteIp, context.RequestAborted);
            }
            else
            {
                await CloseRawAsync(ws, ProtocolCloseCodes.MissingAuth, "First message must be pair or hello");
            }
        }
    }

    private async Task HandlePairFlowAsync(WebSocket ws, JsonElement root, string remoteIp, CancellationToken ct)
    {
        var token = root.TryGetProperty("token", out var tEl) ? tEl.GetString() ?? "" : "";
        var tokenStatus = _pairingService.TryConsumeToken(token);
        if (tokenStatus != PairingTokenStatus.Valid)
        {
            var code = tokenStatus == PairingTokenStatus.Expired ? "token_expired" : "token_invalid";
            await SendErrorAndCloseAsync(ws, code, "Pairing token is invalid or expired", ProtocolCloseCodes.AuthFailedOrRevoked);
            return;
        }

        var deviceInfo = root.TryGetProperty("device", out var devEl)
            ? devEl.Deserialize<DeviceInfoDto>(ProtocolJson.Options) ?? new DeviceInfoDto()
            : new DeviceInfoDto();

        var nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var deviceId = Guid.NewGuid().ToString("D");
        var deviceKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var keyHash = DeviceRepository.HashDeviceKey(deviceKey);

        var record = new DeviceRecord
        {
            Id = deviceId,
            Name = string.IsNullOrWhiteSpace(deviceInfo.Name) ? deviceInfo.Model : deviceInfo.Name,
            Manufacturer = deviceInfo.Manufacturer,
            Model = deviceInfo.Model,
            Android = deviceInfo.Android,
            Sdk = deviceInfo.Sdk,
            AppVersion = deviceInfo.AppVersion,
            KeyHash = keyHash,
            Created = nowMs,
            LastSeen = nowMs,
            LastAddress = remoteIp,
            Revoked = false
        };

        _repository.UpsertDevice(record);
        var session = GetOrCreateSession(record);

        var conn = new DeviceConnection(deviceId, ws, remoteIp, _timeProvider);
        await session.AttachConnectionAsync(conn);

        var settings = _repository.GetOrCreateSettings();
        await conn.EnqueueJsonAsync(new
        {
            type = "paired",
            deviceId,
            deviceKey,
            pcId = settings.PcId,
            pcName = settings.PcName
        }, ct);

        DevicePaired?.Invoke(session);
        await RunConnectionLoopsAsync(session, conn, ws, ct);
    }

    private async Task HandleHelloFlowAsync(WebSocket ws, JsonElement root, string remoteIp, CancellationToken ct)
    {
        var deviceId = root.TryGetProperty("deviceId", out var idEl) ? idEl.GetString() ?? "" : "";
        var deviceKey = root.TryGetProperty("deviceKey", out var kEl) ? kEl.GetString() ?? "" : "";

        if (string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(deviceKey))
        {
            await SendErrorAndCloseAsync(ws, "auth_failed", "Missing deviceId or deviceKey", ProtocolCloseCodes.AuthFailedOrRevoked);
            return;
        }

        var record = _repository.GetDevice(deviceId);
        if (record is null)
        {
            await SendErrorAndCloseAsync(ws, "auth_failed", "Unknown device", ProtocolCloseCodes.AuthFailedOrRevoked);
            return;
        }

        if (record.Revoked)
        {
            await SendErrorAndCloseAsync(ws, "revoked", "Device has been revoked", ProtocolCloseCodes.AuthFailedOrRevoked);
            return;
        }

        if (!DeviceRepository.VerifyDeviceKey(deviceKey, record.KeyHash))
        {
            await SendErrorAndCloseAsync(ws, "auth_failed", "Invalid device key", ProtocolCloseCodes.AuthFailedOrRevoked);
            return;
        }

        var nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        DeviceInfoDto? info = null;
        if (root.TryGetProperty("device", out var devEl) && devEl.ValueKind == JsonValueKind.Object)
        {
            info = devEl.Deserialize<DeviceInfoDto>(ProtocolJson.Options);
        }

        _repository.UpdateLastSeen(
            deviceId,
            nowMs,
            remoteIp,
            info?.Name,
            info?.Android,
            info?.Sdk,
            info?.AppVersion);

        var updatedRecord = _repository.GetDevice(deviceId) ?? record;
        var session = GetOrCreateSession(updatedRecord);
        session.UpdateRecord(updatedRecord);

        var conn = new DeviceConnection(deviceId, ws, remoteIp, _timeProvider);
        await session.AttachConnectionAsync(conn);

        var settings = _repository.GetOrCreateSettings();
        await conn.EnqueueJsonAsync(new
        {
            type = "welcome",
            pcId = settings.PcId,
            pcName = settings.PcName
        }, ct);

        await RunConnectionLoopsAsync(session, conn, ws, ct);
    }

    // Notice we need the WebSocket inside RunConnectionLoopsAsync — let's pass `ws` directly!
    private async Task RunConnectionLoopsAsync(DeviceSession session, DeviceConnection conn, WebSocket ws, CancellationToken ct)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sendTask = conn.RunSendLoopAsync();
        var watchdogTask = RunSilenceWatchdogAsync(conn, linkedCts.Token);

        try
        {
            while (conn.IsOpen && !linkedCts.IsCancellationRequested)
            {
                var (msgType, payload, tooBig) = await DeviceConnection.ReceiveFullMessageAsync(
                    ws, BinaryFraming.MaxFrameSize, linkedCts.Token);

                if (tooBig)
                {
                    await conn.CloseAsync((int)WebSocketCloseStatus.MessageTooBig, "Frame exceeds 2 MiB");
                    break;
                }

                if (msgType is null or WebSocketMessageType.Close)
                    break;

                conn.Touch();
                _repository.UpdateLastSeen(session.DeviceId, _timeProvider.GetUtcNow().ToUnixTimeMilliseconds());

                if (payload is null)
                    continue;

                if (msgType == WebSocketMessageType.Binary)
                {
                    session.HandleBinaryFrame(payload);
                }
                else if (msgType == WebSocketMessageType.Text)
                {
                    await HandleSessionTextAsync(session, conn, payload, linkedCts.Token);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        catch (Exception) { }
        finally
        {
            linkedCts.Cancel();
            session.DetachConnection(conn);
            await Task.WhenAll(
                sendTask.ContinueWith(_ => { }),
                watchdogTask.ContinueWith(_ => { }));
            await conn.DisposeAsync();
        }
    }

    private static async Task HandleSessionTextAsync(DeviceSession session, DeviceConnection conn, byte[] payload, CancellationToken ct)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(payload);
        }
        catch
        {
            return;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String)
                return;

            var type = typeEl.GetString() ?? "";
            if (type == "ping")
            {
                var t = root.TryGetProperty("t", out var tEl) ? tEl.GetInt64() : 0;
                await conn.EnqueueJsonAsync(new { type = "pong", t }, ct);
                return;
            }

            session.HandleTextMessage(root, type);
        }
    }

    private async Task RunSilenceWatchdogAsync(DeviceConnection conn, CancellationToken ct)
    {
        var checkInterval = _options.OfflineTimeout < TimeSpan.FromSeconds(10)
            ? TimeSpan.FromMilliseconds(200)
            : TimeSpan.FromSeconds(5);

        try
        {
            while (!ct.IsCancellationRequested && conn.IsOpen)
            {
                await Task.Delay(checkInterval, _timeProvider, ct);
                if (_timeProvider.GetUtcNow() - conn.LastMessageAt > _options.OfflineTimeout)
                {
                    await conn.CloseAsync((int)WebSocketCloseStatus.NormalClosure, "Heartbeat timeout");
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private DeviceSession GetOrCreateSession(DeviceRecord record)
    {
        return _sessions.GetOrAdd(record.Id, _ =>
        {
            var s = new DeviceSession(record, _repository);
            WireSessionEvents(s);
            return s;
        });
    }

    private void WireSessionEvents(DeviceSession session)
    {
        session.ConnectionChanged += (s, online) => DeviceConnectionChanged?.Invoke(s, online);
        session.Unpaired += s =>
        {
            _sessions.TryRemove(s.DeviceId, out _);
            DeviceUnpaired?.Invoke(s);
        };
    }

    public async Task RemoveDeviceAsync(string deviceId)
    {
        if (_sessions.TryRemove(deviceId, out var session))
        {
            await session.RevokeAsync();
        }
        else
        {
            _repository.RevokeDevice(deviceId);
        }
    }

    private static async Task SendErrorAndCloseAsync(WebSocket ws, string code, string message, int closeCode)
    {
        try
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(new { type = "error", code, message }, ProtocolJson.Options);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await ws.SendAsync(json, WebSocketMessageType.Text, true, cts.Token);
        }
        catch { }

        await CloseRawAsync(ws, closeCode, message);
    }

    private static async Task CloseRawAsync(WebSocket ws, int closeCode, string reason)
    {
        if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await ws.CloseAsync((WebSocketCloseStatus)closeCode, reason, cts.Token);
            }
            catch
            {
                try { ws.Abort(); } catch { }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }
}
