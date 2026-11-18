# GXBRIEL_VPN — Source and Reference Audit

## 1. Overview

An exhaustive audit of `G:\!VS_MY_PROJECT\!GXBRIEL_VPN\source and reference` was performed. This directory serves strictly as a **read-only reference storage** and contains upstream sources, prebuilt packages, configuration samples, and binaries.

---

## 2. Inventory & Analysis Table

| Project / Item | Path | Version / Commit | Purpose | License | Useful Areas | Can Reuse Code? | Can Use Binary? | Notes |
|---|---|---|---|---|---|---|---|---|
| **v2rayN-master** | `source and reference/v2rayN-master` | 7.x (latest master, Sep 2026) | Full GUI Client (.NET / WPF / Avalonia) | **GPL v3.0** | Architecture reference, URI parsing specs, System Proxy P/Invoke, Core startup args, Geo rules format | **NO** (GPL copyleft violation risk). Must implement cleanly from scratch. | N/A (Source code) | References WPF/WinINet proxy manipulation, `CreateJobObject` Win32 job management, DNS & TUN config templates. |
| **v2rayN-windows-64** | `source and reference/v2rayN-windows-64` | v2rayN 7.x prebuilt with core suite | Prebuilt distribution containing core binaries & geo assets | Mixed (GPL v3, MPL 2.0, MIT) | Ready-to-use tested core binaries for Windows x64, Geo data | **NO** | **YES** (standalone execution via IPC/CLI) | Contains `xray.exe`, `sing-box.exe`, `mihomo.exe`, `wintun.dll`, `Country.mmdb`, `geoip.dat`, `geosite.dat`, `.srs` files. |
| **Xray-core** | `source and reference/v2rayN-windows-64/bin/xray/xray.exe` | **26.7.28** (ced1f55, go1.26.5 windows/amd64) | Multiprotocol proxy core (VLESS, VMess, Trojan, Shadowsocks, REALITY, gRPC, WebSocket, XHTTP, Splithttp) | **MPL 2.0** | Core proxy engine, VLESS Reality proxying, Inbound SOCKS/HTTP, Outbound multiplexing | N/A (Go binary) | **YES** (Direct CLI process orchestration) | Includes `wintun.dll`. Supports `-c config.json`, `-test -c config.json`, `-version`. |
| **sing-box** | `source and reference/v2rayN-windows-64/bin/sing_box/sing-box.exe` | **1.13.19** (b5ebaa1, go1.26.5 windows/amd64) | Universal proxy platform with native high-performance TUN and modern protocols | **GPL v3.0** | TUN mode engine, Hysteria2, TUIC, WireGuard, ShadowTLS, rule-sets | N/A (Go binary) | **YES** (Process execution) | Includes `libcronet.dll`. Supports `run -c config.json`, `check -c config.json`, `version`. |
| **Mihomo (Clash.Meta)** | `source and reference/v2rayN-windows-64/bin/mihomo/mihomo.exe` | **v1.19.29** (go1.26.5 windows/amd64) | Rule-based proxy core with Clash API support | **GPL v3.0** | Future multi-core support, Clash rule sets, REST API integration | N/A (Go binary) | **YES** (Process execution) | Supports `-f config.yaml`, `-t -f config.yaml`, `-v`. |
| **v2ray-windows-64** | `source and reference/v2ray-windows-64/v2ray.exe` | **5.53.0** (V2Fly, go1.26.1 windows/amd64) | V2Fly reference implementation | **MIT** | V2Ray protocol reference | N/A (Go binary) | **YES** | Standalone V2Ray core binary. |
| **v2ray-core-master** | `source and reference/v2ray-core-master` | v5.x master (Sep 2026) | V2Fly Go source code | **MIT** | Protocol specifications, Protobuf definitions, JSON schema | Reference only | N/A | Reference for protocol structures. |
| **Geo & Rule Assets** | `source and reference/v2rayN-windows-64/bin` | Current Aug 2026 | IP & Domain routing databases | Custom / ODbL / CC | Routing rules, GeoIP lookup, Geosite domain matching | Reference / Asset data | **YES** | `geoip.dat`, `geosite.dat`, `Country.mmdb`, `geoip.metadb`, `srss/*.srs`. |

---

## 3. Key Findings & Architectural Analysis

### 3.1 Core Process Management in v2rayN
- Uses `System.Diagnostics.Process` with redirect of StdOut/StdErr for logging.
- Attaches spawned core processes to Windows Job Objects (`CreateJobObject`, `SetInformationJobObject` with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000`) so that if the parent client process is killed or crashes, Windows kernel immediately and cleanly terminates all child core processes (`xray.exe`, `sing-box.exe`).
- **GXBRIEL_VPN implementation rule**: GXBRIEL_VPN will implement a robust C# `WindowsJobObject` wrapper and `CoreProcessManager` with atomic config writes (`config.tmp` -> `config.json`), port contention checks, and process tree lifetime safety.

### 3.2 System Proxy Settings (WinINet & Registry)
- Uses `InternetSetOption` WinINet API (`INTERNET_OPTION_PER_CONNECTION_OPTION`) and fallback registry writes to `HKCU\Software\Microsoft\Windows\CurrentVersion\Internet Settings` (`ProxyEnable`, `ProxyServer`, `ProxyOverride`).
- Enumerates RAS entries (Dial-up / VPN connections) to ensure system proxy is applied across all active interfaces.
- **GXBRIEL_VPN implementation rule**: Store snapshot of previous proxy state, provide transactional restore on shutdown, and automated crash recovery on app startup.

### 3.3 Subscriptions & Parsers
- Subscriptions are fetched as plain text or Base64 encoded blobs with line-by-line URI entries (`vless://`, `vmess://`, `ss://`, `trojan://`, etc.).
- Query parameters encode transport (`type=tcp|ws|grpc|xhttp`), security (`security=reality|tls`), reality keys (`pbk`, `sid`, `fp`, `spx`), etc.
- **GXBRIEL_VPN implementation rule**: Implement safe, high-performance regex-free or span-based URI parsers in `GXBRIEL.VPN.Domain` / `GXBRIEL.VPN.Application` with strict validation, atomic DB transactions, deduplication fingerprints, and sensitive data redaction.

### 3.4 Licensing Compliance Policy
- `v2rayN` is GPLv3. **Zero lines of code will be copied from v2rayN into GXBRIEL_VPN.**
- All domain logic, abstractions (`ICoreAdapter`, `ICoreProcessManager`, `ICoreRegistry`), WPF ViewModels, state machines, SQLite repositories, and Windows integration layers are written cleanly from scratch under our independent architecture.
- Core binaries (`xray.exe`, `sing-box.exe`) are executed as independent external processes through standard CLI and OS pipes, complying fully with external tool execution guidelines.
