# Detaylı Teknik Mimari Tasarım Dokümanı
## Genel Amaçlı Açık Kaynak Android ↔ Windows 11 Uzaktan Yönetim, Sanal Ekran ve Senkronizasyon Platformu

> [!NOTE]
> Bu doküman, projenin yalnızca Samsung Galaxy A15'e değil, **Android 10+ çalışan tüm modern Android cihazlara** (Samsung One UI, Xiaomi HyperOS/MIUI, Google Pixel/AOSP, OnePlus/Oppo ColorOS vb.) uyumlu, açık kaynaklı ve üretime hazır teknik mimarisini tanımlar.

---

## 1. Mimari Paradigma: Üç Düzlemli (Three-Plane) Hibrit Tasarım

Android işletim sisteminin güvenlik sınırları (MediaProjection'ın her oturumda onay istemesi, reboot sonrası ADB'nin kapanması, `FLAG_SECURE` koruması ve üretici pil kısıtlamaları) nedeniyle sistem **üç bağımsız düzleme** ayrılır. Böylece bir düzlemdeki kısıtlama diğer düzlemleri çökertmez:

1. **Kontrol ve Veri Düzlemi (Control & Data Plane — Her Zaman Aktif):**
   - Android Agent (Kotlin `ForegroundService`) ↔ Windows İstemcisi (C# .NET 8) arasında **mTLS 1.3 üzerinde gRPC (HTTP/2 + Protobuf)** bağlantısı.
   - Reboot sonrası ve mobil veride **%100 otomatik** ayağa kalkar.
   - Görevleri: Eşleştirme, kalp atışı (heartbeat), cihaz yetenek profili, bildirimler ve `RemoteInput` yanıtlama, SMS, MediaStore/SAF çift yönlü dosya senkronizasyonu, dinamik ADB port bildirimi.
2. **Medya ve Giriş Düzlemi (Media & Input Plane — Çift Motorlu):**
   - **Birincil Motor (`scrcpy` ≥ 3.0, test edilen 5.0.1):** ADB üzerinden `scrcpy-server` ile donanım hızlandırmalı H.264/H.265/AV1 akışı, düşük gecikmeli UHID klavye/fare, **Mod A (Bağımsız Sanal Ekran)** ve **ekran kapalı (`-S`)** çalışma.
   - **Yedek Motor (WebRTC + `MediaProjection` + `AccessibilityService`):** ADB'nin etkin olmadığı durumlarda (ör. saf mobil veride cihaz yeniden başlatıldığında) devreye giren DTLS-SRTP video + SCTP DataChannel dokunma enjeksiyonu (yalnızca Mod B gerçek ekran, Android 14+ tek tık oturum onayı gerektirir).
3. **Taşıma / Ağ Düzlemi (Pluggable Transport Plane):**
   - Üst katmanlar fiziksel ağdan (LAN, 4G/5G, CGNAT) tamamen soyutlanır.
   - `ITransportProvider` arayüzü altında: **LAN (mDNS)** → **Tailscale / WireGuard Mesh** → **Self-Hosted WebRTC/Relay** öncelik sırasıyla otomatik seçim (failover) yapılır.

```mermaid
flowchart TB
    subgraph CP["1. Kontrol & Veri Düzlemi (gRPC / mTLS 1.3)"]
        direction LR
        W_CTRL["Windows Core Service\n(C# .NET 8 + SQLite)"] <-->|"Protobuf Bi-Di Stream"| A_CTRL["Android SyncAgent\n(Kotlin ForegroundService + Room)"]
    end

    subgraph MP["2. Medya & Giriş Düzlemi (Çift Motorlu)"]
        direction LR
        W_SCR["scrcpy Host / HwndHost\n(Mod A Sanal & Mod B Gerçek)"] <-->|"ADB Tüneli\n(H.264/H.265 + UHID)"| A_SCR["adbd + scrcpy-server\n(SurfaceControl / VirtualDisplay)"]
        W_RTC["WebRTC Yedek İstemci"] <-.->|"DTLS-SRTP + DataChannel\n(ADB Yoksa)"| A_RTC["MediaProjection +\nAccessibilityService"]
    end

    subgraph TP["3. Taşıma Düzlemi (Pluggable Transport)"]
        direction LR
        T_LAN["LAN / Wi-Fi\n(mDNS Otomatik Keşif)"]
        T_VPN["Tailscale / WireGuard\n(100.x.y.z Şifreli Mesh)"]
        T_REL["Opsiyonel STUN/TURN Relay\n(VPN Olmayan Ağlar)"]
    end

    CP --> TP
    MP --> TP
```

---

## 2. Protokol ve API Sözleşmesi (Protobuf / gRPC Tasarımı)

Tek doğruluk kaynağı olarak `protocol/sync_protocol.proto` dosyası hem C# (`Grpc.Tools`) hem Kotlin (`protobuf-gradle-plugin` + `grpc-kotlin`) tarafında otomatik kod üretir.

### 2.1. Servis Tanımları

```protobuf
syntax = "proto3";
package syncbridge.v1;

// 1. Tek kullanımlık güvenli eşleştirme
service PairingService {
  rpc CompletePairing (PairingRequest) returns (PairingResponse);
  rpc RevokeDevice (RevokeRequest) returns (Ack);
}

// 2. Kalıcı çift yönlü kontrol akışı (Heartbeat, ADB portu, yetenekler, komutlar)
service ControlService {
  rpc SessionStream (stream DeviceEvent) returns (stream HostCommand);
  rpc GetCapabilities (Empty) returns (DeviceCapabilities);
}

// 3. Bildirimler ve RemoteInput yanıtlama
service NotificationService {
  rpc StreamNotifications (Empty) returns (stream NotificationEvent);
  rpc ReplyNotification (NotificationReplyRequest) returns (Ack);
  rpc DismissNotification (NotificationDismissRequest) returns (Ack);
}

// 4. SMS köprüsü (isteğe bağlı, kullanıcı iznine bağlı)
service SmsService {
  rpc ListThreads (SmsQuery) returns (SmsThreadList);
  rpc SendSms (SendSmsRequest) returns (Ack);
}

// 5. Çift yönlü parçalı dosya senkronizasyonu
service FileSyncService {
  rpc GetDirectoryDelta (DeltaRequest) returns (DeltaResponse);
  rpc DownloadFile (FileRangeRequest) returns (stream FileChunk);
  rpc UploadFile (stream FileChunk) returns (FileTransferResult);
}
```

### 2.2. Kritik Veri Modelleri

* **`DeviceCapabilities`:** Bağlanan her cihazın otomatik profilini taşır:
  - `model`, `manufacturer`, `oem_ui` (`ONE_UI`, `HYPER_OS`, `AOSP`, `COLOR_OS`), `android_api_level`, `ram_mb`
  - `supported_video_codecs` (örn. `c2.mtk.avc.encoder`, `c2.qti.hevc.encoder`)
  - `supports_virtual_display` (API >= 29 + test sonucu), `has_write_secure_settings`, `adb_wireless_port` (dinamik port), `battery_unrestricted`
* **`FileChunk`:** `transfer_id`, `relative_path`, `offset_bytes`, `total_bytes`, `bytes data` (varsayılan 1 MB), `blake3_hash`. Bağlantı koptuğunda `offset_bytes` üzerinden kaldığı yerden devam eder.

---

## 3. Güvenlik, Kriptografi ve Eşleştirme Mimarisi

Sistem, "sıfır güven" (zero-trust) ve "en az yetki" (least privilege) prensipleriyle tasarlanır:

### 3.1. Anahtar Yönetimi ve Kimlik Doğrulama
| Taraf | Anahtar Üretimi | Depolama | Kimlik Doğrulama |
| :--- | :--- | :--- | :--- |
| **Android** | ECDSA P-256 (Android Keystore) | Donanım TEE / StrongBox (`KeyGenParameterSpec`, dışa aktarılamaz) | İstemci X.509 sertifikası (mTLS 1.3) |
| **Windows** | ECDSA P-256 (CNG / .NET `ECDsa`) | Windows **DPAPI** (`CurrentUser`) ile şifreli yerel dosya | Sunucu/İstemci X.509 sertifikası (mTLS 1.3) |

### 3.2. Tek Kullanımlık Eşleştirme Akışı
1. Windows istemcisi `32 byte` (256-bit) CSPRNG `pairing_token` üretir ve bellek içi TTL zamanlayıcısını **10 dakika** olarak ayarlar.
2. Kullanıcıya tek kullanımlık kurulum bağlantısı sunulur:
   - **Aynı LAN'da:** `https://<lan-ip>:<port>/pair/<token>`
   - **Farklı Ağda:** Tailscale Funnel veya hafif kendi kurulum relay'i üzerinden `https://<endpoint>/pair/<token>`
3. Telefonda açılan web sayfası:
   - İmzalı `Agent.apk` dosyasını ve SHA-256 doğrulama özetini indirir.
   - Kurulum sonrası tek dokunuşla `syncbridge://pair?host=<addr>&token=<token>&fp=<pc_cert_sha256>` Deep Link'ini tetikler.
4. Android uygulaması TLS el sıkışmasında sunucu sertifikasının parmak izini `fp` ile eşleştirir (MITM'i tamamen engeller), kendi açık anahtarını `CompletePairing` ile gönderir.
5. Windows `pairing_token`'ı doğrular, **anında siler (tek kullanım)**, cihazın sertifikasını `Devices` tablosuna pinler ve eşleştirmeyi kalıcı hale getirir.

### 3.3. Şeffaflık ve İptal (Revocation)
- **Erişim İptali:** Her iki tarafta da "Cihazı Kaldır / Erişimi İptal Et" butonu vardır. İptal edilen cihazın sertifika parmak izi `revoked_certs` tablosuna alınır, aktif gRPC ve ADB oturumları anında kesilir.
- **Zorunlu Sistem Göstergeleri:** Android'de kalıcı Foreground Service bildirimi, aktif ekran aktarımında sistem simgesi ve uygulama içi "Verilen İzinler ve Aktif Oturumlar" denetim ekranı her zaman görünürdür.

---

## 4. Windows 11 İstemci Mimarisi (C# / .NET 8 / WPF)

### 4.1. Modüler Çözüm (Solution) Yapısı
```text
desktop/
├── SyncBridge.Core/             # İş mantığı, durum makineleri, cihaz profilleri, kripto
├── SyncBridge.Protocol/         # Protobuf'tan üretilen gRPC istemci/sunucu sınıfları
├── SyncBridge.Transport/        # LAN (mDNS), Tailscale CLI/API, WireGuard, Relay sağlayıcıları
├── SyncBridge.ScrcpyHost/       # ADB & scrcpy süreç yöneticisi, komut üretici, HwndHost gömme
├── SyncBridge.Storage/          # SQLite (EF Core / Dapper) veri erişim katmanı
└── SyncBridge.Desktop.Wpf/      # WPF + WPF-UI (Fluent Design) arayüzü, Sistem Tepsisi, Toast
```

### 4.2. Bağlantı ve Otomatik Yeniden Bağlanma Durum Makinesi

```mermaid
stateDiagram-v2
    [*] --> Disconnected
    Disconnected --> Discovering : Uygulama Açıldı / Ağ Değişti
    Discovering --> Connecting : LAN IP veya Tailscale IP Bulundu
    Discovering --> Disconnected : Cihaz Çevrimdışı (Backoff 5s..60s)
    Connecting --> Authenticating : TCP/TLS Kuruldu
    Authenticating --> Connected : mTLS Sertifika Pin Doğrulandı
    Authenticating --> Revoked : Sertifika Reddedildi
    Connected --> Reconnecting : Heartbeat Zaman Aşımı (15s) / Soket Koptu
    Reconnecting --> Discovering : Üstel Geri Çekilme (2s, 4s, 8s, 16s, 30s)
    Connected --> Disconnected : Kullanıcı Bağlantıyı Kesti
```

### 4.3. `scrcpy` Entegrasyonu ve Çoklu Pencere Yönetimi (`SyncBridge.ScrcpyHost`)
* **`ScrcpyCommandBuilder`:** Bağlanan cihazın `DeviceCapabilities` nesnesine göre otomatik optimal komut üretir:
  - *Mod B (Gerçek Ekran):* `scrcpy -s <target> --video-codec=h264 --max-size=1080 --video-bit-rate=4M --keyboard=uhid --mouse=uhid [--turn-screen-off]`
  - *Mod A (Bağımsız Sanal Ekran):* `scrcpy -s <target> --new-display=720x1280/240 --start-app=<pkg> --display-ime-policy=local --keyboard=uhid` (One UI tespit edilirse `--flex-display` eklenir; 4 GB RAM cihazlarda çözünürlük otomatik 720p@30fps ile sınırlandırılır).
* **Pencere Modları:**
  - *Gömülü Mod:* WPF `HwndHost` + Win32 `SetParent` ile ana pencere içine yerleştirme.
  - *Bağımsız Uygulama Penceresi Modu:* Her sanal ekran uygulamasını (ör. Telegram ayrı pencere, Instagram ayrı pencere) Windows görev çubuğunda doğal bir masaüstü uygulaması gibi açma.
* **Kopan Akış Toparlanması:** `scrcpy.exe` sıfır dışı çıkış koduyla kapandığında, `ControlService` üzerinden cihazın güncel ADB portu sorgulanır ve akış kullanıcı müdahalesi olmadan yeniden başlatılır.

### 4.4. Windows SQLite Şeması (Özet)
- `devices (id, name, model, oem_ui, cert_fingerprint, tailscale_ip, lan_ip, last_seen, is_revoked)`
- `device_capabilities (device_id, api_level, ram_mb, supports_virtual_display, codecs_json, quirks_json)`
- `sync_pairs (id, device_id, android_tree_uri, windows_local_path, direction, wifi_only)`
- `file_index (id, pair_id, rel_path, size_bytes, mtime_utc, blake3_hash, sync_state)`
- `audit_log (id, device_id, event_type, timestamp_utc, details_json)`

---

## 5. Android Agent Mimarisi (Kotlin / Jetpack Compose)

### 5.1. Bileşen ve Yaşam Döngüsü Tasarımı
```text
android/app/src/main/java/dev/syncbridge/agent/
├── core/
│   ├── crypto/          # Android Keystore (ECDSA P-256), mTLS SSLContext
│   ├── capability/      # CapabilityDetector (MediaCodec, RAM, API, OEM)
│   └── oem/             # OemQuirkRegistry (Samsung, Xiaomi, Pixel, ColorOS)
├── service/
│   ├── SyncForegroundService.kt   # Ana kalıcı servis (connectedDevice|dataSync)
│   ├── BootReceiver.kt            # BOOT_COMPLETED + ACTION_USER_UNLOCKED
│   ├── NetworkMonitor.kt          # ConnectivityManager.NetworkCallback
│   └── AdbBootstrapManager.kt     # WRITE_SECURE_SETTINGS ile Wi-Fi ADB yönetimi
├── features/
│   ├── filesync/        # MediaStoreScanner, SafTreeManager, DeltaEngine, ChunkStreamer
│   ├── notifications/   # SyncNotificationListener, RemoteInputDispatcher
│   ├── sms/             # SmsRepository, SmsBroadcastReceiver (opsiyonel)
│   └── fallbackscreen/  # MediaProjection + AccessibilityService (WebRTC yedek motor)
├── data/                # Room DB (file_index, paired_hosts, audit_log)
└── ui/                  # Jetpack Compose (Eşleştirme, İzin Sihirbazı, OEM Rehberi, Durum)
```

### 5.2. OEM Uyumluluk Motoru (`OemQuirkRegistry`)
Genel amaçlı kullanımın başarısı üretici kısıtlamalarını akıllıca yönetmeye bağlıdır:

| Üretici / Arayüz | Tespit Yöntemi | Otomatik Uygulanan Profil ve Kullanıcı Rehberi |
| :--- | :--- | :--- |
| **Samsung (One UI)** | `ro.build.version.oneui` / `manufacturer == "samsung"` | Pil: "Kısıtlanmamış" + Uyuyan uygulamalardan hariç tutma rehberi; `scrcpy` için `--flex-display` + `--display-ime-policy=local`. |
| **Xiaomi / Poco / Redmi (HyperOS / MIUI)** | `ro.miui.ui.version.name` | "Otomatik Başlatma (Autostart)" + Geliştirici Seçenekleri'nde "USB Hata Ayıklama (Güvenlik Ayarları)" (dokunma enjeksiyonu için zorunlu!) kontrolü. |
| **Google Pixel / AOSP / Motorola** | Standart AOSP | Doğrudan standart `--new-display` ve minimum pil istisnası. |
| **Oppo / OnePlus / Realme (ColorOS / OxygenOS)** | `ro.build.version.oplusrom` | "Arka planda çalışma izni" + "İzin izlemeyi devre dışı bırak" kontrolü. |

### 5.3. Reboot Sonrası Toparlanma ve ADB Yönetimi (`AdbBootstrapManager`)
1. Telefon yeniden başladığında `BOOT_COMPLETED` / `ACTION_USER_UNLOCKED` (kullanıcı ilk kilidi açtığında) `SyncForegroundService` başlar.
2. `NetworkMonitor` aktif internet (Wi-Fi veya 4G/5G) tespit ettiğinde gRPC kontrol kanalı otomatik olarak Windows'a bağlanır → **Bildirimler, SMS ve Dosya Senkronizasyonu anında hazırdır.**
3. **ADB Durumu Kontrolü:**
   - Eğer cihaz **Wi-Fi**'da ise ve kullanıcı kurulumda bir kez `WRITE_SECURE_SETTINGS` iznini verdiyse, `AdbBootstrapManager` `Settings.Global.putInt("adb_wifi_enabled", 1)` çağırır, Android `NsdManager` ile yerel `_adb-tls-connect._tcp` servisinin dinamik portunu okur ve `ControlService` üzerinden Windows'a bildirir → **`scrcpy` otomatik bağlanır.**
   - Eğer cihaz **yalnızca mobil veride** yeniden başladıysa, `AdbBootstrapManager` Windows'a `adb_state = UNAVAILABLE_CELLULAR_REBOOT` durumunu bildirir; Windows arayüzü kullanıcıya açıkça *"Telefon mobil veride yeniden başlatıldı; dosya ve bildirimler aktif, canlı ekran için Wi-Fi bekleniyor veya Yedek WebRTC Modu başlatılabilir"* bilgisini gösterir.

### 5.4. Dosya Senkronizasyonu ve Çakışma Çözümleme
- **Değişiklik Algılama:** `MediaStore` için `ContentObserver`, SAF klasörleri için periyodik artımlı tarama (`WorkManager` + uygulama aktifken anlık tarama).
- **Delta Hesaplama:** İki taraf yalnızca değişen dosyaların `(rel_path, size, mtime, blake3)` listesini değiş tokuş eder.
- **Çakışma Politikası:** Aynı dosya iki tarafta da son senkronizasyondan sonra değişmişse, veri kaybını önlemek için eski sürüm üzerine yazılmaz; `dosya_conflict_<cihaz>_<tarih>.ext` kopyası oluşturulur ve kullanıcıya bildirilir.

---

## 6. Sanal Ekran (Mod A) ve Uygulama Oturumları Teknik Akışı

1. **Uygulama Kataloğu:** Android Agent, başlatılabilir uygulamaların listesini (`PackageManager.queryIntentActivities(ACTION_MAIN, CATEGORY_LAUNCHER)`) ve ikonlarını Windows'a gönderir.
2. **Sanal Ekranda Başlatma:** Kullanıcı Windows arayüzünde bir uygulamaya (ör. Telegram) tıkladığında:
   - `ScrcpyCommandBuilder`, cihazın RAM ve OEM profiline göre sanal ekran oturumu başlatır.
   - Uygulama telefonun kendi sandbox'ında çalıştığı için **mevcut oturum %100 korunur**.
3. **Eşzamanlı Çalışma Kuralları:**
   - *Farklı iki uygulama* (telefonda YouTube, PC sanal ekranında Telegram): Aynı anda bağımsız çalışır.
   - *Aynı uygulama* (telefonda açık olan Instagram'ı PC sanal ekranında açmak): Android Task mimarisi mevcut `Activity`'yi sanal ekrana taşır; aynı uygulamanın iki ayrı kopyası eşzamanlı çalışmaz.
4. **`FLAG_SECURE` ve Uyumluluk Şeffaflığı:**
   - Snapchat veya bankacılık uygulamaları gibi `FLAG_SECURE` kullanan ekranlarda siyah görüntü oluşması Android güvenlik tasarımının doğal sonucudur. Sistem bu uygulamaları uyumluluk veritabanında (`restricted_flag_secure`) işaretler ve kullanıcıya sahte destek vaat etmez.

---

## 7. Monorepo Yapısı ve GitHub Açık Kaynak Yol Haritası

```text
syncbridge/                       # (Seçilecek nihai repo adı)
├── desktop/                      # C# .NET 8 WPF Masaüstü İstemcisi
├── android/                      # Kotlin Jetpack Compose Android Agent
├── protocol/                     # Ortak .proto (gRPC) sözleşmeleri
├── tools/
│   └── compat-bench/             # Aşama 1: Herhangi bir Android cihazda otomatik
│                                 # sanal ekran, codec ve uygulama uyumluluk test aracı
├── docs/
│   ├── ARCHITECTURE.md           # Bu teknik mimari dokümanı
│   ├── SECURITY.md               # Tehdit modeli ve kriptografi detayı
│   └── COMPATIBILITY.md          # Topluluk cihaz uyumluluk tablosu (A15 dahil)
├── .github/workflows/            # CI: .NET build/test, Android APK build, Release
├── LICENSE                       # Apache-2.0 veya MIT
└── README.md                     # Kurulum, mimari diyagram ve katkı rehberi
```

### Önerilen Uygulama Sırası
1. **Aşama 1 (Şimdi Başlanabilir):** Geliştirme ortamının kurulması + Monorepo iskeleti + `protocol/` şemaları + **`tools/compat-bench`** (cihaz elinize geçtiğinde Galaxy A15'in donanım, `scrcpy --new-display`, ekran kapalı ve Instagram/WhatsApp/Snapchat/Telegram uyumluluğunu otomatik test edip raporlayacak araç).
2. **Aşama 2 (MVP Prototip):** Windows WPF arayüzü + Android APK + tek kullanımlık link eşleştirme (mTLS) + gömülü canlı ekran (`scrcpy`) ve fare/klavye kontrolü.
3. **Aşama 3 (Ağ & Dayanıklılık):** Tailscale entegrasyonu, otomatik yeniden bağlanma durum makinesi, `BOOT_COMPLETED` + `WRITE_SECURE_SETTINGS` toparlanma, OEM pil/izin sihirbazı.
4. **Aşama 4 (Tam Özellik Seti):** Çift yönlü MediaStore/SAF dosya senkronizasyonu, bildirimler + `RemoteInput` yanıtlama, opsiyonel SMS, Mod A/B uygulama başlatıcı.
5. **Aşama 5 (Sertleştirme & GitHub Yayını):** 24 saatlik Doze/pil/ağ geçiş stres testleri, `COMPATIBILITY.md` yayınlanması ve ilk v0.1.0 GitHub Release.
