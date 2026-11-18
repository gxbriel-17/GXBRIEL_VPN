# System Proxy Architecture & Implementation (Stage 9)

## 1. Overview
The `SystemProxyManager` and `SystemProxyModeController` manage Windows Internet Settings (`HKCU\Software\Microsoft\Windows\CurrentVersion\Internet Settings`) safely and reliably.

## 2. Key Safeguards & Guarantees

### A. Snapshot & Exact State Restoration
- Before applying the local proxy (`http://127.0.0.1:<port>`), `CaptureSnapshot()` records:
  - `ProxyEnable` (DWORD)
  - `ProxyServer` (String)
  - `ProxyOverride` (String bypass list)
  - `AutoConfigURL` (PAC script URI)
- Upon disconnect or clean shutdown, `RestoreSnapshot(snapshot)` restores the **exact** previous state (not just setting `ProxyEnable = 0`), preserving custom bypass lists, corporate PAC scripts, or pre-existing proxies.

### B. WinINet Notification
- Direct registry modifications are not immediately recognized by running applications (like Edge, Chrome, or Windows components).
- `NotifyInternetSettingsChanged()` invokes WinINet native APIs:
  - `InternetSetOption(IntPtr.Zero, INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0)`
  - `InternetSetOption(IntPtr.Zero, INTERNET_OPTION_REFRESH, IntPtr.Zero, 0)`

### C. Stale Proxy Detection & Crash Recovery
- If the application or OS crashed while proxy was active, Windows will still point to a dead localhost port, breaking user internet access.
- On startup, `IsStaleProxyDetectedAsync()`:
  - Checks if `ProxyEnable == 1` and `ProxyServer` points to `127.0.0.1` / `localhost`.
  - Verifies whether an active TCP listener exists on that port.
  - If no active core process is listening, identifies the stale proxy and restores clean state (`DisableSystemProxy()`).

### D. Make-Before-Break Port Switching
- During failover or reconnection, the system proxy is updated atomically to the newly verified local inbound port only *after* the new core process is verified healthy, preventing any "dead port" window.
