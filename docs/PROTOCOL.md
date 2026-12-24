# SyncBridge Protocol v1 (normative)

Both the Android agent (`android/`) and the Windows host (`desktop/`) MUST implement exactly this.
JSON over WebSocket was chosen for v1 (simple, debuggable, works on both stacks without codegen).
`protocol/syncbridge/v1/syncbridge.proto` is a future/optional gRPC design and is NOT used by v1.

## 1. Topology

- The **Windows host is the server**. The **phone always dials out** (works through mobile-data CGNAT; the phone never listens).
- The host must be reachable from the phone: same LAN, or a private overlay (Tailscale/WireGuard 100.x address), or a user-configured address. The host advertises all its candidate addresses at pairing time; the phone tries them in order and remembers the last one that worked.
- Ports (configurable, defaults):
  - `47800/tcp` **HTTP**  — pairing landing page + APK download only. No secrets other than the one-time token in the URL.
  - `47801/tcp` **HTTPS/WSS** — `GET /ws` WebSocket. Self-signed host certificate (ECDSA P-256, 10-year validity, generated on first run, private key protected with DPAPI CurrentUser). The phone **pins the SHA-256 of the certificate DER** received in the pairing link and rejects anything else (no CA validation).

## 2. Pairing (one time per device)

1. Host UI: "Add device" → host creates `token` = 32 random bytes, base64url without padding (43 chars), TTL **10 minutes**, single use. Shows link + QR code:
   `http://<first-candidate-ip>:47800/p/<token>`
2. Phone opens the link in a browser → HTML landing page (mobile friendly, Turkish + English) with:
   - Button **"1. Uygulamayı indir (APK)"** → `GET /p/<token>/apk` (`Content-Type: application/vnd.android.package-archive`, `Content-Disposition: attachment; filename="SyncBridge.apk"`). Shows the APK SHA-256.
   - Button **"2. Kurduktan sonra: Aç ve eşleştir"** → deep link (both forms present):
     `intent://pair?t=<token>&fp=<fp>&h=<hosts>&n=<pcName>#Intent;scheme=syncbridge;package=dev.syncbridge.agent;end`
     and plain `syncbridge://pair?t=...` as fallback.
     - `fp` = lowercase hex SHA-256 of host cert DER (64 chars)
     - `h`  = comma separated `host:port` list of the WSS endpoint (e.g. `192.168.1.10:47801,100.101.102.103:47801`), URL-encoded
     - `n`  = host display name, URL-encoded
   - Short instructions for "Install unknown apps" permission.
   - Expired/used token → page says so (HTTP 410).
3. App receives the deep link → connects `wss://<host>/ws` (pinned) → sends `pair`. Host validates token (exists, not expired, not used), marks it used **before** replying, creates device record, replies `paired` with a new `deviceKey` (32 random bytes, base64). Host stores only `SHA-256(deviceKey)`.
4. Phone stores `deviceId`, `deviceKey`, `fp`, `hosts`, `pcName` (encrypted at rest: Android Keystore AES-GCM key). From then on it only uses `hello`.

A phone may be paired with several PCs (store a list); a PC has many devices.

## 3. Framing

- Text frames: one JSON object, UTF-8, always has `"type"`. Unknown types MUST be ignored (forward compatibility). Unknown fields MUST be ignored.
- Binary frames: `byte[0]` = kind, rest = payload.

| kind | direction | payload |
|---|---|---|
| `0x01` | phone→host | screen frame: a complete JPEG image |
| `0x02` | phone→host | file download chunk: `[idLen:u8][id:ascii][data…]` |
| `0x03` | host→phone | file upload chunk: `[idLen:u8][id:ascii][data…]` |
| `0x04` | phone→host | thumbnail: `[idLen:u8][id:ascii][jpeg…]` |

Max frame size 2 MiB. File chunks are 256 KiB.

## 4. Session

First text message from the phone on every connection MUST be `pair` or `hello`; anything else → host closes with code 4401.

```jsonc
// phone → host
{"type":"pair","token":"<43 chars>","device":{DeviceInfo}}
{"type":"hello","deviceId":"<uuid>","deviceKey":"<base64>","device":{DeviceInfo}}

// DeviceInfo
{"name":"Galaxy A15","manufacturer":"samsung","model":"SM-A155F","android":"14","sdk":34,"appVersion":"0.1.0"}

// host → phone
{"type":"paired","deviceId":"<uuid>","deviceKey":"<base64 32 bytes>","pcId":"<uuid>","pcName":"DESKTOP-ABC"}
{"type":"welcome","pcId":"<uuid>","pcName":"DESKTOP-ABC"}
{"type":"error","code":"token_invalid|token_expired|auth_failed|revoked|bad_request","message":"..."}
```
After `error` with `auth_failed`/`revoked` the host closes (4403). On `revoked` the phone deletes that PC's credentials and stops reconnecting to it.

If a device connects while an older connection for the same `deviceId` is open, the host closes the old one (4409).

### Heartbeat & reconnect
- Phone sends `{"type":"ping","t":<unixMillis>}` every **20 s**; host answers `{"type":"pong","t":<same>}`.
- Host considers the device offline after **60 s** without any message.
- Phone reconnects with exponential backoff 1, 2, 4, 8, 16, 30, 60 s (cap 60 s, ±20 % jitter), resets after a successful `welcome`, and immediately retries when Android reports a new network (`ConnectivityManager.NetworkCallback.onAvailable`).

## 5. Status

```jsonc
// phone → host, after welcome and whenever something changes (and at least every 5 min)
{"type":"status",
 "battery":87,"charging":true,
 "network":"wifi|cellular|ethernet|none",
 "permissions":{"notifications":true,"accessibility":false,"batteryUnrestricted":true,
                "media":true,"postNotifications":true,"overlay":false,"writeSecureSettings":false},
 "screen":{"state":"idle|awaiting_consent|streaming|denied|error","width":0,"height":0},
 "adb":{"wifiEnabled":false,"ip":"192.168.1.20","port":0}}
```

## 6. Notifications

```jsonc
// phone → host
{"type":"notif","key":"0|com.whatsapp|1|null|10123","pkg":"com.whatsapp","app":"WhatsApp",
 "title":"Ali","text":"Selam","time":1765350000000,
 "actions":[{"i":0,"title":"Yanıtla","reply":true},{"i":1,"title":"Okundu","reply":false}],
 "icon":"<base64 PNG ≤ 64x64, optional>"}
{"type":"notif_removed","key":"..."}
{"type":"notif_snapshot","items":[ ...notif objects without "type"... ]}   // sent after welcome

// host → phone
{"type":"notif_reply","key":"...","action":0,"text":"Tamam"}
{"type":"notif_action","key":"...","action":1}
{"type":"notif_dismiss","key":"..."}
// phone → host result for the three above
{"type":"notif_result","key":"...","ok":true,"error":null}
```
Ongoing/foreground-service notifications and the agent's own notifications are not forwarded.

## 7. Screen (APK mode: MediaProjection)

```jsonc
// host → phone
{"type":"screen_start","maxSize":1280,"fps":12,"quality":60}
{"type":"screen_stop"}
{"type":"screen_config","maxSize":960,"fps":8,"quality":45}   // live change
```
- If no active projection: the phone posts a high-priority notification "PC ekranı görmek istiyor – dokun" (and launches the consent activity directly if it is allowed to, e.g. app in foreground / overlay permission), sends `status` with `screen.state="awaiting_consent"`. The user must accept the Android system dialog **on the phone**. This cannot be bypassed and MUST NOT be automated.
- On accept → `screen.state="streaming"` with real `width/height` (after scaling), then binary `0x01` JPEG frames.
- Phone keeps at most **1 frame in flight** (drops frames when the socket buffer is non-empty) so latency stays low on slow links.
- Projection stops when the host sends `screen_stop`, the socket drops for > 30 s, or Android revokes it (e.g. screen lock on some versions) → `screen.state="idle"`.

## 8. Input (APK mode: AccessibilityService)

All coordinates are **normalized** 0..1 relative to the streamed frame.
```jsonc
{"type":"tap","x":0.5,"y":0.3}
{"type":"longpress","x":0.5,"y":0.3,"ms":600}
{"type":"swipe","x1":0.5,"y1":0.8,"x2":0.5,"y2":0.2,"ms":250}
{"type":"scroll","x":0.5,"y":0.5,"dy":1}      // dy>0 = content moves up (wheel down)
{"type":"key","key":"back|home|recents|notifications|quick_settings|lock_screen|screenshot"}
{"type":"text","text":"merhaba"}              // appended to focused editable node
{"type":"text_set","text":"merhaba"}          // replaces focused node text
{"type":"backspace"}
{"type":"enter"}
// phone → host if accessibility is off
{"type":"input_unavailable","reason":"accessibility_disabled"}
```

## 9. Files (MediaStore)

Roots: `images`, `videos`, `audio`, `downloads`. Uploads go to `Download/SyncBridge/`.
```jsonc
// host → phone
{"type":"files_list","id":"r1","root":"images","offset":0,"limit":100}
// phone → host
{"type":"files_result","id":"r1","root":"images","total":1532,
 "items":[{"itemId":1234,"name":"IMG_001.jpg","size":2048000,"modified":1765350000000,"mime":"image/jpeg"}]}

{"type":"thumb_get","id":"t1","root":"images","itemId":1234}          // → binary 0x04
{"type":"file_get","id":"d1","root":"images","itemId":1234}
{"type":"file_begin","id":"d1","name":"IMG_001.jpg","size":2048000}   // then binary 0x02 chunks
{"type":"file_end","id":"d1","sha256":"<hex>"}

{"type":"file_put_begin","id":"u1","name":"rapor.pdf","size":123456,"mime":"application/pdf"}
// binary 0x03 chunks
{"type":"file_put_end","id":"u1","sha256":"<hex>"}
{"type":"file_put_result","id":"u1","ok":true,"error":null}

{"type":"file_error","id":"d1","error":"not_found|permission_denied|io"}
```

## 10. Apps & ADB helper

```jsonc
{"type":"apps_list","id":"a1"}
{"type":"apps_result","id":"a1","items":[{"pkg":"com.whatsapp","label":"WhatsApp"}]}

// Wireless debugging (only if WRITE_SECURE_SETTINGS was granted once via wireless adb)
{"type":"adb_enable"}      // phone sets Settings.Global adb_wifi_enabled=1 (works only on Wi-Fi)
// → phone answers with a fresh "status" (adb.port filled when known via NSD _adb-tls-connect._tcp)

{"type":"ring"}            // play a sound / find my phone (best effort)
```

## 11. Revocation

Host UI "Remove device": deletes key hash; if connected sends `{"type":"error","code":"revoked"}` and closes 4403.
Phone UI "Forget PC": deletes local credentials and sends `{"type":"unpair"}` first if connected; host deletes the device.
