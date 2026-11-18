# GXBRIEL_VPN — Windows Installer & Setup Guide

## 1. Overview
GXBRIEL_VPN features both a standalone GUI installer executable (`GXBRIEL_VPN-<version>-win-x64-setup.exe`) and maintainable PowerShell installer scripts (`scripts/installer/setup.ps1` and `scripts/installer/uninstall.ps1`).

No elevated Administrator privileges or preinstalled .NET Runtimes are required for installation.

## 2. Installer Technology & Characteristics
- **Technology**: Self-contained WPF application (`GXBRIEL.VPN.Setup`) built with .NET 9 single-file publishing.
- **Double-Click Experience**: Native GUI with progress bar, status feedback, automatic termination of running instances, file payload extraction, desktop/Start menu shortcut creation, HKCU uninstaller registration, and post-install launch option.
- **Silent Mode Support**: Supports `/S`, `-Silent`, and `--silent` flags for headless scripted deployments.
- **Install Directory**: `%LocalAppData%\Programs\GXBRIEL_VPN\`
- **Data & Configuration**: `%LocalAppData%\GXBRIEL_VPN\data\`
- **Runtime Assets**: `%LocalAppData%\GXBRIEL_VPN\runtime\`

## 3. Installation Lifecycle
1. **Process Discovery & Graceful Termination**: Identifies any running `GXBRIEL.VPN.App.exe` or `GXBRIEL.VPN.Updater.exe` processes and requests shutdown (with timeout force-kill).
2. **File Deployment**: Deploys application binaries, bundled network cores (`xray.exe`, `sing-box.exe`), and routing resources (`geoip.dat`, `geosite.dat`, `Country.mmdb`).
3. **Shortcuts Creation**:
   - Start Menu: `%AppData%\Microsoft\Windows\Start Menu\Programs\GXBRIEL_VPN.lnk`
   - Desktop: `%UserProfile%\Desktop\GXBRIEL_VPN.lnk` (optional / default enabled)
4. **Registry Registration (`HKCU`)**:
   - Registers uninstaller under `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\GXBRIEL_VPN`.
   - Keys: `DisplayName`, `DisplayVersion`, `Publisher`, `UninstallString`, `InstallLocation`, `DisplayIcon`.
5. **State Initialization**: Bootstraps data directories while preserving any existing `gxbriel_vpn.db` database and configuration files across upgrades.

## 4. Uninstallation Safety & WinINet Disarm
The uninstaller (`uninstall.ps1` or Add/Remove Programs):
- Checks and restores Windows System Proxy registry settings if WinINet was armed.
- Supports `--keep-data` (default) to preserve subscriptions, favorites, and history across reinstalls, or `--purge-all` for complete removal of `%LocalAppData%\GXBRIEL_VPN`.
- Cleans Start Menu and Desktop shortcuts.
- Cleans `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` and `Uninstall` keys.
