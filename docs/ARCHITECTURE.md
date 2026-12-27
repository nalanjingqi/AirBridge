# AirBridge Architecture & Protocol Reference

AirBridge is a single-binary Windows application (`.NET 11.0-windows`, WPF + WinForms Tray + embedded ASP.NET Core Kestrel) serving an embedded zero-build HTML/CSS/JS PWA to iOS devices over the local network.

## High-Level Topology

```
┌───────────────────────────────────────────┐        LAN (Wi-Fi / Hotspot)        ┌─────────────────────────────────────┐
│           Windows (AirBridge.exe)         │ <─────────────────────────────────> │       iPhone / iPad (Safari/PWA)    │
│                                           │                                     │                                     │
│  WPF UI (MainWindow) ──► TransferHub      │  HTTP(S) REST + Range + ZIP Stream  │  Embedded WebUI (index/app.css/js)  │
│         │                    │            │  WebSocket (/ws) Live Push Events   │  3-Way Parallel Chunk Engine        │
│         ├── ClipboardMonitorService       │  mDNS UDP 5353 (airbridge.local)    │  Pure-JS + WebCrypto SHA-256        │
│         ├── BackupIndexService            │                                     │  iOS Shortcuts (/api/shortcut/*)    │
│         ├── HistoryStoreService           │                                     └─────────────────────────────────────┘
│         ├── CertificateService (Local CA) │
│         ├── MdnsResponderService          │  mDNS _airbridge._tcp.local         ┌─────────────────────────────────────┐
│         ├── NetworkDiagnosticsService     │ <─────────────────────────────────> │    Nearby Windows PCs (AirBridge)   │
│         └── PeerTransferClient            │  PC-to-PC Direct SHA-256 Transfer   └─────────────────────────────────────┘
└───────────────────────────────────────────┘
```

## Core Subsystems (`src/AirBridge/`)

| Module | Responsibility |
| --- | --- |
| `Services/LanServer.cs` | Embedded Kestrel server: REST APIs, chunked upload pipeline, HTTP Range media streaming, streaming ZIP, WebSocket hub, localized `/cert-guide`, and HTTPS companion guard. |
| `Services/TransferHub.cs` | Thread-safe central state store for shared items, active/completed transfers, clipboard history, authorized library roots, trusted devices, approval workflow, and throughput telemetry. |
| `Services/MdnsResponderService.cs` | Pure-C# RFC 6762/6763 UDP 5353 multicast responder for `airbridge.local`, `_http._tcp.local`, and `_airbridge._tcp.local` peer radar discovery. |
| `Services/CertificateService.cs` | Pure-C# local Root CA and SAN TLS certificate generator (covers `airbridge.local` + active LAN IPs). |
| `Services/QrCodeGenerator.cs` | Pure-C# ISO/IEC 18004 QR encoder with Galois Field Reed-Solomon ECC (Versions 1–10). |
| `Services/BackupIndexService.cs` | Persisted incremental backup fingerprint index (`%LocalAppData%\AirBridge\backup_index.json`) for duplicate photo skipping. |
| `Services/HistoryStoreService.cs` | Atomic JSON persistence for received file records (including SHA-256 digests) and clipboard text history. |
| `Services/ClipboardMonitorService.cs` | Win32 `AddClipboardFormatListener` (`WM_CLIPBOARDUPDATE`) watcher with self-write echo suppression and password-manager process filtering. |
| `Services/LocalizationService.cs` | Live dynamic `ResourceDictionary` localization engine (`zh` / `en` / `ja`) completely decoupled from Light/Dark theme switching. |
| `Services/PeerTransferClient.cs` | Direct PC-to-PC HTTP(S) client supporting chunked transfer, live progress callbacks, and end-to-end SHA-256 validation. |
| `Services/NetworkDiagnosticsService.cs` | Automated checks for Kestrel loopback health, Windows Firewall rules, Wi-Fi link speed, mDNS status, and disk free space / FAT32 warnings. |
| `Services/SingleInstanceIpcService.cs` | Named Pipe IPC allowing Windows Explorer right-click multi-selection to route files cleanly into the single running instance. |

## Resumable Parallel Upload Protocol

1. **`POST /api/upload/init`**: Client sends `{ fileName, totalBytes, fileKey, relativePath, source }`. Server validates disk space & optional approval workflow, matches any persisted `.part.meta.json` by `fileKey`, and returns `{ uploadId, chunkSize, totalChunks, completedChunks, resumed }`.
2. **`PUT /api/upload/{id}/chunk?offset=...&chunkIndex=...`**: Client uploads up to 3 chunks in parallel; server writes directly to the `.part` file via `RandomAccess.WriteAsync` at exact byte offsets and persists completed chunk indices.
3. **`POST /api/upload/{id}/complete`**: Client optionally sends `{ expectedSha256 }`. Server verifies every chunk index `0..totalChunks-1` is present, validates SHA-256 (returning `422 Unprocessable Entity` and cleaning up on mismatch), atomically moves `.part` to final destination, runs optional HEIC→JPG conversion & date/category auto-organization, updates history & backup index, and broadcasts `received_updated` over WebSocket.
