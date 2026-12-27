## Summary

<!-- Briefly describe what this pull request changes and why. -->

## Checklist

- [ ] Zero third-party NuGet / npm dependencies added (or explicitly discussed in an issue)
- [ ] Works cleanly in both Light and Dark themes (Windows & iPhone WebUI)
- [ ] All user-facing strings localized across `zh`, `en`, and `ja`
- [ ] `dotnet build AirBridge.sln -c Release` succeeds with 0 warnings and 0 errors
- [ ] `dotnet run --project tests/AirBridge.Tests/AirBridge.Tests.csproj -c Release` passes all tests
