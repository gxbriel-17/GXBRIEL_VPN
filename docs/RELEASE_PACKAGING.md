# GXBRIEL_VPN — Release Packaging & Distribution Guide

## 1. Overview
GXBRIEL_VPN produces self-contained, high-performance Windows release packages targeting `win-x64` (and ready for `win-arm64`). Releases do **not** require Visual Studio, the .NET SDK, or a preinstalled .NET Runtime on the target machine.

## 2. Release Artifacts (Stage 15.5B)
Every release build executed via `scripts/build-release.ps1` produces the following artifacts in the `release/` directory:

| Artifact | Type | Size (Approx) | Description |
| :--- | :--- | :--- | :--- |
| `GXBRIEL_VPN-<version>-win-x64-setup.exe` | Executable | ~128 MB | Standalone GUI installer executable (self-contained WPF). Double-click install, silent `/S` support, per-user install, shortcut creation, and HKCU uninstaller registration. |
| `GXBRIEL_VPN-<version>-win-x64-portable.zip` | ZIP Archive | ~104 MB | Standalone portable bundle with self-contained runtime, pre-configured `portable.lock`, bundled cores, and routing assets. Zero registry modifications. |
| `RELEASE_MANIFEST.json` | JSON | ~12 KB | Release provenance metadata containing SHA-256 hashes for all files and top-level installer/portable artifacts, version, timestamp, channel, and bundled core versions. |

## 3. Bundled External Cores & Routing Assets

### Audited Core Versions
1. **Xray-core**
   - Version: `26.7.28` (Go 1.26.5 windows/amd64)
   - License: Mozilla Public License 2.0 (MPL-2.0)
   - Physical location: `runtime/cores/xray/versions/26.7.28/xray.exe`
   - Role: KnownGood engine for VLESS Reality, VMess, Trojan, and Shadowsocks in System Proxy mode.
2. **sing-box**
   - Version: `1.13.19` (Go 1.24.0 windows/amd64)
   - License: GNU General Public License v3.0 (GPL-3.0-or-later)
   - Physical location: `runtime/cores/sing-box/versions/1.13.19/sing-box.exe`
   - Role: KnownGood engine for Hysteria 2, TUIC, WireGuard, and TUN platform.

### Bundled Routing Datasets
- `geoip.dat` (V2Fly community ruleset)
- `geosite.dat` (V2Fly community ruleset)
- `Country.mmdb` (Loyalsoldier GeoLite2 equivalent)

## 4. Distribution Modes & Path Isolation

### A. Installed Mode (`DistributionMode.Installed`)
- **Binary Directory**: `%LocalAppData%\Programs\GXBRIEL_VPN\`
  - `GXBRIEL.VPN.App.exe` (WPF Desktop Client)
  - `GXBRIEL.VPN.Updater.exe` (Self-Update & Rollback Helper)
  - `uninstall.ps1` (Clean Uninstaller)
  - `runtime/cores/` & `runtime/resources/`
- **State & Data Directory**: `%LocalAppData%\GXBRIEL_VPN\data\`
  - `gxbriel_vpn.db` (SQLite WAL Database)
  - `gxbriel_vpn.db-wal` & `gxbriel_vpn.db-shm`
  - `KnownGoodApp/` (Fallback binaries for instant rollback)
- **Logs & Backups**: `%LocalAppData%\GXBRIEL_VPN\logs\` & `%LocalAppData%\GXBRIEL_VPN\backups\`

### B. Portable Mode (`DistributionMode.Portable`)
- **Deterministic Detection**: Strictly triggered by the existence of `portable.lock`, `.portable`, `portable.marker` in the application directory, or passing `--portable` via command line.
- Unflagged arbitrary non-development directories safely default to `Installed` mode to prevent accidental local state fragmentation.
- All user data, runtime binaries, logs, and database files remain strictly isolated inside the application directory:
  - `./data/`
  - `./runtime/`
  - `./logs/`
  - `./temp/`
- Zero registry modifications and zero `%LocalAppData%` footprints.

## 5. Safe Database Backup & Migration Rollback
- SQLite database backups utilize `VACUUM INTO` online snapshotting, guaranteeing atomic consistency under active concurrent writes without WAL page tearing.
- Pre-restore verification runs `PRAGMA integrity_check = 'ok'`.
- `SqliteConnection.ClearAllPools()` is executed before file swap operations to prevent Windows file locking errors.

## 6. Build Pipeline (`scripts/build-release.ps1`)
The automated PowerShell build script performs:
1. `dotnet publish` for `GXBRIEL.VPN.App` (self-contained win-x64, stripping `.pdb` debug symbols).
2. `dotnet publish` for `GXBRIEL.VPN.Updater` helper.
3. Bundles external network cores (Xray 26.7.28, sing-box 1.13.19) and routing resources.
4. Generates third-party licenses inventory (`licenses/THIRD_PARTY_LICENSES.md`).
5. `dotnet publish` for `GXBRIEL.VPN.Setup` (single-file self-contained GUI installer).
6. Calculates individual file SHA-256 hashes and writes `RELEASE_MANIFEST.json`.
7. Packages portable ZIP archive with `portable.lock`.
