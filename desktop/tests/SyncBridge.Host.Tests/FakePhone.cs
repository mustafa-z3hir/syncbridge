using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using SyncBridge.Host;
using SyncBridge.Host.Protocol;

namespace SyncBridge.Host.Tests;

/// <summary>
/// Reusable simulated Android phone client for testing and manual demos.
/// Connects over WSS with strict certificate DER SHA-256 pinning.
/// </summary>
public sealed class FakePhone : IAsyncDisposable
{
    private readonly ClientWebSocket _ws = new();
    private readonly string _expectedFingerprintHex;

    public FakePhone(string expectedFingerprintHex)
    {
        _expectedFingerprintHex = expectedFingerprintHex;
        _ws.Options.RemoteCertificateValidationCallback = (_, cert, _, _) =>
        {
            if (cert is null)
                return false;

            var actualHex = CertificateStore.ComputeSha256Hex(cert.GetRawCertData());
            return string.Equals(actualHex, _expectedFingerprintHex, StringComparison.OrdinalIgnoreCase);
        };
    }

    public string? DeviceId { get; private set; }
    public string? DeviceKey { get; private set; }
    public WebSocketState State => _ws.State;
    public WebSocketCloseStatus? CloseStatus => _ws.CloseStatus;
    public string? CloseStatusDescription => _ws.CloseStatusDescription;

    public Task ConnectAsync(int wssPort, string host = "127.0.0.1", CancellationToken ct = default)
    {
        return _ws.ConnectAsync(new Uri($"wss://{host}:{wssPort}/ws"), ct);
    }

    public async Task<JsonDocument> PairAsync(string token, DeviceInfoDto? device = null, CancellationToken ct = default)
    {
        device ??= new DeviceInfoDto
        {
            Name = "Fake Pixel 8",
            Manufacturer = "Google",
            Model = "Pixel 8",
            Android = "15",
            Sdk = 35,
            AppVersion = "0.1.0-test"
        };

        await SendJsonAsync(new { type = "pair", token, device }, ct);
        var doc = await ReceiveJsonAsync(ct);
        if (doc.RootElement.TryGetProperty("type", out var t) && t.GetString() == "paired")
        {
            DeviceId = doc.RootElement.GetProperty("deviceId").GetString();
            DeviceKey = doc.RootElement.GetProperty("deviceKey").GetString();
        }
        return doc;
    }

    public async Task<JsonDocument> HelloAsync(string deviceId, string deviceKey, DeviceInfoDto? device = null, CancellationToken ct = default)
    {
        device ??= new DeviceInfoDto
        {
            Name = "Fake Pixel 8",
            Manufacturer = "Google",
            Model = "Pixel 8",
            Android = "15",
            Sdk = 35,
            AppVersion = "0.1.0-test"
        };

        await SendJsonAsync(new { type = "hello", deviceId, deviceKey, device }, ct);
        return await ReceiveJsonAsync(ct);
    }

    public async Task SendJsonAsync(object message, CancellationToken ct = default)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, ProtocolJson.Options);
        await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
    }

    public async Task SendBinaryAsync(byte[] frame, CancellationToken ct = default)
    {
        await _ws.SendAsync(frame, WebSocketMessageType.Binary, true, ct);
    }

    public Task SendScreenFrameAsync(byte[] jpegBytes, CancellationToken ct = default)
    {
        var frame = new byte[1 + jpegBytes.Length];
        frame[0] = (byte)BinaryFrameKind.ScreenFrame;
        jpegBytes.CopyTo(frame, 1);
        return SendBinaryAsync(frame, ct);
    }

    public Task SendDownloadChunkAsync(string transferId, ReadOnlySpan<byte> chunk, CancellationToken ct = default)
    {
        var frame = BinaryFraming.EncodeWithId(BinaryFrameKind.FileDownloadChunk, transferId, chunk);
        return SendBinaryAsync(frame, ct);
    }

    public Task SendThumbnailAsync(string transferId, ReadOnlySpan<byte> jpegBytes, CancellationToken ct = default)
    {
        var frame = BinaryFraming.EncodeWithId(BinaryFrameKind.Thumbnail, transferId, jpegBytes);
        return SendBinaryAsync(frame, ct);
    }

    public async Task<(WebSocketMessageType Type, byte[] Payload)> ReceiveRawAsync(CancellationToken ct = default)
    {
        var buffer = new byte[64 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var res = await _ws.ReceiveAsync(buffer, ct);
            if (res.MessageType == WebSocketMessageType.Close)
            {
                return (WebSocketMessageType.Close, []);
            }
            ms.Write(buffer, 0, res.Count);
            if (res.EndOfMessage)
            {
                return (res.MessageType, ms.ToArray());
            }
        }
    }

    public async Task<JsonDocument> ReceiveJsonAsync(CancellationToken ct = default)
    {
        var (type, payload) = await ReceiveRawAsync(ct);
        if (type == WebSocketMessageType.Close)
            throw new WebSocketException($"Socket closed ({(int?)_ws.CloseStatus}: {_ws.CloseStatusDescription})");
        if (type != WebSocketMessageType.Text)
            throw new InvalidOperationException($"Expected text frame, got {type}");
        return JsonDocument.Parse(payload);
    }

    public async Task<(int? CloseCode, string? Reason)> WaitForCloseAsync(CancellationToken ct = default)
    {
        var buffer = new byte[4096];
        while (_ws.State == WebSocketState.Open || _ws.State == WebSocketState.CloseSent)
        {
            var res = await _ws.ReceiveAsync(buffer, ct);
            if (res.MessageType == WebSocketMessageType.Close)
            {
                return ((int?)res.CloseStatus, res.CloseStatusDescription);
            }
        }
        return ((int?)_ws.CloseStatus, _ws.CloseStatusDescription);
    }

    public async ValueTask DisposeAsync()
    {
        if (_ws.State == WebSocketState.Open)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", cts.Token);
            }
            catch { }
        }
        _ws.Dispose();
    }
}
