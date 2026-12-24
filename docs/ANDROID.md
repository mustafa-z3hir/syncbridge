# SyncBridge Android Agent (`android/`)

Kotlin + Jetpack Compose companion app (`dev.syncbridge.agent`, `minSdk 26`, `targetSdk 35`, `compileSdk 35`).

## Build Instructions

### Prerequisites
- **JDK 17** (e.g. Microsoft OpenJDK 17)
- **Android SDK** with `platform-tools`, `platforms;android-35`, `build-tools;35.0.1`
- `android/local.properties` pointing to your SDK (gitignored):
  ```properties
  sdk.dir=C\:\\Users\\<user>\\AppData\\Local\\Android\\Sdk
  ```

### Release Signing
Release builds read `android/keystore.properties` (gitignored) pointing to `%APPDATA%\SyncBridge\signing\release.jks` so subsequent APK updates keep the same signature. If `keystore.properties` is absent, `assembleRelease` falls back to debug signing.

### Commands
Run from `android/`:
```powershell
.\gradlew.bat test
.\gradlew.bat assembleDebug
.\gradlew.bat assembleRelease
```
The release APK is copied to `android/dist/SyncBridge.apk` (gitignored) so the Windows host can serve it during pairing.

## Permissions & Why They Are Used

| Permission | Purpose |
|---|---|
| `INTERNET`, `ACCESS_NETWORK_STATE`, `CHANGE_NETWORK_STATE`, `ACCESS_WIFI_STATE` | Outbound TLS-pinned WebSocket to paired PCs, network-available fast reconnect, local Wi-Fi IP lookup |
| `FOREGROUND_SERVICE`, `FOREGROUND_SERVICE_CONNECTED_DEVICE`, `FOREGROUND_SERVICE_DATA_SYNC`, `FOREGROUND_SERVICE_MEDIA_PROJECTION` | Persistent connection service; `mediaProjection` type is added only after user consent |
| `POST_NOTIFICATIONS` (API 33+) | Persistent connection notification and high-priority screen-share consent prompt |
| `RECEIVE_BOOT_COMPLETED` | Auto-start after device unlock (`BOOT_COMPLETED`, `USER_UNLOCKED`, `MY_PACKAGE_REPLACED`) |
| `REQUEST_IGNORE_BATTERY_OPTIMIZATIONS` | Keep WebSocket connection alive in background |
| `READ_MEDIA_IMAGES/VIDEO/AUDIO` (API 33+), `READ_MEDIA_VISUAL_USER_SELECTED` (API 34+), `READ_EXTERNAL_STORAGE` (≤ API 32) | Browse and download media/downloads from PC via MediaStore |
| `SYSTEM_ALERT_WINDOW` (optional) | Allows launching `ScreenConsentActivity` directly when PC requests screen sharing |
| `WRITE_SECURE_SETTINGS` (optional, granted via `adb shell pm grant`) | Enables `adb_wifi_enabled` on request or automatically on boot/Wi-Fi |
| `BIND_NOTIFICATION_LISTENER_SERVICE` | Forward notifications, snapshot, reply via `RemoteInput`, trigger actions, dismiss |
| `BIND_ACCESSIBILITY_SERVICE` | Dispatch gestures (`tap`, `longpress`, `swipe`, `scroll`), global keys, and text input |

## Android-Version Caveats
- **Android 13+ (API 33+) Restricted Settings**: Sideloaded APKs have Accessibility and Notification Listener disabled by default until the user opens *App Info → ⋮ → Allow restricted settings*. The Permission Wizard explains this and provides an App Info shortcut.
- **Android 14+ (API 34+)**:
  - Partial photo/video selection (`READ_MEDIA_VISUAL_USER_SELECTED`) is detected and shown as *Partial* in the UI.
  - `MediaProjection` registers `MediaProjection.Callback` before `createVirtualDisplay`, uses one `VirtualDisplay` per token (`resize` + surface swap on rotation), and starts the `mediaProjection` foreground service type only after user consent.
- **Android 15+ (API 35+) `BOOT_COMPLETED` FGS Restriction**: Starting a `dataSync` or `mediaProjection` foreground service directly from `BOOT_COMPLETED` is disallowed on Android 15. `BootReceiver` passes `from_boot=true` so `SyncBridgeService` starts with `FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE` only when launched from boot (wrapped in `try/catch` for OEM restrictions).
- **Direct Boot (`LOCKED_BOOT_COMPLETED`)**: Credentials are encrypted with an Android Keystore AES-256-GCM key and stored in credential-encrypted `SharedPreferences`. `BootReceiver` skips `LOCKED_BOOT_COMPLETED` and waits for `ACTION_USER_UNLOCKED` / `BOOT_COMPLETED`.

## Verification Status
- **Verified locally**: JVM unit tests (`DeepLinkParserTest`, `PinMatcherTest`, `BackoffStrategyTest`, `ProtocolCodecTest`, `BinaryFramesTest`, `CoordinateMapperTest`), `assembleDebug`, and `assembleRelease` (signed with `release.jks`).
- **Compiled only (not runtime-tested here; no physical device/emulator attached)**: `SyncBridgeService` live WebSocket + TLS pinning against Windows host, `MediaProjection` capture, `SyncAccessibilityService` gesture/text injection, `SyncNotificationListener`, `MediaStoreRepository`, `BootReceiver`, and `NsdManager` `_adb-tls-connect._tcp` discovery.

## Deviations / Interpretations from `PROTOCOL.md`
- **Downloads root on API < 29**: `MediaStore.Downloads` was introduced in API 29; on API 26–28, `MediaStoreRepository` queries `MediaStore.Files` filtered by `DATA LIKE '%/Download/%'` and writes uploads to `Environment.DIRECTORY_DOWNLOADS/SyncBridge`.
- **Scroll direction**: `scroll` with `dy > 0` ("content moves up / wheel down") is mapped to an upward finger swipe around `(x, y)`.
- **ADB port**: `adb.port` in `status` is `0` until `NsdManager` resolves `_adb-tls-connect._tcp` on the local device.
- **Backspace / Enter**: `backspace` edits the focused editable node via `ACTION_SET_TEXT` (dropping the last character); `enter` uses `ACTION_IME_ENTER` on API 30+ and falls back to `ACTION_CLICK` below API 30.
