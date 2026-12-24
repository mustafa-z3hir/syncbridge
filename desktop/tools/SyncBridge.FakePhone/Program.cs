using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SyncBridge.Host;
using SyncBridge.Host.Protocol;

namespace SyncBridge.FakePhone;

internal static partial class Program
{
    [GeneratedRegex(@"syncbridge://pair\?[^""'\s<>]+")]
    private static partial Regex DeepLinkRegex();

    private static async Task<int> Main(string[] args)
    {
        Console.WriteLine("SyncBridge FakePhone Demo");
        var url = args.Length > 0 ? args[0] : null;
        if (string.IsNullOrWhiteSpace(url))
        {
            Console.Write("Eşleştirme linkini yapıştırın (http://...:47800/p/...): ");
            url = Console.ReadLine()?.Trim();
        }
        if (string.IsNullOrWhiteSpace(url)) return 1;

        using var http = new HttpClient();
        var html = await http.GetStringAsync(url);
        var match = DeepLinkRegex().Match(html);
        if (!match.Success)
        {
            Console.Error.WriteLine("Sayfada syncbridge://pair linki bulunamadı (süresi dolmuş olabilir).");
            return 2;
        }

        var deepUri = new Uri(WebUtility.HtmlDecode(match.Value));
        var query = ParseQuery(deepUri.Query);
        var token = query["t"];
        var fp = query["fp"];
        var hostPort = query["h"].Split(',')[0];

        using var ws = new ClientWebSocket();
        ws.Options.RemoteCertificateValidationCallback = (_, cert, _, _) =>
            cert is not null && string.Equals(CertificateStore.ComputeSha256Hex(cert.GetRawCertData()), fp, StringComparison.OrdinalIgnoreCase);

        await ws.ConnectAsync(new Uri($"wss://{hostPort}/ws"), CancellationToken.None);
        await SendJson(ws, new
        {
            type = "pair",
            token,
            device = new DeviceInfoDto
            {
                Name = "Galaxy A15 (Demo)",
                Manufacturer = "samsung",
                Model = "SM-A155F",
                Android = "14",
                Sdk = 34,
                AppVersion = "0.1.0-demo"
            }
        });

        var pairedJson = await ReceiveJson(ws);
        Console.WriteLine("Eşleştirme yanıtı: " + pairedJson.RootElement.GetRawText());

        await SendStatus(ws, "idle", 0, 0);
        await SendJson(ws, new
        {
            type = "notif",
            key = "0|com.whatsapp|1|demo|1",
            pkg = "com.whatsapp",
            app = "WhatsApp",
            title = "Ahmet (Demo)",
            text = "Merhaba! A15 SyncBridge deneme bildirimi.",
            time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            actions = new[] { new { i = 0, title = "Yanıtla", reply = true } }
        });

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        var streaming = false;
        var lastTap = "Henüz dokunma yok";
        var frameLoop = Task.Run(async () =>
        {
            var tick = 0;
            while (!cts.IsCancellationRequested)
            {
                if (streaming && ws.State == WebSocketState.Open)
                {
                    var jpeg = RenderDemoFrame(450, 900, tick++, lastTap);
                    var payload = new byte[1 + jpeg.Length];
                    payload[0] = (byte)BinaryFrameKind.ScreenFrame;
                    jpeg.CopyTo(payload, 1);
                    await ws.SendAsync(payload, WebSocketMessageType.Binary, true, cts.Token);
                }
                await Task.Delay(120, cts.Token);
            }
        }, cts.Token);

        var pingLoop = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                await Task.Delay(20_000, cts.Token);
                await SendJson(ws, new { type = "ping", t = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
            }
        }, cts.Token);

        Console.WriteLine("Bağlı! Çıkmak için Ctrl+C basın.");
        while (!cts.IsCancellationRequested && ws.State == WebSocketState.Open)
        {
            try
            {
                var msg = await ReceiveJson(ws, cts.Token);
                var type = msg.RootElement.GetProperty("type").GetString();
                Console.WriteLine($"← {type}: {msg.RootElement.GetRawText()}");
                switch (type)
                {
                    case "screen_start":
                        streaming = true;
                        await SendStatus(ws, "streaming", 450, 900);
                        break;
                    case "screen_stop":
                        streaming = false;
                        await SendStatus(ws, "idle", 0, 0);
                        break;
                    case "tap":
                        lastTap = $"Tap ({msg.RootElement.GetProperty("x").GetDouble():F2}, {msg.RootElement.GetProperty("y").GetDouble():F2})";
                        break;
                    case "notif_reply":
                        await SendJson(ws, new { type = "notif_result", key = msg.RootElement.GetProperty("key").GetString(), ok = true });
                        break;
                    case "apps_list":
                        await SendJson(ws, new
                        {
                            type = "apps_result",
                            id = msg.RootElement.GetProperty("id").GetString(),
                            items = new[]
                            {
                                new { pkg = "org.telegram.messenger", label = "Telegram" },
                                new { pkg = "com.whatsapp", label = "WhatsApp" },
                                new { pkg = "com.instagram.android", label = "Instagram" }
                            }
                        });
                        break;
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { Console.WriteLine("Bağlantı kapandı: " + ex.Message); break; }
        }

        cts.Cancel();
        await Task.WhenAll(Task.WhenAny(frameLoop), Task.WhenAny(pingLoop));
        return 0;
    }

    private static byte[] RenderDemoFrame(int w, int h, int tick, string status)
    {
        using var bmp = new Bitmap(w, h);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.FromArgb(18, 24, 38));
        using var accent = new SolidBrush(Color.FromArgb(56, 189, 248));
        using var white = new SolidBrush(Color.White);
        using var muted = new SolidBrush(Color.LightGray);
        using var titleFont = new Font("Segoe UI", 22, FontStyle.Bold);
        using var bodyFont = new Font("Segoe UI", 14);

        g.DrawString("Galaxy A15 (Demo)", titleFont, white, 32, 60);
        g.DrawString(DateTime.Now.ToString("HH:mm:ss.f"), titleFont, accent, 32, 120);
        g.DrawString(status, bodyFont, muted, 32, 190);
        g.FillEllipse(accent, 40 + (tick * 15) % (w - 120), 320, 48, 48);

        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Jpeg);
        return ms.ToArray();
    }

    private static Task SendStatus(ClientWebSocket ws, string screenState, int w, int h) => SendJson(ws, new
    {
        type = "status",
        battery = 88,
        charging = true,
        network = "wifi",
        permissions = new
        {
            notifications = true,
            accessibility = true,
            batteryUnrestricted = true,
            media = true,
            postNotifications = true,
            overlay = true,
            writeSecureSettings = false
        },
        screen = new { state = screenState, width = w, height = h },
        adb = new { wifiEnabled = false, ip = "192.168.1.50", port = 0 }
    });

    private static Task SendJson(ClientWebSocket ws, object payload)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        return ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
    }

    private static async Task<JsonDocument> ReceiveJson(ClientWebSocket ws, CancellationToken ct = default)
    {
        var buf = new byte[64 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var r = await ws.ReceiveAsync(buf, ct);
            if (r.MessageType == WebSocketMessageType.Close) throw new WebSocketException("Closed");
            ms.Write(buf, 0, r.Count);
            if (r.EndOfMessage) break;
        }
        return JsonDocument.Parse(ms.ToArray());
    }

    private static Dictionary<string, string> ParseQuery(string q)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in q.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2) dict[Uri.UnescapeDataString(kv[0])] = Uri.UnescapeDataString(kv[1]);
        }
        return dict;
    }
}
