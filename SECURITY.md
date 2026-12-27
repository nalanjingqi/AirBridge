# Security Policy

## Security Architecture

AirBridge is engineered for safe, private local-network transfers:

- **LAN-Only Operation**: No cloud servers, no external signaling, no telemetry.
- **6-Digit PIN Authentication**: Constant-time token verification (`CryptographicOperations.FixedTimeEquals`) via `X-AirBridge-Token` header, `HttpOnly` SameSite cookie, or QR pairing token.
- **Path Traversal & Sandbox Defense**: Strict filename sanitization (`MimeTypeHelper`), Windows reserved device name protection (`CON`, `PRN`, `NUL`, etc.), and canonical `Path.GetFullPath` boundary enforcement across uploads, folder sharing, and read-only Shared Libraries.
- **End-to-End Integrity**: Optional SHA-256 digest verification on upload completion rejects corrupted payloads (`HTTP 422`) and cleans up temporary files immediately.
- **Clipboard Privacy Guard**: When live clipboard sync is enabled, AirBridge checks the foreground process and automatically skips sensitive password managers (e.g., 1Password, Bitwarden, KeePass, Dashlane, LastPass).
- **Optional Local HTTPS**: Pure-C# RSA-2048 Local Root CA + SAN server certificate generation (`CertificateService`) encrypts LAN traffic with TLS. When HTTPS is enabled, the companion HTTP helper port strictly serves only `/ca.cer` and `/cert-guide`, redirecting `/` to HTTPS and blocking `/api/*` with `HTTP 426 Upgrade Required`.

## Reporting a Vulnerability

If you discover a security vulnerability, please **do not** open a public issue. Instead, report it privately via GitHub Security Advisories (**Security → Advisories → Report a vulnerability**) with reproduction steps and impact details so we can investigate and ship a fix promptly.
