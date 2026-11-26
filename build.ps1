<#
  Tests, publishes and packages the application. Run from PowerShell on Windows:
      powershell -ExecutionPolicy Bypass -File .\build.ps1
  Options:
      -SkipInstaller   stop after publishing
#>
param(
    [string]$Version = "1.0.0",
    [switch]$SkipInstaller
)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

function Invoke-Step([string]$Title, [scriptblock]$Command) {
    Write-Host "`n=== $Title ===" -ForegroundColor Cyan
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$Title failed (exit code $LASTEXITCODE)." }
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "The .NET 10 SDK is required:  winget install Microsoft.DotNet.SDK.10"
}

Invoke-Step "Business rule tests" { dotnet run --project tests/SuitRental.Tests -c Release }
Invoke-Step "Database tests (real SQLite)" { dotnet run --project tests/SuitRental.Infrastructure.SmokeTests -c Release }

$publish = Join-Path $PSScriptRoot "artifacts\publish"
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
Invoke-Step "Publish (self-contained, win-x64)" {
    dotnet publish src/SuitRental.Desktop -c Release -r win-x64 --self-contained true -p:Version=$Version -o $publish
}

if ($SkipInstaller) { Write-Host "`nPublished to $publish" -ForegroundColor Green; return }

$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    throw "Inno Setup 6 was not found. Install it with:  winget install JRSoftware.InnoSetup"
}
Invoke-Step "Installer" { & $iscc "/DAppVersion=$Version" "installer\SuitRental.iss" }
Write-Host "`nInstaller: artifacts\installer\SuitRental-Setup-$Version.exe" -ForegroundColor Green
