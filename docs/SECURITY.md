# Security model (draft)

## Scope

SyncBridge is for controlling **your own** devices. Every capability requires an explicit, visible grant on the phone. It is not, and must never become, a covert monitoring tool.

## Non-negotiable rules

1. No Android permission or system dialog is auto-accepted, hidden or clicked programmatically.
2. The persistent foreground-service notification is always shown while the agent runs.
3. `FLAG_SECURE` content is never bypassed.
4. adb ports are never exposed to the public Internet. Remote access is only via a private WireGuard/Tailscale network or an authenticated, end-to-end encrypted WebRTC session.
5. Personal content (screens, files, messages, notifications) is never stored on a server. A relay, if used, only forwards encrypted traffic.

## Pairing

- Host generates a 256-bit single-use token (10 min TTL) and its ECDSA P-256 certificate fingerprint.
- Link / QR: `syncbridge://pair?host=<addr>&token=<token>&fp=<sha256(host cert)>`.
- The phone pins the host certificate by fingerprint during TLS (prevents MITM), generates a non-exportable key in Android Keystore and returns its certificate.
- The token is deleted on first use or expiry. Afterwards both sides authenticate with mutual TLS 1.3 using the pinned certificates — no codes on reconnect.

## Key storage

| Side | Key | Storage |
|---|---|---|
| Android | ECDSA P-256 | Android Keystore (TEE / StrongBox when available), non-exportable |
| Windows | ECDSA P-256 | Encrypted with DPAPI (CurrentUser) |

## Revocation

Either side can revoke. The peer fingerprint is added to a deny list, sessions are closed, and adb authorization for the host key can be removed from the phone in Developer options ("Revoke USB debugging authorizations").

## Threats considered

| Threat | Mitigation |
|---|---|
| Stolen pairing link | Single use, 10 min TTL, cert-pinned; user sees the host name and approves on the phone |
| Network attacker | mTLS 1.3, pinned certs; WireGuard underneath for remote |
| Lost / stolen PC | Revoke from the phone; host keys protected by DPAPI + Windows login |
| Malicious app on phone | Agent's gRPC server only accepts pinned client certs |
| Exposed adb | adb only bound through LAN or tailnet; docs forbid port forwarding 5555 / wireless debugging ports |
