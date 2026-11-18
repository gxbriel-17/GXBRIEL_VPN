# TUIC Protocol Support (Stage 15)

## Overview
TUIC (`ProxyProtocol.Tuic`, version 5) is a high-performance proxy protocol built on top of the QUIC protocol implementation in Rust, delivering low-latency TCP proxying and 0-RTT/1-RTT UDP relay.

---

## 1. Domain Model Parameters

The normalized `ProxyNode` encapsulates full TUIC parameters:

| Field | Type | Description |
| :--- | :--- | :--- |
| `Address` | `string` | Target server domain or IP |
| `Port` | `int` | Primary UDP port |
| `UserId` | `string?` | User UUID / Token |
| `Password` | `string?` | Authentication Password |
| `Sni` | `string?` | TLS Server Name Indication |
| `Insecure` | `bool` | Skip certificate validation |
| `Alpn` | `string?` | QUIC ALPN (default `h3` or custom token) |
| `CongestionControl` | `string?` | Congestion algorithm (`bbr`, `cubic`, `new_reno`) |
| `UdpRelayMode` | `string?` | UDP relay mode (`native`, `quic`) |

---

## 2. Ingestion Format Mapping

### URI Scheme (`tuic://`)
```text
tuic://a1b2c3d4-e5f6-7a8b-9c0d-1e2f3a4b5c6d:tuicpassword@server.example.com:8443?sni=tuic.example.com&alpn=h3&congestion_control=bbr&udp_relay_mode=native#TUIC-Node
```

### Clash / Mihomo YAML
```yaml
proxies:
  - name: "TUIC-Node"
    type: tuic
    server: server.example.com
    port: 8443
    uuid: a1b2c3d4-e5f6-7a8b-9c0d-1e2f3a4b5c6d
    password: tuicpassword
    sni: tuic.example.com
    alpn: [h3]
    congestion-controller: bbr
    udp-relay-mode: native
```

### sing-box JSON
```json
{
  "type": "tuic",
  "tag": "TUIC-Node",
  "server": "server.example.com",
  "server_port": 8443,
  "uuid": "a1b2c3d4-e5f6-7a8b-9c0d-1e2f3a4b5c6d",
  "password": "tuicpassword",
  "congestion_control": "bbr",
  "udp_relay_mode": "native",
  "zero_rtt_handshake": false,
  "tls": {
    "enabled": true,
    "server_name": "tuic.example.com",
    "alpn": ["h3"]
  }
}
```

---

## 3. Runtime Compatibility & Probing

- **Primary Core**: `sing-box` (version $\ge 1.8$), `mihomo`. Dedicated adapter: `tuic-client`.
- **Protocol-Aware Health Check**:
  - QUIC over UDP bypasses TCP Level 3 connect probes.
  - Ephemeral core launch and real HTTP test verified in integration test suite.
