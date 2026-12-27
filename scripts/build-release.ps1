<#
.SYNOPSIS
    Builds, tests, and publishes AirBridge single-file Windows executables.
.EXAMPLE
    .\scripts\build-release.ps1
    .\scripts\build-release.ps1 -SelfContained
#>
param(
    [switch]$SelfContained,
    [switch]$SkipTests,
    [string]$OutputDir = "release"
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $RepoRoot

try {
    Write-Host "==> Building AirBridge.sln (Release)..." -ForegroundColor Cyan
    dotnet build AirBridge.sln -c Release
    if ($LASTEXITCODE -ne 0) { throw "Build failed." }

    if (-not $SkipTests) {
        Write-Host "==> Running automated verification suite..." -ForegroundColor Cyan
        dotnet run --project tests\AirBridge.Tests\AirBridge.Tests.csproj -c Release --no-build
        if ($LASTEXITCODE -ne 0) { throw "Automated tests failed." }
    }

    $scFlag = if ($SelfContained) { "true" } else { "false" }
    Write-Host "==> Publishing single-file win-x64 (SelfContained=$scFlag) to $OutputDir..." -ForegroundColor Cyan
    dotnet publish src\AirBridge\AirBridge.csproj `
        -c Release `
        -r win-x64 `
        --self-contained $scFlag `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=$scFlag `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        -o $OutputDir

    if ($LASTEXITCODE -ne 0) { throw "Publish failed." }

    $exe = Get-Item (Join-Path $OutputDir "AirBridge.exe")
    $hash = (Get-FileHash $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host ""
    Write-Host "Published: $($exe.FullName) ($([Math]::Round($exe.Length / 1MB, 2)) MB)" -ForegroundColor Green
    Write-Host "SHA-256:   $hash" -ForegroundColor Gray
}
finally {
    Pop-Location
}
