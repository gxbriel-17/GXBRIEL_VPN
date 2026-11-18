<#
.SYNOPSIS
    GXBRIEL_VPN Windows Uninstaller Script
.DESCRIPTION
    Stops all active GX processes and cores, disarms System Proxy, removes shortcuts
    and Add/Remove Programs entry, and deletes application files.
#>

param(
    [alias("PurgeAll")][switch]$RemoveAllData = $false,
    [switch]$KeepData = $false,
    [switch]$Silent = $false
)

$appName = "GXBRIEL_VPN"
$localAppData = if ($env:LOCALAPPDATA) { $env:LOCALAPPDATA } else { [Environment]::GetFolderPath('LocalApplicationData') }
$appData = if ($env:APPDATA) { $env:APPDATA } else { [Environment]::GetFolderPath('ApplicationData') }
$desktop = if ($env:USERPROFILE) { Join-Path $env:USERPROFILE "Desktop" } else { [Environment]::GetFolderPath('Desktop') }

$installDir = Join-Path $localAppData "Programs\$appName"
$userDataDir = Join-Path $localAppData "$appName"

if (-not $Silent) {
    Write-Host "========================================================" -ForegroundColor Cyan
    Write-Host " Uninstalling GXBRIEL_VPN " -ForegroundColor Cyan
    Write-Host "========================================================" -ForegroundColor Cyan
}

# 1. Stop running processes
Get-Process -Name "GXBRIEL.VPN.App", "GXBRIEL.VPN.Updater", "xray", "sing-box", "mihomo" -ErrorAction SilentlyContinue | ForEach-Object {
    if (-not $Silent) { Write-Host "Stopping process: $($_.ProcessName)..." -ForegroundColor Yellow }
    Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
}

# 2. Clean System Proxy registry entries (ensure no 127.0.0.1 dead proxy is left)
try {
    $internetSettingsKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings"
    Set-ItemProperty -Path $internetSettingsKey -Name "ProxyEnable" -Value 0 -Force -ErrorAction SilentlyContinue
} catch { }

# 3. Remove Start Menu and Desktop Shortcuts
$shortcutPaths = @(
    (Join-Path $appData "Microsoft\Windows\Start Menu\Programs\GXBRIEL_VPN.lnk"),
    (Join-Path $desktop "GXBRIEL_VPN.lnk")
)

foreach ($sc in $shortcutPaths) {
    if (Test-Path $sc) {
        Remove-Item $sc -Force -ErrorAction SilentlyContinue
    }
}

# 4. Remove Add/Remove Programs Registry Key
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$appName"
if (Test-Path $uninstallKey) {
    Remove-Item $uninstallKey -Recurse -Force -ErrorAction SilentlyContinue
}

# 5. Remove Startup Registry Key if registered
$startupKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
Remove-ItemProperty -Path $startupKey -Name "GXBRIEL_VPN" -Force -ErrorAction SilentlyContinue

# 6. Delete Application Files
if (Test-Path $installDir) {
    if (-not $Silent) { Write-Host "Removing application files from $installDir..." -ForegroundColor Yellow }
    Get-ChildItem -Path $installDir -Exclude "uninstall.ps1" | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    # Schedule self-deletion of directory after script finishes
    Start-Process -FilePath "cmd.exe" -ArgumentList "/c timeout /t 1 /nobreak >nul & rmdir /s /q `"$installDir`"" -WindowStyle Hidden
}

# 7. Optionally delete user data
if ($RemoveAllData -and -not $KeepData) {
    if (Test-Path $userDataDir) {
        if (-not $Silent) { Write-Host "Removing all user data from $userDataDir..." -ForegroundColor Yellow }
        Remove-Item $userDataDir -Recurse -Force -ErrorAction SilentlyContinue
    }
} else {
    if (-not $Silent) { Write-Host "User data preserved at $userDataDir" -ForegroundColor Green }
}

if (-not $Silent) {
    Write-Host "========================================================" -ForegroundColor Green
    Write-Host " GXBRIEL_VPN UNINSTALLED CLEANLY!" -ForegroundColor Green
    Write-Host "========================================================" -ForegroundColor Green
}
