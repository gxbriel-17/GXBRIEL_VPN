# ==============================================================================
# GXBRIEL_VPN - Portable Build for Personal Use & Friends
# ==============================================================================
# Builds a ready-to-run portable distribution into 'local-build\GXBRIEL_VPN'.
# Includes .NET 9 self-contained runtime, cores, and routing assets.
# No installers, no remote releases needed.
# ==============================================================================

param(
    [string]$Architecture = "win-x64",
    [string]$OutputDir = "local-build",
    [switch]$CreateZip
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host " GXBRIEL_VPN * Build for Personal Use & Friends           " -ForegroundColor Cyan
Write-Host " Target: $Architecture * Output: $OutputDir                " -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan

$releaseScript = Join-Path $PSScriptRoot "build-release.ps1"
if (-not (Test-Path $releaseScript)) {
    throw "Release script not found: $releaseScript"
}

$releaseArgs = @(
    "-ExecutionPolicy", "Bypass",
    "-File", $releaseScript,
    "-Channel", "Friends",
    "-Architecture", $Architecture,
    "-OutputDir", $OutputDir,
    "-SkipInstaller"
)

if (-not $CreateZip) {
    $releaseArgs += "-SkipPortableZip"
}

Write-Host "[1/2] Building and packaging portable application..." -ForegroundColor Yellow
& powershell @releaseArgs

$targetFolder = "$repoRoot\$OutputDir\GXBRIEL_VPN"
$readmeFile = "$targetFolder\HOW_TO_RUN.txt"
$readmeContent = @"
=====================================================
            GXBRIEL_VPN - Portable Edition
=====================================================

How to run:
1. Run GXBRIEL_VPN.exe
2. Everything is included (.NET 9 runtime, Xray, sing-box, Tor, geo-databases).
3. No installation needed. Portable folder for you and friends.

Enjoy!
"@

[System.IO.File]::WriteAllText($readmeFile, $readmeContent, [System.Text.Encoding]::UTF8)

Write-Host ""
Write-Host "[2/2] Build completed successfully!" -ForegroundColor Green
Write-Host "App Folder: $targetFolder" -ForegroundColor Cyan
Write-Host "Executable: $targetFolder\GXBRIEL_VPN.exe" -ForegroundColor Green
