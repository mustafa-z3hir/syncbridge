using System.Net;
using System.Security.Cryptography;

namespace SyncBridge.Host;

public static class LandingPageRenderer
{
    public static string? ResolveApkPath(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
            return configuredPath;

        var nextToExe = Path.Combine(AppContext.BaseDirectory, "SyncBridge.apk");
        if (File.Exists(nextToExe))
            return nextToExe;

        // Walk up to find android/dist/SyncBridge.apk in dev/repo layout
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++)
        {
            var candidate = Path.Combine(dir.FullName, "android", "dist", "SyncBridge.apk");
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        return null;
    }

    public static string? ComputeFileSha256Hex(string filePath)
    {
        if (!File.Exists(filePath))
            return null;

        using var stream = File.OpenRead(filePath);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexStringLower(hash);
    }

    public static string BuildDeepLinkParams(string token, string fingerprintHex, IEnumerable<string> hostPorts, string pcName)
    {
        var t = Uri.EscapeDataString(token);
        var fp = Uri.EscapeDataString(fingerprintHex);
        var h = Uri.EscapeDataString(string.Join(",", hostPorts));
        var n = Uri.EscapeDataString(pcName);
        return $"t={t}&fp={fp}&h={h}&n={n}";
    }

    public static string BuildIntentUrl(string token, string fingerprintHex, IEnumerable<string> hostPorts, string pcName)
    {
        var qs = BuildDeepLinkParams(token, fingerprintHex, hostPorts, pcName);
        return $"intent://pair?{qs}#Intent;scheme=syncbridge;package=dev.syncbridge.agent;end";
    }

    public static string BuildFallbackSchemeUrl(string token, string fingerprintHex, IEnumerable<string> hostPorts, string pcName)
    {
        var qs = BuildDeepLinkParams(token, fingerprintHex, hostPorts, pcName);
        return $"syncbridge://pair?{qs}";
    }

    public static string RenderPairingPage(
        string token,
        string pcName,
        string fingerprintHex,
        IReadOnlyList<string> hostPorts,
        string? apkPath,
        string? apkSha256)
    {
        var encodedPcName = WebUtility.HtmlEncode(pcName);
        var intentUrl = WebUtility.HtmlEncode(BuildIntentUrl(token, fingerprintHex, hostPorts, pcName));
        var fallbackUrl = WebUtility.HtmlEncode(BuildFallbackSchemeUrl(token, fingerprintHex, hostPorts, pcName));
        var apkUrl = WebUtility.HtmlEncode($"/p/{Uri.EscapeDataString(token)}/apk");

        var apkSection = apkPath is not null
            ? $"""
               <a class="btn btn-primary" href="{apkUrl}">1. Uygulamayı indir (APK) / Download APK</a>
               <p class="meta">APK SHA-256: <code>{WebUtility.HtmlEncode(apkSha256 ?? "")}</code></p>
               """
            : """
               <div class="warn">
                 <strong>APK dosyası bulunamadı / APK not found</strong><br/>
                 Uygulama paketi (<code>SyncBridge.apk</code>) henüz bu bilgisayarda mevcut değil. Uygulama zaten telefonda kuruluysa aşağıdaki 2. adımla devam edebilirsiniz.
               </div>
               """;

        return $$"""
            <!doctype html>
            <html lang="tr">
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1" />
              <title>SyncBridge Eşleştirme — {{encodedPcName}}</title>
              <style>
                body { font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif; background: #0f172a; color: #e2e8f0; margin: 0; padding: 20px; }
                .card { max-width: 480px; margin: 0 auto; background: #1e293b; border-radius: 16px; padding: 24px; box-shadow: 0 10px 30px rgba(0,0,0,0.4); }
                h1 { font-size: 22px; margin: 0 0 8px; color: #f8fafc; }
                .sub { color: #94a3b8; font-size: 14px; margin: 0 0 20px; }
                .btn { display: block; text-align: center; text-decoration: none; padding: 14px 18px; border-radius: 10px; font-weight: 600; font-size: 16px; margin: 12px 0; }
                .btn-primary { background: #3b82f6; color: #ffffff; }
                .btn-secondary { background: #10b981; color: #ffffff; }
                .btn-outline { background: transparent; border: 1px solid #475569; color: #cbd5e1; font-size: 14px; padding: 10px 14px; }
                .meta { font-size: 12px; color: #94a3b8; word-break: break-all; }
                .warn { background: #451a03; border: 1px solid #d97706; color: #fde68a; padding: 12px; border-radius: 10px; font-size: 14px; margin: 12px 0; }
                .steps { background: #0f172a; border-radius: 10px; padding: 14px 16px; margin-top: 18px; font-size: 13px; color: #cbd5e1; line-height: 1.5; }
                code { background: #0f172a; padding: 2px 5px; border-radius: 4px; font-family: ui-monospace, monospace; }
              </style>
            </head>
            <body>
              <div class="card">
                <h1>SyncBridge Eşleştirme</h1>
                <p class="sub">Bilgisayar / PC: <strong>{{encodedPcName}}</strong></p>

                {{apkSection}}

                <a class="btn btn-secondary" href="{{intentUrl}}">2. Kurduktan sonra: Aç ve eşleştir / Open &amp; Pair</a>
                <a class="btn btn-outline" href="{{fallbackUrl}}">Alternatif bağlantı (syncbridge://)</a>

                <div class="steps">
                  <strong>Bilinmeyen kaynak izni / Install unknown apps:</strong><br/>
                  APK indirildikten sonra Android "Bilinmeyen uygulamalara izin ver" uyarısı gösterirse tarayıcınız için <em>Bu kaynaktan izin ver</em> seçeneğini açın, ardından kurup <strong>2.</strong> düğmeye dokunun.<br/><br/>
                  <small>Sertifika parmak izi (SHA-256): <code>{{WebUtility.HtmlEncode(fingerprintHex)}}</code></small>
                </div>
              </div>
            </body>
            </html>
            """;
    }

    public static string RenderExpiredPage(PairingTokenStatus status)
    {
        var reason = status == PairingTokenStatus.Used
            ? "Bu eşleştirme bağlantısı daha önce kullanıldı. / This pairing link has already been used."
            : "Bu eşleştirme bağlantısının süresi doldu veya geçersiz. / This pairing link has expired or is invalid.";

        return $$"""
            <!doctype html>
            <html lang="tr">
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1" />
              <title>SyncBridge — Bağlantı Geçersiz</title>
              <style>
                body { font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif; background: #0f172a; color: #e2e8f0; margin: 0; padding: 24px; }
                .card { max-width: 460px; margin: 40px auto; background: #1e293b; border-radius: 16px; padding: 24px; text-align: center; }
                h1 { font-size: 20px; color: #f87171; }
                p { color: #cbd5e1; font-size: 14px; line-height: 1.5; }
              </style>
            </head>
            <body>
              <div class="card">
                <h1>Bağlantı Geçersiz (410)</h1>
                <p>{{WebUtility.HtmlEncode(reason)}}</p>
                <p>Bilgisayarda "Yeni cihaz ekle" penceresinden yeni bir QR kod oluşturun.</p>
              </div>
            </body>
            </html>
            """;
    }
}
