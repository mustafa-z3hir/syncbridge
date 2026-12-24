using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SyncBridge.Host;
using SyncBridge.Host.Protocol;

namespace SyncBridge.Host.Tests;

public sealed class HostProtocolTests
{
    private sealed class TestFixture : IAsyncDisposable
    {
        public string TempDir { get; }
        public MutableTimeProvider Clock { get; }
        public CertificateStore CertStore { get; }
        public DeviceRepository Repository { get; }
        public PairingService Pairing { get; }
        public SyncBridgeServer Server { get; }

        public TestFixture(TimeSpan? authTimeout = null, TimeSpan? offlineTimeout = null, string? apkPath = null)
        {
            TempDir = Path.Combine(Path.GetTempPath(), "sb-test-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(TempDir);
            Clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
            CertStore = new CertificateStore(TempDir);
            Repository = new DeviceRepository(Path.Combine(TempDir, "syncbridge.db"));
            Pairing = new PairingService(Clock);
            Server = new SyncBridgeServer(
                CertStore,
                Repository,
                Pairing,
                Clock,
                new SyncBridgeServerOptions
                {
                    HttpPort = 0,
                    WssPort = 0,
                    AuthTimeout = authTimeout ?? TimeSpan.FromSeconds(10),
                    OfflineTimeout = offlineTimeout ?? TimeSpan.FromSeconds(60),
                    ApkPathOverride = apkPath
                });
        }

        public async ValueTask DisposeAsync()
        {
            await Server.DisposeAsync();
            CertStore.Dispose();
            try { Directory.Delete(TempDir, recursive: true); } catch { }
        }
    }

    private sealed class MutableTimeProvider(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }

    [Fact]
    public async Task Pairing_HappyPath_And_TokenReuseRejected()
    {
        await using var fx = new TestFixture();
        await fx.Server.StartAsync();

        var tokenInfo = fx.Pairing.CreateToken();
        Assert.Equal(43, tokenInfo.Token.Length);

        DeviceSession? pairedSession = null;
        fx.Server.DevicePaired += s => pairedSession = s;

        await using var phone = new FakePhone(fx.Server.FingerprintHex);
        await phone.ConnectAsync(fx.Server.ActualWssPort);
        using var pairedDoc = await phone.PairAsync(tokenInfo.Token);

        Assert.Equal("paired", pairedDoc.RootElement.GetProperty("type").GetString());
        Assert.False(string.IsNullOrEmpty(phone.DeviceId));
        Assert.False(string.IsNullOrEmpty(phone.DeviceKey));
        Assert.NotNull(pairedSession);

        var stored = fx.Repository.GetDevice(phone.DeviceId!);
        Assert.NotNull(stored);
        Assert.NotEqual(phone.DeviceKey, stored!.KeyHash);
        Assert.Equal(DeviceRepository.HashDeviceKey(phone.DeviceKey!), stored.KeyHash);

        // Reuse same token must fail
        await using var phone2 = new FakePhone(fx.Server.FingerprintHex);
        await phone2.ConnectAsync(fx.Server.ActualWssPort);
        using var errDoc = await phone2.PairAsync(tokenInfo.Token);
        Assert.Equal("error", errDoc.RootElement.GetProperty("type").GetString());
        Assert.Equal("token_invalid", errDoc.RootElement.GetProperty("code").GetString());
        var (closeCode, _) = await phone2.WaitForCloseAsync();
        Assert.Equal(ProtocolCloseCodes.AuthFailedOrRevoked, closeCode);
    }

    [Fact]
    public async Task Pairing_ExpiredToken_ReturnsTokenExpired_And_LandingReturns410()
    {
        await using var fx = new TestFixture();
        await fx.Server.StartAsync();

        var tokenInfo = fx.Pairing.CreateToken();
        fx.Clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));

        using var http = new HttpClient();
        var resp = await http.GetAsync($"http://127.0.0.1:{fx.Server.ActualHttpPort}/p/{tokenInfo.Token}");
        Assert.Equal(HttpStatusCode.Gone, resp.StatusCode);

        await using var phone = new FakePhone(fx.Server.FingerprintHex);
        await phone.ConnectAsync(fx.Server.ActualWssPort);
        using var errDoc = await phone.PairAsync(tokenInfo.Token);
        Assert.Equal("error", errDoc.RootElement.GetProperty("type").GetString());
        Assert.Equal("token_expired", errDoc.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Hello_AuthOk_And_WrongKey_Returns4403()
    {
        await using var fx = new TestFixture();
        await fx.Server.StartAsync();

        var token = fx.Pairing.CreateToken().Token;
        string deviceId;
        string deviceKey;

        await using (var phone1 = new FakePhone(fx.Server.FingerprintHex))
        {
            await phone1.ConnectAsync(fx.Server.ActualWssPort);
            using var doc = await phone1.PairAsync(token);
            deviceId = phone1.DeviceId!;
            deviceKey = phone1.DeviceKey!;
        }

        // Reconnect with valid key -> welcome
        await using (var phone2 = new FakePhone(fx.Server.FingerprintHex))
        {
            await phone2.ConnectAsync(fx.Server.ActualWssPort);
            using var welcome = await phone2.HelloAsync(deviceId, deviceKey);
            Assert.Equal("welcome", welcome.RootElement.GetProperty("type").GetString());
            Assert.Equal(fx.Server.Settings.PcId, welcome.RootElement.GetProperty("pcId").GetString());
        }

        // Reconnect with wrong key -> auth_failed + 4403
        await using (var phone3 = new FakePhone(fx.Server.FingerprintHex))
        {
            await phone3.ConnectAsync(fx.Server.ActualWssPort);
            using var err = await phone3.HelloAsync(deviceId, "wrong-key-base64");
            Assert.Equal("error", err.RootElement.GetProperty("type").GetString());
            Assert.Equal("auth_failed", err.RootElement.GetProperty("code").GetString());
            var (code, _) = await phone3.WaitForCloseAsync();
            Assert.Equal(ProtocolCloseCodes.AuthFailedOrRevoked, code);
        }
    }

    [Fact]
    public async Task Revoke_ClosesWith4403_And_BlocksReconnect()
    {
        await using var fx = new TestFixture();
        await fx.Server.StartAsync();

        var token = fx.Pairing.CreateToken().Token;
        await using var phone = new FakePhone(fx.Server.FingerprintHex);
        await phone.ConnectAsync(fx.Server.ActualWssPort);
        using var _ = await phone.PairAsync(token);

        await fx.Server.RemoveDeviceAsync(phone.DeviceId!);

        using var err = await phone.ReceiveJsonAsync();
        Assert.Equal("error", err.RootElement.GetProperty("type").GetString());
        Assert.Equal("revoked", err.RootElement.GetProperty("code").GetString());
        var (closeCode, _) = await phone.WaitForCloseAsync();
        Assert.Equal(ProtocolCloseCodes.AuthFailedOrRevoked, closeCode);

        // Subsequent hello must also return revoked + 4403
        await using var phone2 = new FakePhone(fx.Server.FingerprintHex);
        await phone2.ConnectAsync(fx.Server.ActualWssPort);
        using var err2 = await phone2.HelloAsync(phone.DeviceId!, phone.DeviceKey!);
        Assert.Equal("revoked", err2.RootElement.GetProperty("code").GetString());
        var (closeCode2, _) = await phone2.WaitForCloseAsync();
        Assert.Equal(ProtocolCloseCodes.AuthFailedOrRevoked, closeCode2);
    }

    [Fact]
    public async Task DuplicateConnection_ClosesOldWith4409()
    {
        await using var fx = new TestFixture();
        await fx.Server.StartAsync();

        var token = fx.Pairing.CreateToken().Token;
        await using var phone1 = new FakePhone(fx.Server.FingerprintHex);
        await phone1.ConnectAsync(fx.Server.ActualWssPort);
        using var _ = await phone1.PairAsync(token);

        await using var phone2 = new FakePhone(fx.Server.FingerprintHex);
        await phone2.ConnectAsync(fx.Server.ActualWssPort);
        using var welcome = await phone2.HelloAsync(phone1.DeviceId!, phone1.DeviceKey!);
        Assert.Equal("welcome", welcome.RootElement.GetProperty("type").GetString());

        var (oldCloseCode, _) = await phone1.WaitForCloseAsync();
        Assert.Equal(ProtocolCloseCodes.DuplicateConnection, oldCloseCode);
    }

    [Fact]
    public async Task MissingHello_NonAuthFirstMessage_And_Timeout_CloseWith4401()
    {
        await using var fx = new TestFixture(authTimeout: TimeSpan.FromMilliseconds(350));
        await fx.Server.StartAsync();

        // Wrong first message
        await using (var phone1 = new FakePhone(fx.Server.FingerprintHex))
        {
            await phone1.ConnectAsync(fx.Server.ActualWssPort);
            await phone1.SendJsonAsync(new { type = "ping", t = 123 });
            var (code, _) = await phone1.WaitForCloseAsync();
            Assert.Equal(ProtocolCloseCodes.MissingAuth, code);
        }

        // Timeout without sending first message
        await using (var phone2 = new FakePhone(fx.Server.FingerprintHex))
        {
            await phone2.ConnectAsync(fx.Server.ActualWssPort);
            var (code, _) = await phone2.WaitForCloseAsync();
            Assert.Equal(ProtocolCloseCodes.MissingAuth, code);
        }
    }

    [Fact]
    public async Task Heartbeat_Ping_ReturnsPongWithSameTimestamp()
    {
        await using var fx = new TestFixture();
        await fx.Server.StartAsync();

        var token = fx.Pairing.CreateToken().Token;
        await using var phone = new FakePhone(fx.Server.FingerprintHex);
        await phone.ConnectAsync(fx.Server.ActualWssPort);
        using var _ = await phone.PairAsync(token);

        const long ts = 1765350000123;
        await phone.SendJsonAsync(new { type = "ping", t = ts });
        using var pong = await phone.ReceiveJsonAsync();
        Assert.Equal("pong", pong.RootElement.GetProperty("type").GetString());
        Assert.Equal(ts, pong.RootElement.GetProperty("t").GetInt64());
    }

    [Fact]
    public async Task Status_Notifications_ScreenFrame_And_Tap_WorkEndToEnd()
    {
        await using var fx = new TestFixture();
        await fx.Server.StartAsync();

        var token = fx.Pairing.CreateToken().Token;
        await using var phone = new FakePhone(fx.Server.FingerprintHex);
        await phone.ConnectAsync(fx.Server.ActualWssPort);
        using var _ = await phone.PairAsync(token);

        var session = fx.Server.GetSession(phone.DeviceId!)!;
        var statusTcs = new TaskCompletionSource<DeviceStatusDto>();
        var notifTcs = new TaskCompletionSource<NotificationDto>();
        var frameTcs = new TaskCompletionSource<byte[]>();

        session.StatusUpdated += (_, s) => statusTcs.TrySetResult(s);
        session.NotificationPosted += (_, n) => notifTcs.TrySetResult(n);
        session.ScreenFrameReceived += (_, f) => frameTcs.TrySetResult(f);

        await phone.SendJsonAsync(new
        {
            type = "status",
            battery = 87,
            charging = true,
            network = "wifi",
            permissions = new { notifications = true, accessibility = true },
            screen = new { state = "idle", width = 0, height = 0 }
        });

        var status = await statusTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(87, status.Battery);
        Assert.True(status.Charging);
        Assert.Equal("wifi", status.Network);

        await phone.SendJsonAsync(new
        {
            type = "notif",
            key = "0|com.whatsapp|1|null|10123",
            pkg = "com.whatsapp",
            app = "WhatsApp",
            title = "Ali",
            text = "Selam",
            time = 1765350000000L,
            actions = new[] { new { i = 0, title = "Yanıtla", reply = true } }
        });

        var notif = await notifTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("Ali", notif.Title);
        Assert.Single(session.Notifications);

        // Start screen + send binary 0x01 frame
        await session.StartScreenAsync(1280, 12, 60);
        using var startMsg = await phone.ReceiveJsonAsync();
        Assert.Equal("screen_start", startMsg.RootElement.GetProperty("type").GetString());
        Assert.Equal(1280, startMsg.RootElement.GetProperty("maxSize").GetInt32());

        var fakeJpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0xFF, 0xD9 };
        await phone.SendScreenFrameAsync(fakeJpeg);
        var receivedFrame = await frameTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(fakeJpeg, receivedFrame);

        // Tap message shape
        await session.TapAsync(0.5, 0.3);
        using var tapMsg = await phone.ReceiveJsonAsync();
        Assert.Equal("tap", tapMsg.RootElement.GetProperty("type").GetString());
        Assert.Equal(0.5, tapMsg.RootElement.GetProperty("x").GetDouble(), 4);
        Assert.Equal(0.3, tapMsg.RootElement.GetProperty("y").GetDouble(), 4);
    }

    [Fact]
    public async Task FileDownload_And_FileUpload_ChunkedSha256_RoundTrip()
    {
        await using var fx = new TestFixture();
        await fx.Server.StartAsync();

        var token = fx.Pairing.CreateToken().Token;
        await using var phone = new FakePhone(fx.Server.FingerprintHex);
        await phone.ConnectAsync(fx.Server.ActualWssPort);
        using var _ = await phone.PairAsync(token);

        var session = fx.Server.GetSession(phone.DeviceId!)!;

        // 1. Download round trip (600 KiB -> multiple 256 KiB chunks)
        var downloadBytes = RandomNumberGenerator.GetBytes(600 * 1024);
        var downloadSha = Convert.ToHexStringLower(SHA256.HashData(downloadBytes));
        var destPath = Path.Combine(fx.TempDir, "downloaded.bin");

        var downloadTask = session.DownloadFileAsync("images", 1234, destPath);

        using var getMsg = await phone.ReceiveJsonAsync();
        Assert.Equal("file_get", getMsg.RootElement.GetProperty("type").GetString());
        var dlId = getMsg.RootElement.GetProperty("id").GetString()!;

        await phone.SendJsonAsync(new { type = "file_begin", id = dlId, name = "test.bin", size = downloadBytes.Length });
        for (var offset = 0; offset < downloadBytes.Length; offset += BinaryFraming.FileChunkSize)
        {
            var len = Math.Min(BinaryFraming.FileChunkSize, downloadBytes.Length - offset);
            await phone.SendDownloadChunkAsync(dlId, downloadBytes.AsSpan(offset, len));
        }
        await phone.SendJsonAsync(new { type = "file_end", id = dlId, sha256 = downloadSha });

        await downloadTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(downloadBytes, await File.ReadAllBytesAsync(destPath));

        // 2. Upload round trip (600 KiB -> multiple 0x03 chunks)
        var uploadBytes = RandomNumberGenerator.GetBytes(600 * 1024);
        var srcPath = Path.Combine(fx.TempDir, "upload.bin");
        await File.WriteAllBytesAsync(srcPath, uploadBytes);

        var uploadTask = session.UploadFileAsync(srcPath, "application/octet-stream");

        using var beginMsg = await phone.ReceiveJsonAsync();
        Assert.Equal("file_put_begin", beginMsg.RootElement.GetProperty("type").GetString());
        var ulId = beginMsg.RootElement.GetProperty("id").GetString()!;
        Assert.Equal(uploadBytes.Length, beginMsg.RootElement.GetProperty("size").GetInt64());

        using var receivedUpload = new MemoryStream();
        string? receivedSha = null;
        while (true)
        {
            var (frameType, payload) = await phone.ReceiveRawAsync();
            if (frameType == WebSocketMessageType.Binary)
            {
                Assert.True(BinaryFraming.TryParseIdPayload(payload, out var kind, out var chunkId, out var data));
                Assert.Equal(BinaryFrameKind.FileUploadChunk, kind);
                Assert.Equal(ulId, chunkId);
                receivedUpload.Write(data);
            }
            else if (frameType == WebSocketMessageType.Text)
            {
                using var endDoc = JsonDocument.Parse(payload);
                Assert.Equal("file_put_end", endDoc.RootElement.GetProperty("type").GetString());
                receivedSha = endDoc.RootElement.GetProperty("sha256").GetString();
                break;
            }
        }

        Assert.Equal(uploadBytes, receivedUpload.ToArray());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(uploadBytes)), receivedSha);

        await phone.SendJsonAsync(new { type = "file_put_result", id = ulId, ok = true, error = (string?)null });
        await uploadTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task LandingPage_ContainsIntentLink_And_Returns410AfterUse()
    {
        var fakeApk = Path.Combine(Path.GetTempPath(), $"sb-apk-{Guid.NewGuid():N}.apk");
        await File.WriteAllBytesAsync(fakeApk, Encoding.UTF8.GetBytes("PK-fake-apk"));
        try
        {
            await using var fx = new TestFixture(apkPath: fakeApk);
            await fx.Server.StartAsync();

            var token = fx.Pairing.CreateToken().Token;
            using var http = new HttpClient();
            var html = await http.GetStringAsync($"http://127.0.0.1:{fx.Server.ActualHttpPort}/p/{token}");

            Assert.Contains($"intent://pair?t={Uri.EscapeDataString(token)}", html);
            Assert.Contains($"fp={fx.Server.FingerprintHex}", html);
            Assert.Contains($"h=", html);
            Assert.Contains("package=dev.syncbridge.agent", html);

            var apkResp = await http.GetAsync($"http://127.0.0.1:{fx.Server.ActualHttpPort}/p/{token}/apk");
            Assert.Equal(HttpStatusCode.OK, apkResp.StatusCode);
            Assert.Equal("application/vnd.android.package-archive", apkResp.Content.Headers.ContentType?.MediaType);

            // Use the token via pairing
            await using var phone = new FakePhone(fx.Server.FingerprintHex);
            await phone.ConnectAsync(fx.Server.ActualWssPort);
            using var _ = await phone.PairAsync(token);

            // Landing page must now return 410 Gone
            var goneResp = await http.GetAsync($"http://127.0.0.1:{fx.Server.ActualHttpPort}/p/{token}");
            Assert.Equal(HttpStatusCode.Gone, goneResp.StatusCode);
        }
        finally
        {
            try { File.Delete(fakeApk); } catch { }
        }
    }
}
