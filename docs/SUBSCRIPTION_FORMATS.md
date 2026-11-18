# Subscription Formats in GXBRIEL_VPN (Stage 15)

## Overview
`GXBRIEL_VPN` provides multi-format subscription ingestion supporting the most widely used distribution formats across V2Ray, Clash, Mihomo, and sing-box ecosystems.

```mermaid
flowchart TD
    Raw[Raw Subscription Document / String] --> Detect[SubscriptionFormatDetector]
    Detect -->|V2RayUriList / Base64| V2RayParser[V2RayUriDocumentParser]
    Detect -->|ClashYaml / ClashProviderYaml| ClashParser[ClashYamlDocumentParser]
    Detect -->|SingBoxJson| SingBoxParser[SingBoxJsonDocumentParser]
    
    V2RayParser --> Norm[Domain ProxyNode Normalization]
    ClashParser --> Norm
    SingBoxParser --> Norm
    
    Norm --> Dedup[Fingerprint V3 In-Memory Deduplication]
    Dedup --> Output[SubscriptionParseResult]
```

---

## Supported Formats

### 1. Plain V2Ray URI Lists (`SubscriptionFormat.V2RayUriList`)
- **Structure**: Line-by-line URI list.
- **Supported Schemes**:
  - `vless://` (TCP, WS, gRPC, HTTPUpgrade, XHTTP, XTLS, Reality, TLS)
  - `vmess://` (Base64 JSON encoded and query parameter formats)
  - `trojan://` (TLS, WS, gRPC)
  - `ss://` (SIP002 base64 and standard URI formats)
  - `hy2://` / `hysteria2://` (Hysteria 2 with Salamander obfs, port hopping, up/down bandwidth)
  - `tuic://` (TUIC v5 with UUID + password, BBR congestion control, native UDP relay)

### 2. Base64-Encoded URI Lists (`SubscriptionFormat.V2RayBase64`)
- Automatically detected and decoded safely up to 10 MB payload limits.
- Supports single-line and multiline padded/unpadded base64 encodings.

### 3. Clash / Mihomo Configuration YAML (`SubscriptionFormat.ClashYaml`)
- **Structure**: Standard Clash profile with top-level `proxies: [...]` sequence.
- **Security & Hardening**:
  - Parsed using safe `YamlStream` representation mapping without arbitrary CLR type activation.
  - Mitigates YAML entity expansion bombs (Billion Laughs) and circular alias trees.
  - Maximum node processing limit: 25,000 entries.

### 4. Clash Proxy-Provider YAML (`SubscriptionFormat.ClashProviderYaml`)
- **Structure**: Provider file with top-level `payload: [...]` sequence.

### 5. sing-box Configuration JSON (`SubscriptionFormat.SingBoxJson`)
- **Structure**: sing-box client configuration with `outbounds: [...]` array.
- **Proxy Filtering**:
  - Extracts only actual proxy outbounds (`vless`, `vmess`, `trojan`, `shadowsocks`, `hysteria2`, `tuic`, `wireguard`, `socks`, `http`, `naive`).
  - Automatically filters out internal routing outbounds (`direct`, `block`, `dns`, `selector`, `urltest`).
  - Max recursion depth: 64 levels.

---

## Parsing Contract

All document parsers implement `ISubscriptionDocumentParser`:
```csharp
public interface ISubscriptionDocumentParser
{
    SubscriptionFormat Format { get; }
    bool CanParse(string content);
    SubscriptionParseResult Parse(string content, string? defaultSubscriptionName = null);
}
```

Registered centrally in `ISubscriptionFormatRegistry` (`SubscriptionFormatRegistry.Default`) and invoked by `SubscriptionParser`.
