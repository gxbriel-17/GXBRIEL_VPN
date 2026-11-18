# GXBRIEL_VPN — Stage 16.5: Cores & Settings Specification

## 1. Overview
The **Cores** and **Settings** views manage low-level network engine binaries, application update pipelines, release channels, Windows integration, and system proxy / WinINet lifecycle.

## 2. Cores Screen

### A. Core Package List
- **Xray Core**:
  - Version: `26.7.28` (Stable, Installed).
  - Protocols: `VLESS`, `VMess`, `Shadowsocks`, `Trojan`, `Reality`, `gRPC`, `WebSocket`.
  - Verification: Smoke test passed, Known-good binary locked.
- **sing-box Core**:
  - Version: `1.13.19` (Stable, Installed).
  - Protocols: `Hysteria2`, `TUIC`, `Shadowsocks`, `VLESS`, `WireGuard`.
  - Verification: Smoke test passed, Known-good binary locked.

### B. Core Operations
- `Проверить обновления ядер`: Polls GitHub release APIs for candidate assets.
- `Восстановить / Откат (Rollback)`: Reverts core binaries to the last known-good verified version.
- `Закрепить версию (Pin)`: Prevents automatic updates for critical production nodes.

## 3. Settings Screen

### A. Application Updates
- **Current Version**: `0.16.0` (Production Release).
- **Release Channel**: `Stable` / `Beta` / `Dev`.
- **Status**: Live check button with instant manifest verification and rollback safety info.

### B. Windows Integration
- `Автозапуск с Windows`: Registers startup shortcut / registry run entry.
- `Запуск в свернутом виде`: Minimizes application window to tray on system boot.
- `Сворачивать в системный трей при закрытии`: Closes window to background tray icon rather than terminating proxy.
- `Уведомления Windows`: Shows native toast notifications on failover or connection state changes.

### C. System Proxy & Network Configuration
- **Connection Mode**: `Системный прокси (WinINet / Без прав администратора)`.
- **Port Allocation**: SOCKS5 `127.0.0.1:10808`, HTTP `127.0.0.1:10809`.
- **Emergency Proxy Reset**: One-click cleanup of Windows Internet Options proxy registry keys.
