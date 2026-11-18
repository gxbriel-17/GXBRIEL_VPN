# Windows Startup & Desired State Engine (Stage 10)

## 1. Overview
Stage 10 ensures GXBRIEL_VPN integrates cleanly with Windows auto-start and maintains resilient desired state across reboots, network transitions, and app restarts.

## 2. Components

### A. Windows Startup (`WindowsStartupManager`)
- Manages registry key `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.
- When enabled, adds `"\"<AppExecutablePath>\" --silent"`.
- When disabled, removes the registry entry cleanly.

### B. Desired State Persistence (`SqliteDesiredStateRepository`)
- Persists desired runtime state to SQLite table `DesiredState`:
  - `DesiredVpnState`: `Connected` / `Disconnected`
  - `DesiredConnectionMode`: `SystemProxy` / `Tun` / `None`
  - `AutoEnabled`: Boolean flag for AUTO selection mode
  - `LastKnownWorkingNodeId`: ID of the node that succeeded last
  - `LastKnownWorkingCoreId`: Core adapter ID that succeeded last
  - `SelectedSubscriptionId`: Active subscription context

### C. App Lifecycle Orchestration (`AppLifecycleCoordinator`)
On application launch:
1. **Stale Proxy Detection**: Checks if Windows Internet Settings point to a defunct localhost port. Restores clean proxy state if stale.
2. **Network Readiness**: If system is offline, waits for network availability (with configurable timeout) before attempting VPN connection.
3. **Desired State Restoration**: If `DesiredVpnState == Connected`, automatically triggers `ConnectionCoordinator` to restore connection using `LastKnownWorkingNodeId` or `AUTO` selector.
4. **Clean Exit**: Intercepts `ProcessExit` and `Console.CancelKeyPress` to clean up system proxies, TUN adapters, and child core processes.
