# GXBRIEL_VPN — v2rayN Core System Audit & Analysis

## 1. Executive Summary

As required by the Technical Specification, a dedicated analysis of `v2rayN-master`'s core system architecture was conducted. The goal was to understand how v2rayN coordinates multiple proxy cores, discovers binaries, handles configurations, and manages updates, in order to design a superior, decoupled, and secure multi-core system in **GXBRIEL_VPN**.

---

## 2. v2rayN Core Management Architecture Analysis

### 2.1 `CoreInfoManager` & Core Definitions
- **Mechanism**: A static singleton (`CoreInfoManager.Instance`) initializes a hardcoded `List<CoreInfo>`.
- **Strengths**: Contains launch arguments, version checking parameters, URL templates, and environment variable bindings (`XRAY_LOCATION_ASSET`, `V2RAY_LOCATION_ASSET`).
- **Weaknesses in v2rayN**:
  - Tightly couples UI switches with enum values (`ECoreType`).
  - Lacks capability-based queries (e.g. asking "does this core support VLESS with Reality and gRPC on Windows?").
  - Lacks staging and rollback metadata (e.g. `CandidateVersion`, `KnownGoodVersion`).
- **GXBRIEL_VPN Enhancement**:
  - `CoreRegistry` with declarative `CoreDefinition` models.
  - Bitmask/Flags-based `CoreCapabilities`.
  - Protocol compatibility matrix queried dynamically by `CoreSelectionEngine`.

### 2.2 `CoreManager` & Process Execution
- **Mechanism**: Starts processes with hidden windows and redirects standard I/O. Uses `WindowsJobService` (Win32 Job Object with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000`) to guarantee child process cleanup when v2rayN exits.
- **Port Readiness**: For TUN pre-services, polls local SOCKS port using TCP handshake (`0x05, 0x01, 0x00`).
- **Weaknesses in v2rayN**:
  - In-place overwrite of config files (`config.json`).
  - No atomic configuration validation prior to stopping previous core.
  - Direct UI callbacks interspersed within process lifecycle management.
- **GXBRIEL_VPN Enhancement**:
  - `CoreProcessManager` manages isolated process lifecycles.
  - Generates config to temporary files (`config.tmp.json`), executes `-test -c config.tmp.json` / `check -c config.tmp.json` before any restart.
  - Atomic rename/promotion of verified config.
  - Free TCP/UDP port auto-discovery for inbound adapters to prevent port collision conflicts.

### 2.3 `UpdateService` & GitHub Releases Handling
- **Mechanism**: Queries `api.github.com/repos/{owner}/{repo}/releases` or releases page. Downloads asset zip to temp folder, unzips directly over existing bin files, and optionally sets executable permissions on Unix.
- **Weaknesses in v2rayN**:
  - Vulnerable to unhandled partial extractions or corrupt downloads replacing working cores.
  - Direct overwrites prevent rollback if the new version introduces breaking configuration schema changes or regressions.
  - No automatic candidate smoke tests.
- **GXBRIEL_VPN Enhancement (`CorePackageManager`)**:
  - Version-isolated directory hierarchy: `runtime/cores/{coreId}/versions/{semver}/`.
  - ZipSlip path traversal protection during archive extraction.
  - Verification pipeline: Download -> Temp -> Hash / Integrity Check -> Extract to Staging -> Version CLI validation -> Smoke test on localhost port -> Metadata pointer update (`current.json`).
  - Instant one-click or automatic rollback to `KnownGoodVersion`.

### 2.4 System Proxy & Windows Integration
- **Mechanism**: Interops with `wininet.dll` (`InternetSetOption` with `INTERNET_OPTION_PER_CONNECTION_OPTION`) to set LAN and RAS proxy configurations, with fallback to registry writes (`HKCU\Software\Microsoft\Windows\CurrentVersion\Internet Settings`).
- **GXBRIEL_VPN Enhancement**:
  - State snapshot saved to SQLite / local storage on activation.
  - Stale proxy detector on startup that resets orphaned proxy settings if core is not active.
