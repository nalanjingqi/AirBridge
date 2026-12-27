<div align="center">
  <img src="assets/icon.png" alt="AirBridge Icon" width="112" height="112" />
  <h1>AirBridge</h1>
  <p><strong>AirDrop-like, zero-dependency, full-speed LAN file transfer between iOS and Windows.</strong></p>

  <p>
    <strong>English</strong> ·
    <a href="README.zh-CN.md">简体中文</a> ·
    <a href="README.ja.md">日本語</a>
  </p>

  <p>
    <img src="https://img.shields.io/badge/Platform-Windows%20%2B%20iOS%20Safari%2FPWA-007AFF?style=flat-square" alt="Platform" />
    <img src="https://img.shields.io/badge/.NET-11.0-512BD4?style=flat-square" alt=".NET 11.0" />
    <img src="https://img.shields.io/badge/Third--Party%20Deps-0-34C759?style=flat-square" alt="Zero Dependencies" />
    <img src="https://img.shields.io/badge/Languages-EN%20%7C%20ZH%20%7C%20JA-0A84FF?style=flat-square" alt="Languages" />
    <img src="https://img.shields.io/badge/License-MIT-blue?style=flat-square" alt="MIT License" />
  </p>
</div>

---

**AirBridge** turns a single lightweight Windows executable (`AirBridge.exe`, ~1.4 MB) into an embedded local-network transfer hub. Scan the QR code with your iPhone camera (no App Store install, no Apple Developer account, no Mac, no cloud servers) and transfer original-quality photos, 100 GB+ 4K videos, full folders, screenshots, and live clipboards at full Wi-Fi speed.

## Highlights

### Apple-Inspired Minimalist Design & Fluid Interactions
- **macOS Sequoia Desktop Experience**: Unified left sidebar, crisp Light & Dark themes, live throughput waveform, built-in high-resolution Image Lightbox, and full-window AirDrop-style drag-and-drop portal.
- **iOS 18 Web / PWA Experience**: Clean 4-tab floating translucent dock (`Send`, `Receive`, `Library`, `Clipboard`), horizontal swipe tab switching, PWA pull-to-refresh, drag-to-dismiss bottom sheets, swipeable media lightbox with double-tap zoom, and progressive-disclosure transfer options.
- **Live Trilingual UI**: Instant zero-restart switching between **English**, **简体中文**, and **日本語** across Windows, iPhone WebUI, tray menu, and HTTPS certificate guide — with real-time host-to-phone sync.

### Extreme Speed & Reliability
- **Unlimited File Size**: 1 MB pooled buffer streaming straight to disk with upfront free-space and FAT32 4 GB checks — built for 10 GB / 50 GB / 100 GB+ ProRes videos and archives.
- **3-Way Parallel Acceleration**: Uploads 3 small/medium files concurrently, or switches automatically to 3 parallel chunk streams (`RandomAccess.WriteAsync`) for large files (`>= 32 MB`).
- **Cross-Restart Resumable Uploads**: Completed chunks persist in `.part.meta.json`. Pause, drop Wi-Fi, close Safari, or reboot Windows — re-selecting the same file resumes cleanly from where it stopped.
- **End-to-End SHA-256 Integrity Verification**: Computes and verifies SHA-256 digests automatically and rejects corrupted files (`HTTP 422`).

### Everyday Continuity Features
- **Fixed `airbridge.local` Domain**: Pure-C# RFC 6762/6763 mDNS responder so bookmarks, PWA icons, and iOS Shortcuts keep working even when your router assigns a new LAN IP.
- **iOS Shortcuts One-Tap Share**: Send photos or files straight from the iOS Share Sheet like AirDrop.
- **Windows Explorer Right-Click & `Ctrl+V` Screenshots**: Send files from Explorer right-click menu via Named Pipe IPC, or press `Ctrl+V` after taking a screenshot to push lossless PNG straight to iPhone.
- **Incremental Photo Backup & Folder Preservation**: Skip already-backed-up photos automatically and upload full directory trees intact.
- **Shared Read-Only Media Library**: Authorize PC movie, photo, or document folders for iPhone browsing, recursive search, HTTP Range 4K video streaming, and on-the-fly ZIP download.
- **Real-Time Bidirectional Clipboard Sync**: Instant Win32 `WM_CLIPBOARDUPDATE` sync with automatic password-manager exclusion.
- **Multi-PC LAN Radar**: Discover nearby Windows PCs running AirBridge (`_airbridge._tcp.local`) for direct PC-to-PC SHA-256 verified file & clipboard transfer.
- **Public Wi-Fi Protection & Local HTTPS**: 6-digit PIN auth, optional receive confirmation modal (`Allow Once` / `Trust Device` / `Deny`), connected device manager, 1-click connection diagnostics, and optional pure-C# local Root CA + SAN TLS encryption with an illustrated `/cert-guide` setup page.

---

## Quick Start

1. Download `AirBridge.exe` from [Releases](../../releases) (or build from source below) and launch it on Windows.
2. On first launch, click **Allow Windows Firewall** at the bottom of the sidebar (permits the LAN port and UDP 5353 mDNS).
3. Ensure your iPhone and Windows PC are on the same Wi-Fi (or iPhone Personal Hotspot) and scan the QR code with the iPhone Camera app.

> **Tip:** In iPhone Safari, tap **Share → Add to Home Screen** for a full-screen native-like AirBridge app icon, or tap the top-right **⚡** button to set up **iOS Shortcuts** one-tap sending.

---

## Build & Test from Source

**Requirements:** Windows 10/11 + [.NET 11.0 SDK](https://dotnet.microsoft.com/) (zero third-party NuGet packages).

```powershell
# Build Release
dotnet build AirBridge.sln -c Release

# Run the full 16-test automated verification suite
dotnet run --project tests\AirBridge.Tests\AirBridge.Tests.csproj -c Release --no-build

# Publish single-file executable (framework-dependent, ~1.4 MB)
.\scripts\build-release.ps1

# Or publish fully self-contained single-file executable (no .NET runtime required on target PC)
.\scripts\build-release.ps1 -SelfContained
```

---

## Documentation

- [Architecture & Protocol Reference](docs/ARCHITECTURE.md)
- [Changelog](CHANGELOG.md)
- [Contributing Guide](CONTRIBUTING.md)
- [Security Policy](SECURITY.md)

## License

Released under the [MIT License](LICENSE).
