# Contributing to AirBridge

Thank you for your interest in improving **AirBridge**!

## Design Principles

Before submitting a pull request, please keep AirBridge's core philosophy in mind:

1. **Zero Third-Party Dependencies**: AirBridge compiles using only built-in `.NET 11` / WPF / ASP.NET Core Kestrel / browser APIs — no external NuGet or npm packages.
2. **Local-First & Private**: Zero telemetry, zero analytics, zero external cloud relays. All traffic stays strictly on the user's LAN.
3. **Calm, Minimalist UX**: Favor progressive disclosure and clean Apple-inspired defaults over cluttered toolbars.
4. **Trilingual Parity**: Every new user-facing string should be added to all three languages (`zh`, `en`, `ja`) in both `LocalizationService.cs` (Windows) and `WebUI/app.js` (iPhone).

## Local Development

```powershell
# Build solution
dotnet build AirBridge.sln -c Release

# Run all 16 automated tests
dotnet run --project tests\AirBridge.Tests\AirBridge.Tests.csproj -c Release
```

## Pull Request Workflow

1. Fork the repository and create a descriptive feature branch (`feat/...` or `fix/...`).
2. Add or update automated tests in `tests/AirBridge.Tests/Program.cs` for any protocol, security, or service changes.
3. Verify `dotnet build AirBridge.sln -c Release` produces **0 warnings and 0 errors** and all automated tests pass.
4. Open a pull request describing the user benefit and testing performed.
