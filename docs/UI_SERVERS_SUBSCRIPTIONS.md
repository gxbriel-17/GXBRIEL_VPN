# GXBRIEL_VPN — Stage 16.3: Servers & Subscriptions Specification

## 1. Overview
This specification details the server management table, node diagnostics drawer, subscription sync workflows, and multi-format preview interfaces, adhering to Visual Reference `2.jpg` (high data density, tabular layout) and `4.jpg` (dark graphite styling).

## 2. Servers Screen

### A. Control & Filter Bar
- **Search Bar**: Instant filter by Node Name, Country, Protocol, or Endpoint.
- **Filter Chips**:
  - `Все` (All nodes).
  - `Избранные` (Favorite nodes).
  - `VLESS / Reality` (VLESS protocols).
  - `Shadowsocks` (SS protocols).
  - `Hysteria2 / TUIC` (QUIC / UDP protocols).
  - `Карантин / Ошибки` (Quarantined and degraded nodes).
- **Batch Health Check**: `Проверить все узлы` button with inline progress bar and counter (`Проверка 12 из 14 (85%)`).

### B. Dense Node Data Grid
Columns:
1. `★` (Favorite toggle button).
2. `Локация / Название` (Country flag/code + Remark).
3. `Протокол` (VLESS, SS, HY2, TUIC pill badge).
4. `Задержка` (RTT median in ms + Jitter).
5. `Оценка` (Score 0-100 with quality color coding).
6. `Доверие` (Confidence percentage).
7. `Статус` (Работает, На проверке, Карантин, Ошибка).
8. `Действия` (Подключить / Подробнее).

### C. Slide-Over Node Details Drawer
- Node Endpoint (`IP:Port`), Transport (`TCP`, `gRPC`, `H2`), Security (`Reality`, `TLS`).
- Probe Latency Metrics: TCP Baseline, Handshake RTT, HTTP Download RTT.
- Score Breakdown: Availability (40%), Latency (30%), Stability (20%), Age Bonus (10%).
- Quarantine Status & Probation Progress tracker.

## 3. Subscriptions Screen

### A. Subscriptions Management
- **Subscription Card List**: Displays Provider Name, Redacted URL (`https://example.com/api/...***`), Node Count, Last Sync Timestamp, and Sync Status.
- **Actions**: `Обновить все подписки`, `Добавить подписку`, `Экспорт`, `Удалить`.

### B. Add Subscription Modal & Format Preview
- **URL & Raw Input Field**: Supports HTTP(S) URLs, base64 strings, Clash YAML, and SIP002/SIP008 lists.
- **Real-Time Format Sniffer**: Automatically detects `Clash / Stash (YAML)`, `Base64 Subscription`, `Raw URI lines`, or `sing-box JSON`.
- **Pre-Import Summary**: Displays detected node count, protocol breakdown, and target core recommendation before saving.
