# A15 SYNC — Kapsamlı Teknik Fizibilite Analizi ve Sistem Mimarisi

> [!NOTE]
> **Hedef Cihaz Varsayımı:** Bu doküman **Samsung Galaxy A15 4G** (MediaTek Helio G99, 4/6/8 GB RAM, 1080×2340 90Hz Super AMOLED, çıkış sürümü Android 14 / One UI 6.0; güncel güncellemelerle Android 15/16/17 – One UI 7–9 olasılığı) varsayımıyla hazırlanmıştır. Kesin model, RAM kapasitesi ve Android/One UI sürümü cihaz elde edildiğinde **Aşama 1 Doğrulama Testleri** ile kesinleştirilecektir.

---

## 1. Yönetici Özeti ve Kritik Mimari Gerçekler

A15 Sync projesinin tüm gereksinimleri teknik olarak incelendiğinde, **tek bir teknolojiyle (yalnızca ADB/scrcpy veya yalnızca Android APK) tüm hedeflerin eksiksiz karşılanamayacağı** ortaya çıkmaktadır. Bunun temel nedenleri Android 14–16 güvenlik kısıtlamalarıdır:

1. **Bağımsız Sanal Ekran (Mod A) ve Ekran Kapalı Çalışma:** Sıradan bir Android uygulaması (`MediaProjection` + `AccessibilityService`) üçüncü parti uygulamaları (Instagram, WhatsApp vb.) bağımsız bir sanal ekranda başlatamaz ve Android 14+ sürümünde her oturumda kullanıcıdan manuel ekran kaydı onayı ister. Bu yetenek yalnızca **ADB / `shell` yetkisiyle çalışan `scrcpy-server`** (veya Shizuku) ile mümkündür.
2. **Reboot Sonrası Otomatik Toparlanma ve Mobil Veri:** ADB Kablosuz Hata Ayıklama (`adb_wifi_enabled`), Android güvenliği gereği **yeniden başlatmada kapanır** ve yalnızca **Wi-Fi** bağlantısında aktif olur (mobil veride çalışmaz). Buna karşın normal bir Android APK servisi (Kotlin Foreground Service + Tailscale/WireGuard), reboot sonrasında ve mobil veride **otomatik olarak** ayağa kalkabilir.
3. **Çözüm — Hibrit (Çift Katmanlı) Mimari:**
   - **Kontrol ve Veri Katmanı (Her Zaman Aktif Android Agent):** Dosya senkronizasyonu, bildirimler, SMS, cihaz durumu, güvenli eşleştirme ve tünel yönetimi. Reboot'a dayanıklıdır, hem Wi-Fi hem mobil veride kesintisiz çalışır.
   - **Ekran ve Uzaktan Kontrol Katmanı (İki Motorlu):**
     - *Birincil Motor (`scrcpy` over Tailscale/WireGuard):* Düşük gecikme, sanal ekran (Mod A), ekran kapalı çalışma, yeniden onay gerektirmeyen akış.
     - *Yedek Motor (WebRTC + `MediaProjection` + `AccessibilityService`):* ADB'nin devrede olmadığı (ör. mobil veride telefonun yeniden başlatıldığı) durumlarda devreye girer; Android 14+ gereği telefonda tek dokunuşlu oturum onayı ister ve yalnızca gerçek ekranı (Mod B) yansıtır.

---

## 2. Özellik Bazlı Teknik Fizibilite Matrisi

Her özellik, talep edilen 5 değerlendirme kategorisine göre sınıflandırılmıştır:
- **[1] Kesinlikle yapılabilir**
- **[2] Büyük ölçüde yapılabilir**
- **[3] Cihaz üzerinde test edilmesi gerekiyor**
- **[4] Android veya uygulama kısıtlaması var**
- **[5] Alternatif teknik çözüm gerekiyor**

| Özellik | Kategori | Özet Gerekçe |
| :--- | :---: | :--- |
| Tek kullanımlık linkle APK kurulumu ve eşleştirme | **[1]** | Standart HTTPS tek kullanımlık token + Android App Links / Deep Link + mTLS/Ed25519 eşleştirme. |
| Canlı ekran aktarımı + fare/klavye (Mod B – Gerçek Ekran) | **[1]** | `scrcpy` ile ultra düşük gecikmeli ve kararlı. |
| Bağımsız sanal ekran (Mod A – `scrcpy --new-display`) | **[3] & [4]** | Android 14+ destekler; ancak One UI pencere yöneticisi zorunlu tam ekran davranışı ve uygulama bazlı uyumsuzluklar A15 üzerinde test edilmelidir. |
| Fiziksel ekran kapalıyken çalışma (`--turn-screen-off`) | **[2] & [3]** | `scrcpy -S` AMOLED ekranda çok verimlidir; ancak ekran kilitlenince (Keyguard) dokunma/uygulama kısıtları ve MediaTek/One UI davranışı test edilmelidir. |
| Mevcut uygulama oturumları (Instagram, WhatsApp, Telegram) | **[2] & [3]** | Oturum korunur (uygulama zaten telefonda çalışır); ancak aynı uygulamanın eşzamanlı iki ekranda çalışması Android Task mimarisi gereği sınırlıdır. |
| Snapchat canlı ekran / sanal ekran | **[4]** | `FLAG_SECURE` ve ekran kaydı tespiti (bildirim/siyah ekran) nedeniyle rootsuz ortamda ciddi uygulama kısıtlaması vardır. |
| Dosya ve medya senkronizasyonu (MediaStore + SAF) | **[1]** | MediaStore + SAF + `ContentObserver` + delta senkronizasyon ile eksiksiz yapılabilir. |
| Bildirim görüntüleme ve desteklenenlerde yanıtlama | **[1]** | `NotificationListenerService` + `Notification.Action.getRemoteInputs()` ile tam destek. |
| SMS okuma ve gönderme | **[2] & [4]** | Sideload APK'da `READ_SMS`/`SEND_SMS` çalışır; ancak Android 13+ "Kısıtlı Ayarlar" (Restricted Settings) manuel onayı ve Samsung güvenlik uyarıları gerekir. |
| İnternet üzerinden farklı ağlardan erişim (Mobil ↔ Ev) | **[1]** | Tailscale / WireGuard + STUN/TURN (DERP) ile ADB portları internete açılmadan güvenli tünel kurulur. |
| Reboot sonrası otomatik yeniden bağlanma (Agent: Dosya/Bildirim) | **[2]** | `BOOT_COMPLETED` + Foreground Service + Samsung pil istisnası ile çalışır (ilk kilit açma sonrası tam erişim). |
| Reboot sonrası otomatik yeniden bağlanma (ADB / scrcpy) | **[4] & [5]** | Rootsuz Android'de reboot sonrası ADB kapanır. Wi-Fi'da tek seferlik `WRITE_SECURE_SETTINGS` izniyle otomatik açılabilir; saf mobil veride alternatif mimari gerekir. |

---

## 3. Her Özellik İçin Detaylı Teknik İnceleme

### 3.1. Temel Kurulum ve Güvenli Eşleştirme Sistemi — `[1] Kesinlikle yapılabilir`

* **Teknik Mekanizma:**
  1. Windows uygulaması yerel (veya kişisel relay/tünel üzerinden erişilebilir) bir HTTPS uç noktası üzerinde 10 dakika geçerli, kriptografik olarak rastgele 256-bit tek kullanımlık eşleştirme jetonu (`pairing_token`) ve istemci açık anahtarı parmak izi (`pc_pubkey_fp`) üretir.
  2. Oluşturulan kişiye özel bağlantı (ör. `https://<relay-veya-tailscale-funnel>/pair/<token>`) telefona gönderilir.
  3. Telefonda açılan sayfa, imzalı `A15Sync.apk` dosyasını indirir ve kurulum sonrası uygulamayı açan bir Deep Link (`a15sync://pair?token=...&fp=...`) veya pano/QR aktarımı sunar.
  4. Uygulama ilk açılışta Android Keystore içinde donanım destekli (TEE/StrongBox varsa) bir **Ed25519 / ECDSA P-256** anahtar çifti üretir, `pairing_token` ile Windows uygulamasına bağlanır, karşılıklı sertifika/anahtar doğrulaması (mTLS) yapar ve cihazı kalıcı olarak kaydeder.
  5. Kullanıcı gerekli Android izinlerini (Bildirim Erişimi, Depolama/SAF, Pil Optimizasyonu muafiyeti, isteğe bağlı SMS ve Accessibility) uygulama içindeki şeffaf izin sihirbazından kendisi onaylar.
* **Gerekli API'ler:** Android Keystore (`KeyGenParameterSpec`), `Intent.ACTION_VIEW` (Deep Link), `PackageInstaller` (sadece standart sistem kurulum akışı), Windows tarafında Kestrel (ASP.NET Core embedded) + X.509 / mTLS.
* **Alternatif Yöntemler:** Kurulum sayfası için Tailscale Funnel veya hafif bir self-hosted relay (Cloudflare Tunnel / VPS) kullanılabilir; böylece telefon ve PC kurulum anında aynı Wi-Fi'da olmasa bile APK indirilebilir.
* **Dezavantajlar:** Sideload (Play Store dışı) APK kurulumunda Samsung One UI'da "Bilinmeyen kaynaklardan yükleme" ve Android 13+ "Kısıtlı Ayarlar" (Accessibility/Notification izni için Uygulama Bilgisi → Üç Nokta → Kısıtlı ayarlara izin ver) adımı tek seferlik kullanıcı etkileşimi gerektirir.
* **Performans Etkisi:** İhmal edilebilir (yalnızca kurulum anında).
* **Test Planı:** Süresi dolmuş token reddi, ikinci kez kullanılan token reddi, yanlış parmak iziyle MITM denemesi reddi, kurulum sonrası tekrar eşleştirme istememe doğrulaması.

---

### 3.2. Canlı Telefon Ekranı (Mod B – Gerçek Ekran Kontrolü) — `[1] Kesinlikle yapılabilir`

* **Teknik Mekanizma:**
  - **Birincil Yol (`scrcpy`):** Windows uygulaması, ADB tüneli üzerinden telefona hafif `scrcpy-server.jar` dosyasını gönderir ve `app_process` ile `shell` kullanıcısı altında başlatır. Sunucu, Android `SurfaceControl` / `DisplayManager` üzerinden ekranı donanım H.264/H.265 kodlayıcıyla (`MediaCodec` – MediaTek `c2.mtk.avc.encoder`) sıkıştırıp TCP soketi üzerinden Windows'a aktarır. Fare/klavye olayları `InputManager.injectInputEvent` ile milisaniye düzeyinde enjekte edilir.
  - **Gömülü Windows Arayüzü:** `scrcpy` penceresi harici pencere olarak açılabileceği gibi, `SetParent` Win32 API veya doğrudan FFmpeg/Direct3D11 + custom scrcpy protokol istemcisi (C# / libavcodec) ile WPF/WinUI 3 içine doğal (native) olarak gömülebilir.
* **Gerekli API'ler:** `adb`, `scrcpy` (≥ 3.0; test edilen sürüm 5.0.1), Android `MediaCodec`, `InputManager` (shell yetkisiyle), Windows tarafında Direct3D11 / FFmpeg veya `scrcpy.exe` entegrasyonu.
* **Alternatif Yöntemler:** ADB kullanılmadığında **WebRTC + `MediaProjection` + `AccessibilityService`** (`dispatchGesture`). Ancak Android 14/15/16'da `MediaProjection` her oturumda kullanıcıdan manuel "Şimdi Başlat" onayı ister ve ekran kilitlendiğinde akış kesilir.
* **Dezavantajlar:** `scrcpy` yolu ADB bağlantısına bağımlıdır. Mobil veride telefon yeniden başlatılırsa ADB otomatik devreye girmez (bkz. Bölüm 3.7).
* **Performans Etkisi:** Helio G99'daki donanım H.264 kodlayıcı 1080p@30–60fps akışı düşük CPU yüküyle (~%5–10 CPU, ~150–300 mA ek pil tüketimi) işleyebilir. 720p@30fps + 2–4 Mbps bitrate mobil veri için ideal dengedir.
* **Test Planı:** 1080p/720p çözünürlük ve 2/4/8 Mbps bitrate profillerinde camdan cama gecikme (glass-to-glass latency) ölçümü, Türkçe karakterli klavye girişi (UHID klavye modu `--keyboard=uhid`), kaydırma/pinch-to-zoom jestleri, ağ kesintisi sonrası otomatik yeniden bağlanma.

---

### 3.3. Bağımsız Sanal Ekran (Mod A) ve Ekran Kapalı Çalışma — `[3] Cihaz üzerinde test edilmesi gerekiyor` & `[4] Kısıtlama var`

* **Teknik Mekanizma:**
  - `scrcpy` (≥ 3.0), Android'in `DisplayManager.createVirtualDisplay()` API'sini `shell` yetkisiyle çağırarak sisteme ikincil bir sanal ekran ekler:
    ```bash
    scrcpy --new-display=1080x1920/320 --start-app=com.instagram.android --display-ime-policy=local
    ```
    veya One UI pencere boyutu uyumsuzluklarına karşı scrcpy'nin `--flex-display` (`-x`) parametresi kullanılır.
  - Sanal ekran oluşturulduğunda fiziksel ekran (`display-id=0`) bağımsız kalır: telefonda YouTube izlerken bilgisayardaki sanal ekranda (`display-id=N`) farklı bir uygulama açılabilir.
  - **Ekran Kapalı Çalışma:** `scrcpy --turn-screen-off` (`-S`), fiziksel ekranın güç durumunu `SurfaceControl.setDisplayPowerMode(POWER_MODE_OFF)` ile kapatır; ancak cihaz uyanık kalır ve Super AMOLED panel tamamen kapandığı için pil tüketimi dramatik biçimde düşer.
* **Gerekli API'ler:** `scrcpy --new-display` / `--flex-display`, `--start-app`, `--display-ime-policy=local`, `--turn-screen-off`, Android Multi-Display (`ActivityOptions.setLaunchDisplayId`).
* **Samsung Galaxy A15 (One UI) Özel Riskleri ve Kısıtlamaları:**
  1. **One UI Pencere Yönetimi:** Yeni One UI sürümlerinde (One UI 7/8+) sanal ekranda açılan uygulamalar zorunlu tam ekran (forced maximization) moduna geçebilir veya başlatıcı (launcher) boş siyah ekran verebilir. Bu nedenle her uygulama `--start-app=<paket_adı>` ile doğrudan hedeflenmelidir.
  2. **DeX Yokluğu (A15):** Galaxy A15 serisi donanımsal Samsung DeX desteklemez. Ancak `scrcpy --new-display` Samsung DeX'e bağımlı değildir; Android AOSP'nin kendi `VirtualDisplay` katmanını kullanır. Yine de Samsung'un A serisinde çoklu ekran (`enable_freeform_support` / `force_resizable_activities`) bayraklarını kısıtlayıp kısıtlamadığı **A15 üzerinde doğrudan test edilmelidir**.
  3. **Giriş/Odak (IME & Focus) Çakışmaları:** Fiziksel ekranda dokunma yapılırken sanal ekrandaki fare odağının kayması veya sanal klavyenin yanlış ekranda açılması (`--display-ime-policy=local` ile büyük ölçüde çözülür).
  4. **Ekran Kapalıyken Kilitlenme:** Cihaz uyku zaman aşımına girip ekranı kilitlerse (Keyguard) sanal ekrandaki uygulamalar da kilit ekranı arkasında kalabilir; `--keep-active` gerekir (`--stay-awake` yalnızca şarja takılıyken çalışır, TCP/IP bağlantıda etkisizdir).
* **Alternatif Yöntemler:** Mod A belirli bir uygulamada veya One UI sürümünde kararlı çalışmazsa sistem kullanıcıya bunu şeffaf biçimde bildirir ve tek tıkla **Mod B (Gerçek Ekran + `--turn-screen-off`)** moduna geçer.
* **Performans Etkisi:** İki ekranın aynı anda render edilmesi (fiziksel 90Hz + sanal 30/60Hz) Mali-G57 MC2 GPU ve özellikle **4 GB RAM**'li A15 varyantında bellek baskısı (LMK – Low Memory Killer) oluşturabilir. Sanal ekranın 720p@30fps ile sınırlandırılması önerilir.
* **Test Planı:**
  - A15 üzerinde `scrcpy --new-display=720x1280/240 --start-app=...` çalıştırma.
  - Fiziksel ekranda YouTube oynatırken sanal ekranda farklı bir uygulama kullanma (ses yönlendirmesi, dokunma çakışması, FPS ve sıcaklık ölçümü).
  - `--turn-screen-off` ile 30 dakika kesintisiz çalışma ve ekran kilidi davranış testi.

---

### 3.4. Mevcut Uygulama Oturumları (Derinlemesine Analiz) — `[2]`, `[3]` ve `[4]`

Kullanıcının amacı yeni hesap açmak veya oturum çalmak/taşımak değil, **telefondaki mevcut oturumları bilgisayardan kullanmaktır**. `scrcpy` ve sanal ekran yaklaşımı uygulamayı telefonun kendi bağlamında (kendi UID, kendi veri dizini, kendi oturum çerezleri) çalıştırdığı için **oturum %100 korunur ve yeniden giriş gerekmez**.

Ancak Android'in **Activity / Task** mimarisi ve uygulama güvenliği nedeniyle kritik sınırlar vardır:

1. **Aynı Uygulamanın Aynı Anda İki Ekranda Çalışması:** Android'de standart bir uygulama (ör. Instagram veya WhatsApp) `singleTask` veya tek süreçli tek ana `Activity` mantığıyla çalışır. Uygulama fiziksel ekranda açıkken sanal ekrandan `--start-app` ile çağrıldığında, Android mevcut `Activity`'yi fiziksel ekrandan **sanal ekrana taşır** (reparenting); aynı uygulamayı iki ekranda eşzamanlı iki ayrı pencere gibi kullanamazsınız. (Farklı iki uygulama — ör. telefonda YouTube, sanal ekranda Instagram — eşzamanlı çalışabilir.)
2. **`FLAG_SECURE` Kısıtlaması:** Uygulamalar hassas ekranlarda (bankacılık, WhatsApp tek seferlik medya, Snapchat sohbet/ekranları, Instagram gizli/kaybolan mesajlar) `WindowManager.LayoutParams.FLAG_SECURE` bayrağı koyar. Android işletim sistemi bu bayrağa sahip pencereleri `scrcpy` (hem Mod A hem Mod B) ve `MediaProjection` akışında **tamamen siyah ekran** olarak maskeler. Rootsuz ve güvenlik ilkelerine sadık bir sistemde bu bayrak aşılmamalıdır (aşılamaz da).

#### Uygulama Bazlı Ön Uyumluluk Matrisi (A15'te Doğrulanacak)

| Uygulama | Paket Adı | Oturum Korunması | Mod A (Sanal Ekran) Beklentisi | Bilinen Kısıtlamalar / Riskler |
| :--- | :--- | :---: | :---: | :--- |
| **Telegram** | `org.telegram.messenger` | Tam | **Yüksek** | En uyumlu uygulamadır. Yalnızca "Gizli Sohbet" (Secret Chat) ekranlarında `FLAG_SECURE` siyah ekran verir. |
| **WhatsApp** | `com.whatsapp` | Tam | **Orta–Yüksek** | Normal sohbetler çalışır. "Bir kez görüntüle" (View Once) medya ve kilitli sohbetlerde `FLAG_SECURE` siyah ekran verir. Arama/ses kaydı mikrofon yönlendirmesi test edilmelidir. |
| **Instagram** | `com.instagram.android` | Tam | **Orta** | Akış, DM ve Reels genelde çalışır; ancak sanal ekran en-boy oranına göre UI taşması, kamera/hikaye modunda kilitlenme ve kaybolan (Vanish) mesajlarda `FLAG_SECURE` riski vardır. |
| **Snapchat** | `com.snapchat.android` | Tam | **Düşük (`[4]`)** | Yoğun `FLAG_SECURE` ve ekran yakalama/sanal ekran tespiti kullanır. Görüntü siyah çıkabilir veya karşı tarafa "ekran kaydı alındı" uyarısı gidebilir. **Çalışmayan kısım şeffaf biçimde raporlanacaktır.** |

* **Test Planı (Her Uygulama İçin Ayrı Protokol):**
  1. Mevcut oturum bozulmadan sanal ekranda açılma (`--start-app`).
  2. Metin yazma, kaydırma, görsel/video oynatma.
  3. Fiziksel ekranda başka uygulama (YouTube/Chrome) açıkken eşzamanlı çalışma.
  4. Uygulama fiziksel ekranda açıkken sanal ekrana geçiş davranışı.
  5. `FLAG_SECURE` tetiklenen alt ekranların kataloglanması.

---

### 3.5. Dosya ve Medya Senkronizasyonu — `[1] Kesinlikle yapılabilir`

* **Teknik Mekanizma:**
  - **Medya (Fotoğraf, Video, İndirilenler):** Android `MediaStore` API (`MediaStore.Images`, `MediaStore.Video`, `MediaStore.Downloads`) sorgulanır; değişiklikler `ContentObserver` ile anlık yakalanır.
  - **Belgeler ve Kullanıcının Seçtiği Klasörler:** Storage Access Framework (`Intent.ACTION_OPEN_DOCUMENT_TREE` + `takePersistableUriPermission`) ile kullanıcının açıkça seçtiği klasörlere kalıcı okuma/yazma erişimi alınır.
  - **Çift Yönlü Senkronizasyon Motoru:** Hem Android (Room DB) hem Windows (SQLite) tarafında dosya yolu, boyut, `lastModified` ve **BLAKE3 / SHA-256** özetlerinden oluşan bir indeks tutulur. Çakışmalarda (conflict) son değiştirme zamanı veya "ikisini de koru (`_conflict`)" stratejisi uygulanır. Büyük dosyalar parçalı (chunked, 1 MB) ve kaldığı yerden devam edebilir (resumable) olarak aktarılır.
* **Gerekli API'ler:** `MediaStore`, `ContentResolver`, `ContentObserver`, `DocumentFile` / SAF (`ACTION_OPEN_DOCUMENT_TREE`), `WorkManager` (arka plan periyodik tarama), gRPC streaming veya HTTP/2 chunked transfer (mTLS üzerinden).
* **Alternatif Yöntemler:** `MANAGE_EXTERNAL_STORAGE` (All Files Access) izni sideload APK'da alınabilir; ancak en az yetki (least privilege) güvenlik ilkesi gereği önce MediaStore + SAF tercih edilmelidir.
* **Dezavantajlar:** SAF (`DocumentFile`), binlerce dosya içeren klasörlerde `File` API'sine kıyasla belirgin biçimde yavaştır; bu yüzden yerel Room önbelleği + artımlı (incremental) tarama şarttır.
* **Performans Etkisi:** Yalnızca dosya değiştiğinde veya kullanıcı dosya tarayıcısını açtığında CPU/ağ kullanır. Büyük video yüklemelerinde şarj/Wi-Fi kısıtı seçeneği sunulmalıdır.
* **Test Planı:** Fotoğraf çekildiğinde 5 saniye içinde Windows'ta görünme, Windows'tan telefona 500 MB video yükleme ve yarıda kesip devam ettirme, çift yönlü eşzamanlı düzenlemede çakışma yönetimi.

---

### 3.6. Bildirimler ve SMS — `[1]` (Bildirimler) / `[2] & [4]` (SMS)

* **Teknik Mekanizma:**
  - **Bildirimler:** `NotificationListenerService` alt sınıfı `onNotificationPosted` ve `onNotificationRemoved` olaylarını dinler, paket adı, başlık, metin, zaman damgası ve küçük uygulama ikonunu şifreli kanaldan Windows'a iletir.
  - **Bildirimden Yanıtlama:** WhatsApp, Telegram, Instagram, SMS gibi uygulamaların bildirimlerinde bulunan `Notification.Action` içindeki `RemoteInput` nesnesi üzerinden Windows'tan gelen yanıt metni doğrudan `PendingIntent.send()` ile gönderilir. (Bu yöntem, SMS izni olmadan bile birçok mesajlaşma uygulamasında güvenli yanıtlamayı sağlar!)
  - **SMS Okuma/Gönderme:** `READ_SMS`, `RECEIVE_SMS`, `SEND_SMS` runtime izinleri ve `SmsManager` / `Telephony.Sms` ContentProvider kullanılır.
* **Gerekli API'ler:** `NotificationListenerService`, `RemoteInput`, `SmsManager`, `Telephony.Sms`, Windows tarafında `Microsoft.Toolkit.Uwp.Notifications` (Windows 11 Toast bildirimleri).
* **Dezavantajlar / Kısıtlamalar:**
  - Android 13+ sideload APK'larda `NotificationListenerService` ve `READ_SMS` için kullanıcının bir kez "Kısıtlı Ayarlara İzin Ver" (Restricted Settings) seçeneğini açması gerekir.
  - Android 15+, OTP (tek kullanımlık doğrulama kodu) içeren hassas bildirimleri üçüncü parti `NotificationListenerService` uygulamalarından maskeleyebilir (`RECEIVE_SENSITIVE_NOTIFICATIONS` kısıtı).
* **Performans Etkisi:** Çok düşük (olay güdümlü, anlık birkaç KB veri).
* **Test Planı:** WhatsApp/Telegram bildirimlerinin Windows 11'de gecikmesiz görünmesi, Windows'tan `RemoteInput` ile yanıt gönderme, telefondan silinen bildirimin Windows'tan düşmesi, SMS alma/gönderme izni doğrulaması.

---

### 3.7. İnternet Üzerinden Uzaktan Bağlantı & Reboot Sonrası Toparlanma — `[1]` (Agent) / `[4] & [5]` (ADB)

Bu bölüm projenin **en kritik mühendislik noktasıdır**.

#### A. Farklı Ağlardan Güvenli Erişim (Mobil Veri ↔ Ev İnterneti)
* **Teknik Mekanizma:**
  - **Önerilen Birincil Ağ Katmanı: Tailscale (WireGuard tabanlı Mesh VPN).** Hem Windows 11 hem Galaxy A15 aynı özel Tailnet'e katılır. NAT delme (STUN/ICE) ile doğrudan uçtan uca WireGuard tüneli kurar; operatör CGNAT'ı çok sıkıysa otomatik olarak şifreli **DERP relay** üzerinden trafik geçirir. **ADB portu (5555) asla internete açılmaz**, yalnızca `100.x.y.z` özel tünel arayüzünden erişilir.
  - **İkincil / Alternatif Yol:** Self-hosted WireGuard (ör. VPS üzerinde) veya WebRTC (STUN + kendi TURN sunucunuz, ör. `coturn`).
* **Dezavantajlar:** Android'de aynı anda yalnızca tek bir VPN (`VpnService`) aktif olabilir. Kullanıcı telefonda başka bir VPN uygulaması kullanıyorsa Tailscale ile çakışır. (Çözüm: Tailscale kullanılamadığı durumda kontrol/dosya/bildirim kanalı için doğrudan TLS WebSocket + WebRTC DataChannel/MediaChannel relay bağlantısı.)

#### B. Reboot Sonrası Otomatik Yeniden Bağlanma ve Pil/Doze Yönetimi
* **Android Agent (Dosya, Bildirim, SMS, Durum) — `[2] Büyük ölçüde yapılabilir`:**
  1. `RECEIVE_BOOT_COMPLETED` izni ile `BootReceiver` tetiklenir. (Android Direct Boot güvenliği nedeniyle kullanıcı cihazı yeniden başlattıktan sonra **PIN/desen ile ilk kilidi açana kadar** şifreli depolamaya ve çoğu izne erişilemez; `ACTION_USER_UNLOCKED` sonrası tam servis başlar.)
  2. Kalıcı bildirim gösteren bir `ForegroundService` (`connectedDevice` / `dataSync` tipi) başlatılır.
  3. Ağ bağlantısı (`ConnectivityManager.NetworkCallback`) geldiğinde servis otomatik olarak Windows istemcisine (veya Tailscale üzerinden) bağlanır; kopmalarda üstel geri çekilme (exponential backoff) ile yeniden dener.
  4. **Samsung One UI Kısıtlamaları:** One UI'ın agresif arka plan sonlandırıcısı (*Device Care / Freecess / Derin Uyku*) servisi öldürebilir. Kurulum sihirbazında kullanıcıya **Pil → Kısıtlanmamış (Unrestricted)** ve **Uyuyan uygulamalardan hariç tut** ayarları açıkça yaptırılmalıdır.
* **ADB / `scrcpy` Katmanı — `[4] Android kısıtlaması var` & `[5] Alternatif teknik çözüm gerekiyor`:**
  - **Gerçek Durum:** Rootsuz Android 14–16'da telefon yeniden başlatıldığında hem `adb tcpip 5555` hem de "Kablosuz Hata Ayıklama" (`adb_wifi_enabled`) **sıfırlanır/kapanır**.
  - **Wi-Fi Üzerinde Otomatik Toparlanma Yöntemi:** Kurulumda tek seferlik USB ile `adb shell pm grant com.a15sync.agent android.permission.WRITE_SECURE_SETTINGS` izni verilirse, telefon yeniden başlayıp **Wi-Fi'a bağlandığında** A15 Sync Agent `Settings.Global.putInt("adb_wifi_enabled", 1)` çağrısıyla Kablosuz Hata Ayıklamayı otomatik açabilir ve yeni dinamik portu Windows'a bildirebilir.
  - **Saf Mobil Veride Reboot Kısıtı:** Android `adbd` Kablosuz Hata Ayıklamayı yalnızca Wi-Fi bağlantısında etkinleştirir. Telefon **yalnızca mobil verideyken** yeniden başlatılırsa, rootsuz olarak `adbd` ağ soketi açılamaz. Bu senaryoda:
    - Agent (bildirim, SMS, dosya, cihaz durumu) **otomatik olarak** yeniden bağlanır.
    - Canlı ekran gerektiğinde sistem kullanıcıya durumu bildirir ve yedek motor olan **WebRTC + `MediaProjection` + `AccessibilityService`** seçeneğini sunar (veya telefon Wi-Fi'a geçer geçmez `scrcpy` otomatik devreye girer).

* **Performans Etkisi:** Boşta bekleyen Tailscale + kalıcı WebSocket/gRPC kalp atışı (60 sn aralıkla) günde ~%2–4 ek pil tüketir.
* **Test Planı:** 24 saat bekleme (Doze testi), Wi-Fi → 4G → Wi-Fi geçiş testi, uçak modu aç/kapa testi, telefon reboot sonrası otomatik toparlanma zamanı ölçümü (Wi-Fi ve mobil veri ayrı ayrı).

---

## 4. Sistem Mimarisi

### 4.1. Yüksek Seviye Mimari Diyagramı

```mermaid
flowchart LR
    subgraph WIN["Windows 11 — A15 Sync Desktop (C# / .NET 8 / WPF veya WinUI 3)"]
        UI["Masaüstü Arayüzü\n(Canlı Ekran, Dosyalar, Bildirimler, Cihazlar)"]
        SCR_C["scrcpy Yönetici\n(Mod A Sanal / Mod B Gerçek)"]
        WEBRTC_W["WebRTC Yedek İstemci"]
        SYNC_W["Senkronizasyon & Kontrol İstemcisi\n(gRPC / mTLS + SQLite)"]
        PAIR_W["Eşleştirme Sunucusu\n(Tek Kullanımlık Token + APK Dağıtım)"]
    end

    subgraph NET["Güvenli Ağ Katmanı (İnternete Açık ADB Portu Yok)"]
        TS["Tailscale / WireGuard Mesh VPN\n(Uçtan Uca Şifreli, NAT Traversal / DERP)"]
        SIG["Sinyalleşme / STUN / TURN\n(Yedek WebRTC & İlk Kurulum)"]
    end

    subgraph AND["Samsung Galaxy A15 — Android (Kotlin)"]
        AGENT["A15 Sync Agent (Foreground Service)\n(BootReceiver, NetworkCallback, Room, Keystore)"]
        MOD_F["Dosya Modülü\n(MediaStore + SAF)"]
        MOD_N["Bildirim & SMS Modülü\n(NotificationListener + RemoteInput + SmsManager)"]
        MOD_S["Yedek Ekran Modülü\n(MediaProjection + AccessibilityService)"]
        ADBD["adbd + scrcpy-server\n(SurfaceControl / VirtualDisplay / InputManager)"]
    end

    UI --> SCR_C
    UI --> SYNC_W
    UI --> WEBRTC_W
    UI --> PAIR_W

    SCR_C -- "ADB over WireGuard/Tailscale" --> TS
    SYNC_W -- "mTLS gRPC / Protobuf" --> TS
    WEBRTC_W -- "DTLS-SRTP" --> SIG
    PAIR_W -- "HTTPS Tek Kullanımlık Link" --> SIG

    TS --> ADBD
    TS --> AGENT
    SIG --> AGENT
    SIG --> MOD_S

    AGENT --> MOD_F
    AGENT --> MOD_N
    AGENT --> MOD_S
    AGENT -. "Wi-Fi'da WRITE_SECURE_SETTINGS\nile port bildirimi" .-> ADBD
```

### 4.2. Güvenli Eşleştirme Akışı (Sekans Diyagramı)

```mermaid
sequenceDiagram
    actor U as Kullanıcı
    participant W as Windows A15 Sync
    participant R as Güvenli Link / HTTPS Sunucu
    participant A as Galaxy A15 (APK)

    U->>W: "Yeni Cihaz Ekle" tıklar
    W->>W: Tek kullanımlık 256-bit Token (10 dk) + PC Keypair oluşturur
    W-->>U: Kişiye özel kurulum linki / QR gösterir
    U->>R: Linki telefonda açar
    R-->>U: İmzalı A15Sync.apk indirilir
    U->>A: APK'yı kurar ve ilk kez açar
    A->>A: Android Keystore'da Ed25519/ECDSA anahtar çifti üretir
    A->>W: Token + Cihaz Public Key + Model/Android sürümü gönderir
    W->>W: Token doğrular (ve iptal eder), cihazı kaydeder
    W-->>A: mTLS İstemci Sertifikası + Tünel/Sunucu Bilgisi
    A-->>U: İzin Sihirbazı (Bildirim, SAF, Pil Muafiyeti, İsteğe Bağlı SMS)
    U->>A: İzinleri tek tek onaylar
    Note over W,A: Kalıcı eşleştirme tamamlandı. Sonraki bağlantılarda kod gerekmez.
```

### 4.3. Teknoloji Yığını ve Modül Yapısı

| Bileşen | Seçilen Teknoloji | Gerekçe |
| :--- | :--- | :--- |
| **Windows Uygulaması** | C# / **.NET 8** + **WPF** (veya WinUI 3) | WPF, Win32 pencere gömme (`HwndHost` ile `scrcpy`), sistem tepsisi ve Windows 11 uyumluluğunda daha olgun ve hızlı prototiplenebilir; modern görünüm için *WPF-UI (Fluent Design)* kütüphanesi önerilir. |
| **Windows Veri Tabanı** | **SQLite** (Microsoft.Data.Sqlite / EF Core) | Eşleşmiş cihazlar, dosya senkronizasyon indeksi, bildirim geçmişi (isteğe bağlı, yerel). |
| **Android Uygulaması** | **Kotlin**, Jetpack Compose, Coroutines/Flow, **Room**, **WorkManager** | Modern, bellek verimli (4 GB RAM dostu), resmi Android bileşenleri. |
| **İletişim Protokolü** | **gRPC (HTTP/2 + Protobuf)** mTLS üzerinde | Çift yönlü akış (bidirectional streaming), düşük gecikme, güçlü tip güvenliği, dosya parçalama (chunking) desteği. |
| **Canlı Ekran Motoru** | **scrcpy ≥ 3.0 (5.0.1)** (`--new-display`, `--flex-display`, `--turn-screen-off`) | Sektör standardı, açık kaynak, donanım kodlayıcılı, sanal ekran destekli. |
| **Ağ / Tünel** | **Tailscale** (birincil) + **WebRTC (STUN/TURN)** (yedek) | Sıfır port yönlendirme, CGNAT aşımı, WireGuard tabanlı uçtan uca şifreleme. |

### 4.4. Güvenlik ve Şeffaflık İlkeleri

- **Açık Yetkilendirme:** Hiçbir gizli arka plan aktivitesi veya gizlenmiş bildirim yoktur. Aktif bağlantı sırasında Android kalıcı sistem bildirimi (Foreground Service notification) ve Windows sistem tepsisi göstergesi görünür.
- **Erişim İptali (Revocation):** Hem Windows hem Android uygulamasından tek tıkla "Cihazın Erişimini İptal Et" seçeneği mevcuttur; sertifika/anahtar anında kara listeye alınır ve yerel veriler silinir.
- **Sıfır Sunucu Depolaması:** Fotoğraflar, mesajlar, bildirimler ve ekran görüntüleri hiçbir üçüncü parti bulut sunucusunda saklanmaz; tüm veri doğrudan cihazlar arasında uçtan uca şifreli (E2EE) akar.
- **İzin Paneli:** Android uygulamasında hangi izinlerin verildiği, ne amaçla kullanıldığı ve tek tıkla nasıl kapatılabileceği canlı olarak listelenir.

---

## 5. Geliştirme Yol Haritası ve AŞAMA 1 Test/Prototip Planı

### Aşama 1: Teknik Fizibilite Doğrulama (Cihaz Geldiğinde İlk 48 Saat + Hazırlık)
Cihaz henüz elde değilken **Windows + Android proje iskeleti ve Aşama 1 Otomatik Test Bataryası** hazırlanabilir. Galaxy A15 elinize geçtiğinde aşağıdaki doğrulama paketi çalıştırılacaktır:

1. **Donanım & Yazılım Profili Çıkarma:** `adb shell getprop` ile kesin model (`SM-A155F` vb.), RAM, Android API seviyesi, One UI sürümü ve desteklenen `MediaCodec` kodlayıcıları kaydedilir.
2. **Mod A (Sanal Ekran) Test Bataryası:** `scrcpy --new-display` ve `--flex-display` ile 720p/1080p testleri; fiziksel ekranda video oynarken sanal ekranda **Telegram, WhatsApp, Instagram, Snapchat** ayrı ayrı test edilip gerçek sonuçlar tabloya işlenir.
3. **Ekran Kapalı (`-S`) + Kilit Ekranı Testi:** Fiziksel AMOLED ekran kapalıyken 30 dk kontrol ve kilitlenme davranışı doğrulanır.
4. **Tailscale Üzerinden Mobil Veri → Ev PC Testi:** ADB ve `scrcpy` gecikme/bitrate ölçümü yapılır.
5. **Reboot & Doze Testi:** `WRITE_SECURE_SETTINGS` ile Wi-Fi'da reboot sonrası otomatik ADB toparlanması ve Agent'ın 12 saatlik Doze dayanıklılığı ölçülür.

### Sonraki Aşamalar Özeti
* **Aşama 2 (İlk Prototip):** WPF (.NET 8) masaüstü arayüzü + Kotlin Android APK + tek kullanımlık link eşleştirme + gömülü canlı ekran (`scrcpy`) ve fare/klavye kontrolü.
* **Aşama 3 (Bağlantı Altyapısı):** Tailscale entegrasyonu, otomatik yeniden bağlanma, reboot sonrası toparlanma ve yedek WebRTC akışı.
* **Aşama 4 (Ek Özellikler):** MediaStore/SAF çift yönlü dosya senkronizasyonu, bildirimler + `RemoteInput` yanıtlama, isteğe bağlı SMS ve Mod A/B geçiş arayüzü.
* **Aşama 5 (Kararlılık):** 24 saatlik stres testi, pil tüketimi profili, ağ geçişleri ve son uygulama uyumluluk raporu.

---

## 6. Genel Amaçlı Açık Kaynak (GitHub) Genişletmesi: Tüm Android Cihazlar İçin Mimari

Proje yalnızca Samsung Galaxy A15'e özel kalmak yerine **tüm modern Android cihazlarda (Android 10+ / One UI, HyperOS/MIUI, Pixel/AOSP, ColorOS/OxygenOS) çalışan açık kaynaklı bir Windows ↔ Android uzaktan yönetim ve sanal ekran platformu** olarak tasarlandığında hem mimari açıdan daha temiz olur hem de GitHub'da çok daha yüksek topluluk ilgisi görür (KDE Connect + scrcpy GUI + Phone Link'in açık kaynaklı, sanal ekran destekli ve farklı ağlardan çalışabilen alternatifi).

### 6.1. OEM-Bağımsız Tasarım İlkeleri
1. **Otomatik Yetenek Algılama (Capability Discovery):** Bağlanan her telefon için model, Android API seviyesi, üretici arayüzü (`ro.product.manufacturer` / One UI / MIUI / Pixel), donanım video kodlayıcıları (`MediaCodec`) ve `--new-display` / `--turn-screen-off` desteği otomatik tespit edilir; sabit kodlanmış cihaz varsayımları yapılmaz.
2. **Üreticiye Özel Yardımcı Profiller (OEM Quirk Profiles):**
   - **Samsung (One UI):** Pil "Kısıtlanmamış" yönlendirmesi, `--flex-display` ve `--display-ime-policy=local` varsayılanı.
   - **Xiaomi / Poco / Redmi (HyperOS / MIUI):** "Otomatik Başlatma (Autostart)" ve "USB Hata Ayıklama (Güvenlik Ayarları)" kontrol listesi.
   - **Pixel / AOSP / Motorola:** Saf AOSP çoklu ekran desteği (genellikle en sorunsuz Mod A deneyimi).
3. **Tak-Çıkar Bağlantı Katmanı (Pluggable Transport):**
   - *Yerel Ağ (LAN / Wi-Fi):* mDNS ile sıfır kurulum.
   - *Tailscale / WireGuard:* Farklı ağlardan (mobil veri ↔ ev interneti) güvenli tünel.
   - *Self-Hosted Relay / WebRTC (Opsiyonel):* VPN kullanmak istemeyenler için.
4. **GitHub Topluluk ve Depo Yapısı (Monorepo):**
   - `desktop/` — Windows 11 C# (.NET 8 / WPF + Fluent UI) istemcisi
   - `android/` — Kotlin (Jetpack Compose) Android Agent APK
   - `protocol/` — Ortak Protobuf / gRPC şemaları (tek doğruluk kaynağı)
   - `tools/compat-bench/` — Herhangi bir Android cihazda sanal ekran ve uygulama uyumluluğunu ölçen tek tık Aşama 1 doğrulama aracı (topluluk uyumluluk tablosu üretmek için de kullanılabilir)
   - `docs/` — Mimari dokümantasyon, güvenlik modeli ve cihaz uyumluluk matrisi

