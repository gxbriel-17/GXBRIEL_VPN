# GXBRIEL_VPN — Strategy & Provenance

## 1. Purpose

This document explicitly details the provenance of ideas, architectural principles, algorithms, and separation between reference analysis and clean-room original implementation in **GXBRIEL_VPN**.

---

## 2. Provenance Matrix

| Subsystem / Feature | Reference Source Analyzed | Analyzed Concept | GXBRIEL_VPN Original Implementation Strategy |
|---|---|---|---|
| **Core Process Management** | `v2rayN` / `WindowsJobService.cs` | Using Win32 Job Objects (`0x2000` Kill-on-Close) to prevent orphaned processes. | Custom idiomatic .NET implementation using safe P/Invoke wrappers (`Kernel32` SafeJobHandle), asynchronous stream readers, graceful `SIGINT`/`SIGTERM` simulation before timeout kill, and temporary config file validation. |
| **System Proxy Configuration** | `v2rayN` / `ProxySettingWindows.cs` | Calling WinINet `InternetSetOption` (`INTERNET_PER_CONN_OPTION_LIST`) + Registry fallback for LAN and RAS entries. | Dedicated `IWindowsSystemProxyService` with snapshotting of existing user proxy state before activation, crash-recovery self-healing on boot, and thread-safe activation/deactivation. |
| **URI Parsing & Normalization** | `v2rayN` / `VLESSFmt.cs`, `BaseFmt.cs` | Standard URL formats (`vless://uuid@host:port?query#remark`) and query parameters (`pbk`, `sid`, `fp`, `security`, `type`, `headerType`, `path`, `host`, `alpn`). | Strongly-typed `VlessUriParser`, `VmessUriParser`, `TrojanUriParser`, `ShadowsocksUriParser` with zero-allocation span parsing, strict validation, deterministic `NodeFingerprint` hashing, and secret redaction (`ToString(redacted: true)`). |
| **Multi-Core Abstraction** | Custom Design (v2rayN used ad-hoc switch/cases) | v2rayN hardcoded core types throughout UI and handlers. | **Capability-Driven Multi-Core Platform**: `CoreRegistry`, `ICoreAdapter`, `CoreDefinition`, `CoreCapabilities`, `ProtocolCoreCompatibilityService`, and `CoreSelectionEngine`. Complete decoupling of GUI from core JSON schemas. |
| **Core Packaging & Updating** | `v2rayN` / `UpdateService.cs`, `CoreInfoManager.cs` | GitHub releases API querying, asset matching for windows-64. | **Autonomous Core Package Manager**: Staged downloads, ZipSlip protection, hash/binary integrity verification, candidate smoke tests before promotion, rollback to `KnownGoodVersion`, and pinned version support. |
| **Automation & Self-Healing** | Original GXBRIEL Architecture | v2rayN lacks fully automated continuous failover and health testing. | **Autonomous Connection Coordinator**: 7-layer tiered health engine, baseline connectivity checks to prevent false mass-failures, non-intrusive background bounded probe workers, hysteresis anti-flapping scoring, and automatic failover. |
| **Subscription Ingestion & Atomic Sync** | `v2rayN` / `SubHandler.cs` | In v2rayN, subscriptions were fetched and directly modified in collections without full ACID rollback or multi-source ownership. | **Atomic Transaction Sync & Sanity Policy**: Fetch -> Validate -> In-memory staging -> Fingerprint V2 deduplication -> Sanity policy (drop protection) -> SQLite WAL Transaction. Rollback on fault guarantees 100% preservation of previous known-good server dataset. |
| **Multi-Source Node Ownership** | Original GXBRIEL Architecture | v2rayN duplicated servers when imported from multiple subscriptions. | Many-to-many relationship (`SubscriptionNodeSource`). A physical node existing in 3 subscriptions is stored once; removing 1 subscription keeps the node referenced by the other 2. |
| **Active Node Protection** | Original GXBRIEL Architecture | v2rayN dropped active connection if server vanished from refreshed subscription. | `IsLegacyActive` state preserves the active node in database and keeps traffic running until autonomous failover smoothly switches to a verified candidate. |
| **Windows Startup & Desired State** | Original GXBRIEL Architecture | v2rayN just writes registry `Run` key. | State-machine driven `DesiredVpnState` engine: Silent boot into tray, debounce for network availability (up to 60s), auto-reconnect if VPN was active before reboot, state restore, and crash-recovery audit. |

---

## 3. Clean-Room Implementation Commitment

1. **No Code Copying**: No source code from GPL or proprietary references is pasted or copied into GXBRIEL_VPN.
2. **Independent Data & Domain Model**: All entities (`ProxyNode`, `Subscription`, `NodeHealth`, `NodeScore`, `CoreDefinition`) are designed specifically for GXBRIEL's automated lifecycle.
3. **Enterprise .NET 9+ Standards**: Modern C# features (file-scoped namespaces, records, primary constructors, async/await streams, dependency injection, Microsoft.Extensions.Logging, SQLite with WAL mode).
