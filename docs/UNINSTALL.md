# GXBRIEL_VPN — Clean Uninstallation Specification

## 1. Overview
GXBRIEL_VPN provides a deterministic, safe uninstaller script (`uninstall.ps1`) registered under `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\GXBRIEL_VPN`.

## 2. Uninstallation Steps
1. **Process Teardown**:
   - Locates and terminates any running `GXBRIEL.VPN.App`, `GXBRIEL.VPN.Updater`, `xray`, or `sing-box` processes owned by the user.
2. **System Proxy Cleanup**:
   - Reverts Windows Internet Settings (`Software\Microsoft\Windows\CurrentVersion\Internet Settings`):
     - `ProxyEnable` set to `0`.
     - `ProxyServer` cleared.
   - Dispatches `InternetSetOption` notifications via WinINet to disarm stale proxies immediately.
3. **Shortcut Removal**:
   - Removes Start Menu shortcut: `%AppData%\Microsoft\Windows\Start Menu\Programs\GXBRIEL_VPN.lnk`.
   - Removes Desktop shortcut if present.
4. **Registry Cleanup**:
   - Deletes `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\GXBRIEL_VPN`.
5. **File System Cleanup**:
   - Deletes application binaries from `%LocalAppData%\Programs\GXBRIEL_VPN`.
   - **User Data Policy**: By default, preserves user configuration and subscription database in `%LocalAppData%\GXBRIEL_VPN` unless `-RemoveUserData` is explicitly passed.

## 3. Unattended Uninstallation
```powershell
powershell -ExecutionPolicy Bypass -File "%LocalAppData%\Programs\GXBRIEL_VPN\uninstall.ps1" -Silent -RemoveUserData $false
```
