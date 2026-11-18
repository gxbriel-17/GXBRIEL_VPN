<#
.SYNOPSIS
    GXBRIEL_VPN Windows Per-User Installer Script
.DESCRIPTION
    Installs GXBRIEL_VPN to %LocalAppData%\Programs\GXBRIEL_VPN without requiring admin privileges.
    Creates Start Menu shortcut and registers Windows Add/Remove Programs uninstall entry.
#>

param(
    [string]$SourcePath = "",
    [string]$Version = "0.18.0-beta.1",
    [switch]$Silent = $false,
    [switch]$LaunchAfterInstall = $false
)

$ErrorActionPreference = "Stop"

$version = $Version
$appName = "GXBRIEL_VPN"
$localAppData = if ($env:LOCALAPPDATA) { $env:LOCALAPPDATA } else { [Environment]::GetFolderPath('LocalApplicationData') }
$installDir = Join-Path $localAppData "Programs\$appName"
$userDataDir = Join-Path $localAppData "$appName"

if (-not $SourcePath) {
    $SourcePath = Split-Path -Parent $MyInvocation.MyCommand.Path
    if (-not (Test-Path (Join-Path $SourcePath "GXBRIEL_VPN.exe")) -and -not (Test-Path (Join-Path $SourcePath "GXBRIEL.VPN.App.exe"))) {
        # Check parent folder or release folder
        $parent = Split-Path -Parent $SourcePath
        if (Test-Path (Join-Path $parent "GXBRIEL_VPN\GXBRIEL_VPN.exe")) {
            $SourcePath = Join-Path $parent "GXBRIEL_VPN"
        } elseif (Test-Path (Join-Path $parent "release\GXBRIEL_VPN\GXBRIEL_VPN.exe")) {
            $SourcePath = Join-Path $parent "release\GXBRIEL_VPN"
        }
    }
}

if (-not $Silent) {
    Write-Host "========================================================" -ForegroundColor Cyan
    Write-Host " Installing GXBRIEL_VPN $version (Per-User) " -ForegroundColor Cyan
    Write-Host " Target Directory: $installDir " -ForegroundColor Cyan
    Write-Host "========================================================" -ForegroundColor Cyan
}

# 1. Stop running GX instances before upgrade
Get-Process -Name "GXBRIEL_VPN", "GXBRIEL.VPN.App", "xray", "sing-box" -ErrorAction SilentlyContinue | ForEach-Object {
    if (-not $Silent) { Write-Host "Stopping running process: $($_.ProcessName)..." -ForegroundColor Yellow }
    Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
}

# 2. Create directories
New-Item -ItemType Directory -Path $installDir -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $userDataDir "data") -Force | Out-Null

# 3. Copy application binaries (excluding user data)
if (-not $Silent) { Write-Host "Copying application binaries..." -ForegroundColor Yellow }
$skipDirs = @("data", "logs", "temp", "backups")
$sourceFull = (Resolve-Path $SourcePath).Path.TrimEnd('\', '/')
Get-ChildItem -Path $sourceFull -Recurse | ForEach-Object {
    $rel = $_.FullName.Substring($sourceFull.Length).TrimStart('\', '/')
    $firstSeg = $rel.Split([System.IO.Path]::DirectorySeparatorChar, [System.IO.Path]::AltDirectorySeparatorChar)[0]
    if ($skipDirs -contains $firstSeg) { return }

    $target = Join-Path $installDir $rel
    if ($_.PSIsContainer) {
        New-Item -ItemType Directory -Path $target -Force | Out-Null
    } else {
        Copy-Item $_.FullName $target -Force
    }
}

# Write installed marker
Set-Content -Path (Join-Path $installDir "installed.marker") -Value "installed=1`nversion=$version" -Encoding UTF8

# Copy uninstaller script to install dir
$uninstallScriptSource = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) "uninstall.ps1"
if (Test-Path $uninstallScriptSource) {
    Copy-Item $uninstallScriptSource (Join-Path $installDir "uninstall.ps1") -Force
}

# 4. Create Start Menu Shortcut
$mainExe = Join-Path $installDir "GXBRIEL_VPN.exe"
if (-not (Test-Path $mainExe)) {
    $mainExe = Join-Path $installDir "GXBRIEL.VPN.App.exe"
}
$startMenuPrograms = [Environment]::GetFolderPath('Programs')
$shortcutPath = Join-Path $startMenuPrograms "GXBRIEL_VPN.lnk"
$wshShell = New-Object -ComObject WScript.Shell
$shortcut = $wshShell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $mainExe
$shortcut.WorkingDirectory = $installDir
$shortcut.Description = "GXBRIEL_VPN Client"
$shortcut.Save()

# 5. Register in Windows Add/Remove Programs (HKCU)
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$appName"
New-Item -Path $uninstallKey -Force | Out-Null
Set-ItemProperty -Path $uninstallKey -Name "DisplayName" -Value "GXBRIEL_VPN" -Force
Set-ItemProperty -Path $uninstallKey -Name "DisplayVersion" -Value $version -Force
Set-ItemProperty -Path $uninstallKey -Name "Publisher" -Value "GXBRIEL" -Force
Set-ItemProperty -Path $uninstallKey -Name "InstallLocation" -Value $installDir -Force
Set-ItemProperty -Path $uninstallKey -Name "UninstallString" -Value "powershell.exe -ExecutionPolicy Bypass -File `"$installDir\uninstall.ps1`"" -Force
Set-ItemProperty -Path $uninstallKey -Name "NoModify" -Value 1 -Type DWord -Force
Set-ItemProperty -Path $uninstallKey -Name "NoRepair" -Value 1 -Type DWord -Force

if (-not $Silent) {
    Write-Host "========================================================" -ForegroundColor Green
    Write-Host " GXBRIEL_VPN $version INSTALLED SUCCESSFULLY!" -ForegroundColor Green
    Write-Host "========================================================" -ForegroundColor Green
}

if ($LaunchAfterInstall) {
    Start-Process $mainExe
}
