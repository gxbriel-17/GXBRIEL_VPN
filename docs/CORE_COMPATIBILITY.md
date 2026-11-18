# GXBRIEL_VPN — Core Capability & Multi-Core Platform Matrix

**Updated:** 2026-09-24  
**Architecture:** Capability-Driven Multi-Core Platform (`CoreRegistry` & `CorePackageManager`)

---

## 1. Core Platform Architecture

GXBRIEL_VPN employs a **Capability-Driven Multi-Core Architecture**. The UI, Subscription Engine, and Automation Engine do not hardcode core names; instead, they query protocol compatibility, mode suitability, and capability flags via `IProtocolCoreCompatibilityService` and `ICoreSelectionEngine`.

Cores are classified into two structural types:
1. **Universal / Multiprotocol Cores** (`CoreCategory.Universal`): Can serve diverse node types, routing rules, DNS, and modes.
2. **Dedicated Protocol Cores** (`CoreCategory.Dedicated`): Purpose-built engines for specific protocols.

---

## 2. Core Registry Catalog

| Core ID | Display Name | Category | Primary Repo | Config Format | Capabilities |
|---------|--------------|----------|--------------|---------------|--------------|
| `xray` | **Xray-core** | Universal | `XTLS/Xray-core` | JSON | SystemProxy, Tun, Routing, DNS, VLESS+REALITY, Observatory, Stats |
| `sing-box` | **sing-box** | Universal | `SagerNet/sing-box` | JSON | SystemProxy, Tun (Native), Hysteria2, TUIC, RuleSet (.srs), UrlTest |
| `mihomo` | **Mihomo (Meta)** | Universal | `MetaCubeX/mihomo` | YAML | Clash API, Process Routing, SystemProxy, Tun, Multiprotocol |
| `v2fly` | **V2Ray (V2Fly)** | Universal | `v2fly/v2ray-core` | JSON | SystemProxy, Routing, DNS, VMess/VLESS |
| `hysteria2` | **Hysteria 2** | Dedicated | `apernet/hysteria` | YAML | Hysteria 2, QUIC/Brutal, High-throughput |
| `hysteria` | **Hysteria (Legacy)**| Dedicated | `apernet/hysteria` | JSON | Hysteria v1 |
| `naiveproxy` | **NaiveProxy** | Dedicated | `klzgrad/naiveproxy`| JSON | Chromium network stack HTTPS proxy |
| `tuic` | **TUIC Client** | Dedicated | `EAimTY/tuic` | JSON | TUIC v5 over QUIC |
| `juicity` | **Juicity** | Dedicated | `juicity/juicity` | JSON | Juicity QUIC proxy |
| `brook` | **Brook** | Dedicated | `txthinking/brook` | CLI | Brook CLI protocol |
| `mieru` | **Mieru** | Dedicated | `enfein/mieru` | JSON | Mieru protocol |
| `overtls` | **OverTLS** | Dedicated | `ShadowsocksR-Live/overtls` | JSON | OverTLS HTTPS proxy |
| `shadowquic` | **ShadowQUIC** | Dedicated | `spongebob888/shadowquic` | JSON | ShadowQUIC |

---

## 3. Protocol × Core Compatibility Matrix

| Protocol | Transport | Security | Preferred (System Proxy) | Preferred (TUN) | Fallback / Alternative Cores |
|---|---|---|---|---|---|
| **VLESS** | TCP (RAW) | REALITY | **Xray** | **sing-box** | Mihomo |
| **VLESS** | TCP (RAW) | TLS | **Xray** | **sing-box** | Mihomo |
| **VLESS** | gRPC | REALITY / TLS | **Xray** | **sing-box** | Mihomo |
| **VLESS** | WebSocket | TLS / None | **Xray** | **sing-box** | Mihomo |
| **VLESS** | XHTTP | TLS / REALITY | **Xray** | **sing-box** | — |
| **VMess** | TCP / WS / gRPC | TLS / None | **Xray** | **sing-box** | Mihomo, V2Fly |
| **Trojan** | TCP / WS / gRPC | TLS | **Xray** | **sing-box** | Mihomo |
| **Shadowsocks**| TCP / UDP | None / AEAD | **Xray** | **sing-box** | Mihomo |
| **Hysteria2** | UDP (QUIC) | TLS | **sing-box** | **sing-box** | Hysteria2 (native), Mihomo |
| **TUIC** | UDP (QUIC) | TLS | **sing-box** | **sing-box** | TUIC (native), Mihomo |
| **Juicity** | UDP (QUIC) | TLS | **juicity** | **juicity** | — |
| **NaiveProxy**| TCP / QUIC | TLS | **naiveproxy** | **sing-box** | — |
| **Brook** | TCP / QUIC | None / TLS | **brook** | **brook** | — |
| **Mieru** | TCP / UDP | None | **mieru** | **mieru** | — |
| **OverTLS** | TCP | TLS | **overtls** | **overtls** | — |
| **ShadowQUIC**| UDP (QUIC) | TLS | **shadowquic** | **shadowquic** | — |
| **WireGuard** | UDP | None | **sing-box** | **sing-box** | Mihomo |

---

## 4. Capability Flags (`CoreCapabilities`)

```csharp
[Flags]
public enum CoreCapabilities : ulong
{
    None            = 0,
    SystemProxy     = 1UL << 0,
    Tun             = 1UL << 1,
    Routing         = 1UL << 2,
    DnsServer       = 1UL << 3,
    ProcessRouting  = 1UL << 4,
    TrafficStatsApi = 1UL << 5,
    NativeUrlTest   = 1UL << 6,
    HotReload       = 1UL << 7,
    GeoIpRouting    = 1UL << 8,
    GeoSiteRouting  = 1UL << 9,
    UdpFullCone     = 1UL << 10,
    IPv6            = 1UL << 11,
    VlessReality    = 1UL << 12,
    Hysteria2       = 1UL << 13,
    Tuic            = 1UL << 14,
    Wireguard       = 1UL << 15,
    Observatory     = 1UL << 16,
    ClashApi        = 1UL << 17,
    Multiprotocol   = 1UL << 18,
    RuleSetSrs      = 1UL << 19
}
```

---

## 5. Core Package Manager & Lifecycle Pipeline

```
Check Release (GitHub API / Provider)
       ↓
Resolve Platform Asset (ICoreAssetResolver)
       ↓
Download to temp/
       ↓
Extract to staging/
       ↓
Locate expected executable
       ↓
Execute version check (e.g. `xray.exe version`)
       ↓
Validate semantic version & regex
       ↓
Smoke test execution
       ↓
Atomic pointer update (runtime/cores/{coreId}/current.json)
       ↓
Candidate promoted to Current (Old Current -> KnownGood)
```

Rollback is supported if an updated core crashes or fails smoke test:
`Candidate -> Rollback -> KnownGood restored as Current`.
