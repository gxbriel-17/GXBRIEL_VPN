# Format Normalization & Fingerprint Invariance (Stage 15)

## Overview
GXBRIEL_VPN guarantees **cross-format equivalence**: importing the identical physical proxy server via a V2Ray URI, a Clash YAML file, or a sing-box JSON document will produce an **identical deterministic fingerprint** (`FingerprintCalculator.ComputeFingerprint`).

---

## 1. Normalization Matrix

| Semantic Concept | URI Parameter | Clash / Mihomo Key | sing-box Property | Normalized Value |
| :--- | :--- | :--- | :--- | :--- |
| **Protocol** | `scheme` (`hy2://`, `hysteria2://`) | `type: hysteria2` / `hy2` | `type: "hysteria2"` | `ProxyProtocol.Hysteria2` (`hysteria2`) |
| **Server Address** | `host` | `server` | `server` | lowercase trimmed |
| **Port** | `port` | `port` | `server_port` | `int` (1..65535) |
| **Authentication** | `userInfo` / `uuid:pwd` | `uuid` / `password` | `uuid` / `password` | trimmed secret string |
| **Transport** | `type` (`tcp`, `ws`, `grpc`) | `network` (`ws`, `grpc`) | `transport.type` | `TransportType` |
| **Security** | `security` (`reality`, `tls`) | `tls: true`, `reality-opts` | `tls.enabled`, `reality` | `SecurityType` |
| **SNI** | `sni` / `peer` | `sni` / `servername` | `tls.server_name` | lowercase trimmed |
| **TLS Fingerprint** | `fp` / `fingerprint` | `client-fingerprint` | `tls.utls.fingerprint` | lowercase (`chrome`, etc.) |
| **ALPN** | `alpn=h3,h2` | `alpn: [h3, h2]` | `tls.alpn: ["h3", "h2"]` | comma-separated sorted tokens |
| **Obfs Type** | `obfs=salamander` | `obfs: salamander` | `obfs.type: "salamander"` | `salamander` |
| **Congestion** | `congestion_control=bbr` | `congestion-controller: bbr` | `congestion_control: "bbr"` | `bbr` |
| **UDP Relay** | `udp_relay_mode=native` | `udp-relay-mode: native` | `udp_relay_mode: "native"` | `native` |
| **Insecure** | `insecure=1` / `allow_insecure=1` | `skip-cert-verify: true` | `tls.insecure: true` | `bool` |

---

## 2. Fingerprint Invariance Guarantees

```csharp
Fingerprint = FingerprintCalculator.ComputeFingerprint(
    Protocol.ToString(),
    Address,
    Port,
    UserId ?? Password,
    Transport.ToString(),
    Security.ToString(),
    Sni,
    Flow,
    PublicKey,
    ShortId,
    Path ?? ServiceName,
    Host,
    Alpn,
    FingerprintTls,
    SsMethod,
    Plugin,
    ObfsType,
    ObfsPassword,
    CongestionControl,
    UdpRelayMode,
    Insecure,
    Ports);
```

### Properties Excluded from Fingerprint Hash
- `Remark` / `Name` / `Tag` / `#Fragment`: User display labels do NOT alter the physical connection identity.
- Timestamps, subscription metadata, sort orders, and UI tags.

---

## 3. Verification
Verified via automated unit tests in `SubscriptionMultiFormatUnitTests.cs`:
- `CrossFormatEquivalence_VlessReality_ProducesIdenticalFingerprint`: **PASS**
- `CrossFormatEquivalence_Hysteria2_ProducesIdenticalFingerprint`: **PASS**
- `CrossFormatEquivalence_TUIC_ProducesIdenticalFingerprint`: **PASS**
