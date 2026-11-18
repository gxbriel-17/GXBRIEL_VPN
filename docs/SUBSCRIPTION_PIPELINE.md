# GXBRIEL_VPN — Subscription Pipeline & Ingestion Specification

## 1. Architectural Principles

1. **Zero Data Destruction**: A subscription update must never wipe or corrupt the existing active server dataset due to network drop, HTTP 4xx/5xx errors, corrupted base64 payloads, or upstream provider outages.
2. **Deterministic Deduplication ($O(N)$)**: Connectivity identity is calculated canonically via `Fingerprint V2` without quadratic comparisons.
3. **Multi-Source Ownership**: Nodes shared across multiple subscriptions belong to a shared pool linked by `SubscriptionNodeSource` relations. Deleting one source leaves the node available to any other referencing source.
4. **Active Connection Safeguard**: If the node currently in use disappears from subscription sources, it is marked `IsLegacyActive` and protected from immediate deletion until failover seamlessly transitions traffic.
5. **Single-Flight Coordination**: Per-subscription asynchronous coordination locks eliminate race conditions between startup refreshes, timer events, and manual UI triggers.

---

## 2. Ingestion Pipeline & Lifecycle

```mermaid
flowchart TD
    Start([Trigger Sync]) --> Lock[Acquire Subscription Async Lock]
    Lock --> Fetch[ISubscriptionFetcher.FetchAsync]
    Fetch --> CheckHTTP{HTTP Status?}
    
    CheckHTTP -->|304 Not Modified| UpdateMeta304[Update Timestamps & Commit]
    CheckHTTP -->|4xx / 5xx / Net Error| RecordError[Set LastErrorType & Rollback]
    CheckHTTP -->|200 OK| DetectFormat[Format Detection: Plain / Base64 / BOM]
    
    DetectFormat --> StageParse[Parse into In-Memory Staged Dataset]
    StageParse --> Fingerprint[Compute Fingerprint V2 & In-Memory Dedup]
    Fingerprint --> SanityCheck{Sanity Policy Check}
    
    SanityCheck -->|Rejected Drop / Empty| SanityFail[Set SanityCheckRejected & Rollback]
    SanityCheck -->|Passed| BeginTx[BEGIN SQLite WAL Transaction]
    
    BeginTx --> UpsertNodes[Upsert Canonical ProxyNode Records]
    UpsertNodes --> UpdateSources[Upsert SubscriptionNodeSource Mappings]
    UpdateSources --> PruneObsolete[Prune Obsolete Source Links]
    PruneObsolete --> CheckActive{Active Node Disappeared?}
    
    CheckActive -->|Yes| MarkLegacy[Set IsLegacyActive = 1]
    CheckActive -->|No| DeleteOrphan[Delete Unreferenced Nodes]
    
    MarkLegacy --> CommitTx[Update Subscription Metadata & COMMIT]
    DeleteOrphan --> CommitTx
    
    CommitTx --> ReleaseLock[Release Lock & Return Result]
    UpdateMeta304 --> ReleaseLock
    RecordError --> ReleaseLock
    SanityFail --> ReleaseLock
```

---

## 3. Supported Protocol Parsers

| Protocol | Scheme / Format | Formats Supported | Extensibility |
|---|---|---|---|
| **VLESS** | `vless://`, Clash YAML, sing-box JSON | REALITY (`pbk`, `sid`, `spx`), TLS, TCP, WS, gRPC, HTTPUpgrade, XHTTP, XTLS Vision flow | `VlessUriParser`, `ClashYamlDocumentParser`, `SingBoxJsonDocumentParser` |
| **VMess** | `vmess://`, Clash YAML, sing-box JSON | Standard Base64 JSON format (`v`, `ps`, `add`, `port`, `id`, `aid`, `net`, `type`, `host`, `path`, `tls`, `sni`, `alpn`, `fp`) | `VmessUriParser`, `ClashYamlDocumentParser`, `SingBoxJsonDocumentParser` |
| **Trojan** | `trojan://`, Clash YAML, sing-box JSON | Standard Trojan URI / YAML / JSON with TLS, REALITY, TCP, WS, gRPC | `TrojanUriParser`, `ClashYamlDocumentParser`, `SingBoxJsonDocumentParser` |
| **Shadowsocks** | `ss://`, Clash YAML, sing-box JSON | SIP002 (`base64(method:password)@host:port/?plugin=...`), Legacy, Plain, SS2022 ciphers | `ShadowsocksUriParser`, `ClashYamlDocumentParser`, `SingBoxJsonDocumentParser` |
| **Hysteria 2** | `hy2://`, `hysteria2://`, Clash YAML, sing-box JSON | Hysteria 2 with Salamander obfs, port hopping ranges, up/down bandwidth limits, ALPN | `Hysteria2UriParser`, `ClashYamlDocumentParser`, `SingBoxJsonDocumentParser` |
| **TUIC** | `tuic://`, Clash YAML, sing-box JSON | TUIC v5 with UUID + password, BBR/Cubic congestion control, native/quic UDP relay | `TuicUriParser`, `ClashYamlDocumentParser`, `SingBoxJsonDocumentParser` |

---

## 4. Deduplication & Identity (Fingerprint V2)

$$\text{Fingerprint} = \text{SHA-256}(\text{Protocol} : \text{Address} : \text{Port} : \text{Auth} : \text{Transport} : \text{Security} : \text{SNI} : \text{Flow} : \text{PublicKey} : \text{ShortId} : \text{Path} : \text{Host} : \text{ALPN} : \text{TlsFp} : \text{SsMethod} : \text{Plugin})$$

### Properties:
- **Order-Insensitive**: Query parameters in the original URI (e.g. `?fp=chrome&security=reality` vs `?security=reality&fp=chrome`) yield the exact same fingerprint.
- **Remark-Insensitive**: Node display name and remark changes do not create duplicate nodes.
- **Case-Insensitive**: Hostnames and standard parameters are normalized to lowercase.
- **Linear Complexity $O(N)$**: Dedup is evaluated via hash table lookups with sub-millisecond execution for thousands of nodes.
