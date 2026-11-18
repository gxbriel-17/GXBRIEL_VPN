# GXBRIEL_VPN — Stage 16.2: Home Screen Specification

## 1. Overview & Visual Architecture
The **Home** screen serves as the primary operational surface of GXBRIEL_VPN, synthesized directly from Visual Reference `1.jpg` (dashboard composition) and `4.jpg` (dark graphite typography and geometry), with ambient neon purple illumination inspired by `3.jpg`.

## 2. Component Structure

### A. Top Title Bar & Quick Status Indicator
- **Brand Identity**: Violet `GX` icon badge with application name and `PRO` status badge.
- **Center Capsule**: Dynamic status capsule (`● Подключено · Smart Russia` / `○ Отключено · Smart Russia`) with real-time connection state indicator.
- **Activity Indicator**: Compact indeterminate smooth progress bar active during transitions and updates.
- **Window Controls**: Custom-styled Minimize, Maximize/Restore, and Close buttons conforming to Windows DPI guidelines.

### B. Hero Connection Zone
- **Interactive Action Surface**: Large central connection status card featuring:
  - Connection mode toggle: `Умный режим (Россия)` / `Весь трафик (VPN)` / `Только приложения`.
  - State typography: High-contrast `Подключено` (Connected) / `Отключено` (Disconnected).
  - One-click primary action button: `ПОДКЛЮЧИТЬ` / `ОТКЛЮЧИТЬ`.
  - Node summary line: `AUTO (Netherlands #01 - Fast)` with server selection trigger.

### C. Live Telemetry & Connection Metrics
- **Real-Time Counters**:
  - `Длительность` (Session uptime): `HH:mm:ss`.
  - `Задержка` (RTT Latency): `42 ms`.
  - `Скорость отгрузки` (Upstream speed): `3.4 MB/s`.
  - `Скорость загрузки` (Downstream speed): `14.8 MB/s`.

### D. Collapsible Connection Diagnostic Drawer
- **Protocol Details**: `VLESS Reality / Vision / TLS`.
- **Active Core Engine**: `Xray Core 26.7.28`.
- **Quality Score**: `99 / 100 (Превосходно)`.
- **Confidence Rating**: `99% (Высокая)`.
- **Local Proxy Endpoint**: `127.0.0.1:10808 (SOCKS5 / HTTP)`.

## 3. Keyboard Navigation & Interaction States
- `Tab` / `Shift+Tab` cycles sequentially between Mode chips, Big Connect Button, Node Selector, and Metrics Drawer.
- `Space` / `Enter` toggles connection state immediately.
- Hover and focus states utilize explicit `0.7s` smooth border transitions with neon purple accent accents (`#8B5CF6`).
