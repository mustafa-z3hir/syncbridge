# SyncBridge

**Open-source Android ↔ Windows 11 bridge: live screen & control, independent virtual displays, file sync and notifications — across networks, with persistent secure pairing.**

> Status: **Phase 2 implemented (Windows Desktop + Android APK + USB-free Wireless ADB)**. Unit and simulated-phone integration tests pass; physical device testing is pending.

SyncBridge combines two layers so it works **without USB**:
1. **Android Companion App (`SyncBridge.apk`)**: Installed via a one-time pairing link/QR. Runs a persistent `ForegroundService` over TLS-pinned WebSocket (LAN or Tailscale/WireGuard), surviving reboots and mobile-data networks. Handles notifications + inline replies, MediaStore file sync, live screen (`MediaProjection`) and remote input (`AccessibilityService`).
2. **Wireless ADB + `scrcpy` (Optional, USB-free)**: Paired once via QR/pairing code in the **Gelişmiş (ADB)** tab to unlock low-latency `scrcpy`, screen-off control (`-S`), and independent virtual displays (**Mode A**, `--new-display`).

## What works today

| Component | State |
|---|---|
| `desktop/src/SyncBridge.Host` — HTTP pairing/APK server + WSS mTLS-pinned WebSocket server + SQLite + DPAPI cert store | ✅ tested (10/10 host integration tests with simulated phone) |
| `desktop/src/SyncBridge.Desktop` — Windows 11 WPF app (multi-device, QR pairing, live screen, notifications, files, wireless ADB/scrcpy) | ✅ compiled & launch-verified |
| `desktop/src/SyncBridge.Core` — device probing, OEM detection, scrcpy command builder, wireless ADB QR/mDNS helper | ✅ tested (21/21 unit tests) |
| `android/` (`dev.syncbridge.agent`) — Kotlin + Jetpack Compose APK (`android/dist/SyncBridge.apk`) | ✅ compiled & release-signed (13/13 JVM unit tests) |
| `tools/compat-bench` — measures virtual display, screen-off, encoders & per-app behaviour on a real phone | ✅ usable |

## Honest limits (by design of Android, not bugs)

- Apps that set `FLAG_SECURE` (Snapchat, banking apps, "view once" media…) appear **black** when captured. SyncBridge does not bypass this.
- An app has one task: opening the same app on the PC moves it off the phone screen; it cannot run twice at the same time.
- Android 14+ asks for consent every time `MediaProjection` (APK screen capture) starts.
- Android disables wireless debugging on reboot and only runs it on Wi-Fi. After a reboot on mobile data, notifications and files reconnect automatically; `scrcpy` waits for Wi-Fi (or uses the consent-based APK screen mode).

## Quick start (Desktop + Phone)

1. Run the Windows app:
   ```powershell
   dotnet run --project desktop/src/SyncBridge.Desktop -c Release
   ```
2. Click **Yeni cihaz ekle**, scan the QR code or send the pairing link to your phone.
3. Download & install `SyncBridge.apk`, tap the pair button in the browser, confirm pairing, and grant the requested permissions in the wizard.
4. *(Optional, USB-free)* Open **Gelişmiş (ADB)** tab → **QR ile Eşleştir** to enable `scrcpy` and independent virtual displays (Mode A).

## Try compat-bench (Phase 1)

```powershell
dotnet run --project tools/compat-bench -- --interactive
```

## Repository layout

```
desktop/      Windows host (Core, Host, Desktop WPF, Tests)
android/      Android agent (Kotlin / Jetpack Compose, dist/SyncBridge.apk)
protocol/     Draft gRPC / Protobuf contract (future)
tools/        compat-bench
docs/         PROTOCOL.md, ANDROID.md, DESKTOP.md, ARCHITECTURE.md, SECURITY.md, COMPATIBILITY.md
```

## Security principles

Owner-controlled devices only · every Android permission granted by the user · pairing links single-use and short-lived · pinned self-signed cert (SHA-256 DER) + per-device keys · revocable from both sides · adb never exposed to the Internet · no personal content stored on servers. See [docs/SECURITY.md](docs/SECURITY.md).

## License

Apache-2.0
