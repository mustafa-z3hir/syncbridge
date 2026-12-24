# SyncBridge Windows Masaüstü Uygulaması (`desktop/`)

SyncBridge masaüstü uygulaması, kullanıcının **kendi** Android cihazlarını Windows 11 bilgisayarından yönetmesi ve eşitlemesi için geliştirilmiş açık kaynaklı bir barındırıcı (host) ve WPF arayüzüdür.

## Mimari

- **`desktop/src/SyncBridge.Core`**: Mevcut ADB / `scrcpy` yardımcı katmanı (`AdbClient`, `DeviceProbe`, `OemDetector`, `ScrcpyCommandBuilder`).
- **`desktop/src/SyncBridge.Host`** (`net10.0`, `Microsoft.AspNetCore.App`): Arayüzden bağımsız gömülü Kestrel sunucusu ve protokol v1 uygulaması:
  - `CertificateStore`: İlk çalıştırmada `CN=SyncBridge-<machine>` ECDSA P-256 (10 yıl) kendinden imzalı sertifika üretir, PFX'i Windows DPAPI (`ProtectedData`, `CurrentUser`) ile şifreleyerek `%APPDATA%\SyncBridge\host-cert.pfx.dpapi` konumuna kaydeder; `SHA-256(DER)` küçük harf hex parmak izini sunar.
  - `DeviceRepository`: `%APPDATA%\SyncBridge\syncbridge.db` üzerinde SQLite (`Microsoft.Data.Sqlite`) ile `devices` ve `settings` tablolarını yönetir. Cihaz anahtarlarının yalnızca `SHA-256` özetini saklar ve sabit zamanlı (`FixedTimeEquals`) doğrulama yapar.
  - `PairingService`: 32 bayt rastgele `base64url` (43 karakter), 10 dakika geçerlilik süreli, tek kullanımlık eşleştirme belirteçleri üretir ve doğrular.
  - `AddressProvider`: LAN özel IPv4 adreslerini (192.168/10/172.16-31), Tailscale `100.64.0.0/10` CGNAT adreslerini ve isteğe bağlı kullanıcı adresini öncelik sırasıyla listeler; loopback, link-local ve sanal bağdaştırıcıları (vEthernet/WSL/VirtualBox/Hyper-V/Docker) atlar.
  - `SyncBridgeServer` & `DeviceConnection` & `DeviceSession`:
    - HTTP (`47800`): `/p/{token}` mobil uyumlu Türkçe/İngilizce HTML eşleştirme sayfası (`intent://` + `syncbridge://` bağlantıları, APK SHA-256, bilinmeyen kaynak talimatları; süresi dolmuş/kullanılmış belirteçlerde HTTP `410`) ve `/p/{token}/apk` (önce exe yanındaki `SyncBridge.apk`, yoksa `android/dist/SyncBridge.apk`).
    - HTTPS/WSS (`47801`): `/ws` WebSocket uç noktası. İlk mesaj `pair`/`hello` için 10 sn zaman aşımı (`4401`), hatalı anahtar/iptal (`4403`), çift bağlantı (`4409`), `ping`/`pong` kalp atışı, 60 sn sessizlik zaman aşımı, bağlantı başına tek yazıcı gönderim kuyruğu, ikili çerçeveleme (`0x01` ekran JPEG, `0x02` dosya indirme, `0x03` dosya yükleme, `0x04` küçük resim) ve yüksek seviyeli `DeviceSession` API'si.
  - `FirewallHelper`: Kullanıcının isteğiyle (`Güvenlik duvarı kuralı ekle`) yükseltilmiş (`runas`) `netsh advfirewall firewall add rule ... profile=private` komutunu çalıştırır.
- **`desktop/src/SyncBridge.Desktop`** (`net10.0-windows`, WPF + `NotifyIcon`):
  - Türkçe koyu tema arayüz, sol cihaz listesi, QR kodlu `Yeni cihaz ekle` penceresi (`QRCoder`), **Ekran** (başlat/durdur, kalite önayarları, fare/dokunma/uzun basma/kaydırma/klavye toplu metin), **Bildirimler** (yanıtla/aksiyon/kapat + sistem tepsisi balon bildirimi), **Dosyalar** (kök seçici, sayfalama, küçük resimler, klasöre indirme, sürükle-bırak yükleme), **Durum / İzinler**, **Gelişmiş (ADB)** (`AdvancedAdbView` yer tutucu).

## Çalıştırma ve Yayınlama

Geliştirme ortamında çalıştırmak için:

```powershell
dotnet run --project desktop/src/SyncBridge.Desktop/SyncBridge.Desktop.csproj
```

Tüm çözümü derlemek ve testleri çalıştırmak için:

```powershell
dotnet build SyncBridge.sln -c Release
dotnet test SyncBridge.sln -c Release
```

Tek dosya (self-contained) `win-x64` çalıştırılabilir paket üretmek için:

```powershell
dotnet publish desktop/src/SyncBridge.Desktop/SyncBridge.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o desktop/publish/win-x64
```

## Portlar ve Güvenlik Duvarı

- **47800/tcp (HTTP)**: Yalnızca eşleştirme açılış sayfası (`/p/{token}`) ve APK indirme (`/p/{token}/apk`).
- **47801/tcp (HTTPS/WSS)**: Kendinden imzalı ECDSA P-256 sertifikalı `/ws` WebSocket sunucusu.
- İlk çalıştırmada Windows Defender Güvenlik Duvarı uyarısı çıkabilir. İsteğe bağlı olarak sol alt köşedeki **Güvenlik duvarı kuralı ekle** düğmesi özel ağ profili için kural ekler.

## Veri Depolama

Tüm kalıcı veriler kullanıcı profili altında saklanır:
- Sertifika (DPAPI `CurrentUser` şifreli): `%APPDATA%\SyncBridge\host-cert.pfx.dpapi`
- SQLite veritabanı (cihazlar ve ayarlar): `%APPDATA%\SyncBridge\syncbridge.db`

## Test Kapsamı ve Sınırlamalar

- `SyncBridge.Core.Tests`: 19 birim testi (ADB ayrıştırıcıları, OEM algılama, `scrcpy` komut üretimi).
- `SyncBridge.Host.Tests`: Gerçek Kestrel sunucusuna (rastgele boş portlar + geçici DB/sertifika dizini) karşı çalışan `FakePhone` (`ClientWebSocket` + sertifika parmak izi sabitleme) ile 10 uçtan uca protokol testi (eşleştirme, belirteç tekrar kullanım/süre aşımı, `hello` doğrulama ve `4403`, cihaz iptali, çift bağlantı `4409`, eksik `hello` `4401`, `ping`/`pong`, durum/bildirim/ekran/dokunma, 256 KiB parçalı dosya indirme/yükleme + SHA-256 doğrulama, açılış sayfası `intent://` ve `410`).
- **Gerçek telefon olmadan test edilemeyenler**: Gerçek Android `MediaProjection` ekran yayını, `AccessibilityService` girdi enjeksiyonu, Android `MediaStore` içerik sağlayıcısı, gerçek cihaz üzerinde `intent://` derin bağlantı yönlendirmesi ve Android APK indirme/kurulum akışı.
