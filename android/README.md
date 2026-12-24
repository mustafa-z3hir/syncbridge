# Android agent (Phase 2)

Kotlin / Jetpack Compose companion app. Planned modules (see `docs/ARCHITECTURE.md`):

- `service/` — foreground service (`connectedDevice` + `dataSync`), boot receiver, network monitor, adb bootstrap
- `features/notifications` — `NotificationListenerService`, `RemoteInput` replies
- `features/filesync` — MediaStore + Storage Access Framework, delta engine
- `features/sms` — optional, user-granted
- `features/fallbackscreen` — MediaProjection + AccessibilityService (WebRTC fallback, consent per session)

Building requires JDK 17+ and the Android SDK (not installed yet on this machine).
