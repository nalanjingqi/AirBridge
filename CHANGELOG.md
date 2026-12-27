# Changelog

All notable changes to **AirBridge** are documented in this file.

## [2.0.0] - 2026-12-27

### Added
- **Apple Minimalist Redesign (macOS Sequoia + iOS 18)**:
  - Redesigned Windows desktop UI around a calm macOS unified sidebar (vertical sliding selection pill, Tools section, compact QR + 6-digit PIN pairing card) and minimalist content workspace with Apple Daylight & Midnight Graphite themes.
  - Redesigned iPhone WebUI / PWA to an iOS 18 native-inspired 4-tab floating dock (`Send`, `Receive`, `Library`, `Clipboard`), moving Shortcuts/PWA guide into a drag-to-dismiss header sheet and collapsing advanced send options into a clean progressive-disclosure drawer.
- **Native-Caliber Frontend Interactions**:
  - Horizontal touch swipe between tabs, PWA pull-to-refresh, real drag-to-dismiss bottom sheets, swipeable media lightbox gallery with double-tap 2× image zoom & keyboard arrows, full-window drag-and-drop portal, global `Ctrl+V` paste, batch queue controls (`Pause All`, `Resume All`, `Retry Failed`, `Clear Done`), live local image thumbnails, and PIN error shake feedback.
- **Live Multi-Language Support (`zh` / `en` / `ja`)**:
  - Instant zero-restart switching across Windows desktop, system tray, iPhone WebUI, and `/cert-guide` HTTPS guide, with real-time host-to-phone sync and independent iPhone overrides.
- **Bespoke Squircle App Icon Suite**:
  - 7-resolution Windows 11 superellipse `.ico` + iOS full-bleed `apple-touch-icon` & PWA icons.
- **Power Continuity Suite**:
  - Incremental photo backup deduplication & full folder-structure upload.
  - Real-time Win32 `WM_CLIPBOARDUPDATE` clipboard monitor with password-manager exclusion.
  - Authorized read-only Shared Media & Document Library with recursive search, HTTP Range 4K streaming, and streaming ZIP.
  - Persistent transfer history with search, one-click category filter chips, and end-to-end SHA-256 verification (`HTTP 422` corruption rejection).
  - One-click connection diagnostics engine, built-in Windows high-res Image Lightbox, and illustrated `/cert-guide` HTTPS CA onboarding page.
  - Multi-PC mDNS LAN Radar (`_airbridge._tcp.local`) for direct PC-to-PC SHA-256 verified file & text transfer.
- **16-Test Automated Verification Suite**:
  - Covers QR Reed-Solomon decoding, filename & traversal guards, mDNS RFC 6762/6763 wire protocol, Named Pipe IPC, parallel out-of-order cross-restart resume, approval/kick workflow, live HTTPS TLS + companion guard, incremental backup, read-only library, SHA-256 verification, diagnostics, peer radar, PC-to-PC transfer, and trilingual completeness.
