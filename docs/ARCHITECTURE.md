# GXBRIEL_VPN — Comprehensive System Architecture

## 1. Architectural Blueprint

GXBRIEL_VPN is a Windows-first VPN/Proxy Automation Client and Multi-Core Orchestrator built using **.NET (C#), WPF, MVVM, and SQLite**.

```
                           ┌────────────────────────────────────────┐
                           │          GXBRIEL.VPN.App (WPF)         │
                           │  - MVVM Views & ViewModels             │
                           │  - TrayIcon & Silent Windows Startup   │
                           │  - Reactive Dashboard & Telemetry      │
                           └───────────────────┬────────────────────┘
                                               │
                                               ▼
                           ┌────────────────────────────────────────┐
                           │        GXBRIEL.VPN.Application         │
                           │  - ConnectionCoordinator (State Mach.) │
                           │  - AutomationEngine (AUTO Mode)        │
                           │  - SubscriptionManager (Atomic Sync)   │
                           │  - NodeHealthEngine (7-Tier Probes)    │
                           │  - NodeScoringEngine (Stability Model) │
                           │  - CoreSelectionEngine (Cap. Match)    │
                           │  - CorePackageManager (Download/Stag.) │
                           └─────────┬────────────────────┬─────────┘
                                     │                    │
                ┌────────────────────┘                    └───────────────────┐
                ▼                                                             ▼
┌───────────────────────────────────────┐                     ┌───────────────────────────────────────┐
│          GXBRIEL.VPN.Domain           │                     │       GXBRIEL.VPN.CoreAdapters        │
│ - Normalized ProxyNode Model          │                     │ - ICoreAdapter Abstraction            │
│ - Subscription & Health Entities      │                     │ - XrayCoreAdapter                     │
│ - CoreDefinition & Capabilities Flags │                     │ - SingBoxCoreAdapter                  │
│ - Value Objects & Deterministic Hash  │                     │ - MihomoCoreAdapter (extensible)      │
│ - URI Parsers (VLESS, VMess, etc.)    │                     │ - CoreProcessManager (Win32 Jobs)     │
└───────────────────────────────────────┘                     └───────────────────────────────────────┘
                ▲                                                             ▲
                │                                                             │
┌───────────────┴───────────────────────┐                     ┌───────────────┴───────────────────────┐
│     GXBRIEL.VPN.Infrastructure        │                     │         GXBRIEL.VPN.Windows           │
│ - SQLite Database (WAL Mode)          │                     │ - WinINet System Proxy Manager        │
│ - Repository Layer                    │                     │ - Windows Startup & Task Scheduler    │
│ - Safe Secret Storage (DPAPI)         │                     │ - Network Availability Monitor        │
│ - HTTP Client Factory with Caching    │                     │ - Win32 Job Object Bindings           │
└───────────────────────────────────────┘                     └───────────────────────────────────────┘
```

---

## 2. Core Subsystems

### 2.1 Capability-Driven Core Architecture
- **No hardcoded core switches**: Application logic queries `ICoreRegistry` using capabilities (e.g. `Supports(Protocol.Vless, Transport.Grpc, Security.Reality)`).
- **Core Adapters**:
  - `XrayCoreAdapter`: Primary for System Proxy mode, VLESS/Reality, VMess, Trojan.
  - `SingBoxCoreAdapter`: Primary for TUN mode, modern rule-sets, Hysteria2, TUIC.
  - `MihomoCoreAdapter`: Future multi-protocol and Clash rule-set support.
- **Atomic Config Pipeline**:
  1. Generate target JSON config to temporary path (`runtime/configs/config.tmp.json`).
  2. Validate using core CLI check (`xray.exe -test -c ...` / `sing-box.exe check -c ...`).
  3. Swap atomically to active path.
  4. Start/Restart core process attached to Windows Job Object.

### 2.2 Connection Coordinator & State Machine
Central source of truth for connection state transitions:
`Disconnected` -> `Starting` -> `Connecting` -> `Connected` -> `Degraded` -> `FailingOver` -> `Stopping` -> `Error` -> `WaitingForNetwork`

Thread-safe asynchronous state transitions prevent race conditions between automatic failover, manual user actions, and network change events.

### 2.3 Tiered Node Health & Scoring Engine
- **Baseline Principle**: If local internet is down or captive portal is present, nodes are marked `Unknown`, never penalized as `Dead`.
- **7-Tier Probing**:
  1. Syntax validation
  2. Endpoint DNS resolution
  3. TCP connect handshake
  4. Core protocol handshake
  5. Real end-to-end HTTP/HTTPS connectivity check
  6. Stability sampling (Jitter & Success streak)
  7. Throughput test (on-demand)
- **Scoring Formula (0–100)**:
  - Availability (35%) + Latency (30%) + Jitter (15%) + Failure Rate (10%) + Freshness (5%) + Affinity (5%).
  - Anti-flapping hysteresis: Switch only if candidate >= 20% better with >= 15ms absolute improvement, plus minimum 3-minute hold-down time.

### 2.4 Autonomous Windows Integration
- **Desired State Recovery**: Persists user intent (`DesiredVpnState: ON/OFF`, `Mode: SystemProxy/TUN`, `AutoMode: ON`).
- **Silent Windows Startup**: Starts minimized to system tray, awaits network connectivity (with backoff debounce), and restores desired state without opening windows.
- **Crash Recovery & Stale State Cleanup**: Detects orphaned proxy configurations or rogue core processes on application launch and automatically repairs system state.

### 2.5 Subscription Manager & Multi-Format Ingestion Engine (Stage 3, 4 & 15)
- **Multi-Format Document Ingestion**:
  - Automatically identifies and normalizes V2Ray URI lists (Plain and Base64), Clash / Mihomo standard and provider YAML (`proxies` / `payload`), and sing-box JSON (`outbounds` with automatic system outbound filtering).
  - Protocol support includes VLESS (Reality/TLS), VMess, Trojan, Shadowsocks, Hysteria 2 (Salamander obfs, port hopping, bandwidth limits), and TUIC (v5 with UUID/password, BBR, native UDP relay).
- **Atomic Ingestion Pipeline**:
  `Fetch Remote` → `Validate HTTP Result` → `Format Detection (V2Ray / Clash / sing-box)` → `In-Memory Staging Parse` → `Normalize & Fingerprint V3` → `In-Memory Deduplication` → `Sanity Policy Check` → `SQLite WAL Transaction` → `Multi-Source Upsert / Delta Pruning` → `Commit / Rollback on Fault`.
- **Cross-Format Equivalence (Fingerprint V3)**: The same server imported via URI, Clash YAML, or sing-box JSON produces the identical SHA-256 fingerprint, guaranteeing deduplication across heterogeneous subscription sources.
- **Zero-Loss Guarantee**: If remote provider returns 404, 5xx, timeouts, DNS/TLS errors, corrupt payload, or an accidental empty response, the previous known-good server dataset is 100% preserved.
- **Multi-Source Ownership**: Nodes appearing in multiple subscriptions share a single canonical `ProxyNode` entity mapped via `SubscriptionNodeSource`. Removing a subscription removes only the ownership link, keeping shared nodes intact.
- **Active Node Safeguard**: If the currently active connected node disappears from upstream subscriptions, it transitions to `IsLegacyActive` and remains usable until seamless failover migrates the connection.
- **Single-Flight Coordination**: Per-subscription asynchronous lock prevents race conditions between startup refresh, background timer intervals, and manual "Update Now" clicks.

### 2.6 Release Packaging, Distribution Modes & App Self-Updater (Stage 15.5)
- **Zero-Dependency Release Distribution**: Self-contained `win-x64` builds packaged with bundled proxy cores (`xray.exe`, `sing-box.exe`), GeoIP/GeoSite databases, license manifests, and checksums.
- **Distribution Modes**:
  - `DistributionMode.Installed`: Target `%LocalAppData%\Programs\GXBRIEL_VPN` with state in `%LocalAppData%\GXBRIEL_VPN\data`.
  - `DistributionMode.Portable`: Triggered by `portable.lock` file or portable directory name; strictly confines all database, runtime, and logs inside `./data`, `./runtime`, and `./logs`.
- **Application Self-Updater vs CorePackageManager**:
  - `ICorePackageManager` independently manages proxy binaries inside `runtime/cores/`.
  - `IApplicationUpdateService` coordinates desktop client releases (`GXBRIEL.VPN.App.exe`), executing pre-update SQLite WAL checkpoints, SHA-256 validation, Zip-Slip path traversal defense, and KnownGood recovery.
- **Single Instance & Named Pipe IPC**:
  - Primary process holds global Mutex `Local\GXBRIEL_VPN_{hash}` and listens on Named Pipe `GXBRIEL_VPN_IPC_{hash}`.
  - Secondary process invocations forward commands (`ShowWindow`, `Connect`) to the running primary instance and terminate immediately.


