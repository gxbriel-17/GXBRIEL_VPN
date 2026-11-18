# GXBRIEL_VPN — Stage 16.4: Routing & Automation Specification

## 1. Overview
The Routing and Automation interfaces provide full control over domain/IP traffic steering rules, DNS resolution profiles, automated failover triggers, background health scheduling, and database housekeeping.

## 2. Routing Screen

### A. Preset Selection
- **Smart Russia (Умный режим)**: Bypasses RU domains/IPs (`.ru`, Gosuslugi, Russian banks, Kinopoisk, Yandex) directly; routes blocked resources, social media, AI tools, and foreign services through proxy.
- **Global Proxy (Весь трафик)**: Routes 100% of outbound connections through the active proxy node.
- **Bypass LAN & China**: Standard global bypass for local networks and CN resources.
- **Custom Rules**: Allows user-defined direct/proxy domain lists and CIDR blocks.

### B. Route Explain Tool
- **Domain Query Input**: e.g., `kinopoisk.ru` or `instagram.com`.
- **Match Result Banner**:
  - `НАПРЯМУЮ (БЕЗ VPN)`: Green status badge with matching rule detail (`GeoSite: direct-ru -> DIRECT`).
  - `ЧЕРЕЗ VPN (ПРОКСИ)`: Purple accent badge with matching category detail (`GeoSite: category-media -> PROXY`).

### C. DNS Configuration
- **Direct DNS**: Local DNS servers for direct Russian and local traffic (`77.88.8.8`, `1.1.1.1`, `8.8.8.8`).
- **Proxy DNS**: Remote DNS-over-HTTPS (DoH) resolver routed securely through the proxy (`https://1.1.1.1/dns-query`).

## 3. Automation Screen

### A. Automation Presets
- **Conservative (Консервативный)**: Slower failover threshold (3 consecutive failures), 15-minute background check, strict quarantine.
- **Balanced (Баланс — Рекомендуется)**: 2 consecutive failures failover, 5-minute health check, probation recovery.
- **Aggressive (Агрессивный)**: Immediate failover on first failure, 1-minute background probe, rapid reconnect.

### B. Operational Policy Toggles
- `Автовыбор лучшего сервера (AUTO Selection)`: Automatically connects to the highest-scoring candidate.
- `Автоматический Failover`: Seamless background switch if the active node degrades or disconnects.
- `Фоновая проверка качества узлов`: Proactive periodic probing of candidate servers.
- `Автообновление подписок`: Syncs remote subscriptions every 24 hours or on app launch.
- `Исключать мертвые серверы из автовыбора`: Prevents routing attempts through quarantined nodes.

### C. Database Housekeeping
- **Storage Metrics**: Total sample count, database size (`vpn.db`), and backup archive list.
- **Pruning Trigger**: One-click cleanup of expired health probes older than configured retention period (default 7 days).
