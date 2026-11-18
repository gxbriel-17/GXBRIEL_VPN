# Core Package Manager Architecture

## 1. Overview
The **Core Package Manager** (`ICorePackageManager` / `CorePackageManager`) manages the discovery, safe downloading, sandbox staging, executable validation, atomic promotion, rollback, and pinning of 13 supported VPN/proxy core binaries on Windows (x64 and arm64).

```mermaid
flowchart TD
    Registry[Core Registry 13 Cores] --> Resolver[Core Asset Resolver]
    Provider[GitHub Release Provider ETag/RateLimit] --> Resolver
    Resolver --> Download[Direct / Proxy Download]
    Download --> Extractor[SafeArchiveExtractor Anti-ZipSlip]
    Extractor --> Staging[runtime/cores/coreId/staging/]
    Staging --> Validator[Version Check & Self-Test]
    Validator --> Promotion[Atomic Promotion to versions/version/]
    Promotion --> CurrentPointer[current.json & SQLite DB]
    CurrentPointer --> KnownGood[Preserve Previous as KnownGood]
```

## 2. Directory Layout & Isolation
To ensure running VPN connections are never interrupted or file-locked during update:
```
runtime/
└── cores/
    └── xray/
        ├── current.json                 <- Active metadata & pointers
        ├── staging/                     <- Temporary download & extraction sandbox
        │   └── 1.8.24/
        └── versions/                    <- Immutable isolated version directories
            ├── 1.8.23/
            │   └── xray.exe             <- KnownGood executable
            └── 1.8.24/
                └── xray.exe             <- Current active executable
```

## 3. Core Registry (13 Supported Cores)
1. **Xray** (`xray`): Universal, VLESS Reality, VMess, Trojan, SS, routing.
2. **sing-box** (`sing-box`): Universal, TUN, SRS rulesets, modern protocols.
3. **Mihomo** (`mihomo`): Universal Clash-compatible engine.
4. **V2Fly** (`v2fly`): Classic V2Ray core.
5. **Hysteria 2** (`hysteria2`): High-throughput UDP QUIC protocol.
6. **Hysteria v1** (`hysteria`): Classic Hysteria protocol.
7. **NaiveProxy** (`naive`): Chromium network stack TLS proxy.
8. **TUIC** (`tuic`): Low-latency UDP QUIC core.
9. **Juicity** (`juicity`): QUIC-based obfuscated proxy.
10. **Brook** (`brook`): Cross-platform lightweight proxy.
11. **Mieru** (`mieru`): SOCKS5 over UDP/TCP with replay protection.
12. **OverTLS** (`overtls`): Modern TLS-in-TLS encapsulation.
13. **ShadowQUIC** (`shadowquic`): Shadowsocks-over-QUIC engine.

## 4. Key Security & Operational Guarantees
- **Zip Slip Defense**: Extraction rejects any entry with parent traversal (`..`) or absolute path destinations.
- **Process Isolation**: Active core process runs from its version directory; staging occurs in a separate sandbox.
- **Atomic Pointer Updates**: Active core pointer is updated in `current.json` and SQLite within a critical section.
- **Checksum Verification**: SHA256 hashes are verified before archive extraction.
- **Self-Test Validation**: Executable is verified via `version` command and adapter self-tests prior to promotion.
