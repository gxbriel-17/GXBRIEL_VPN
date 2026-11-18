# Hysteria 2 Protocol Support (Stage 15)

## Overview
Hysteria 2 (`ProxyProtocol.Hysteria2`) is a customized QUIC-based proxy protocol designed to overcome adversarial network conditions, severe packet loss, and aggressive DPI filtering.

---

## 1. Domain Model Parameters

The normalized `ProxyNode` includes complete Hysteria 2 configuration attributes:

| Field | Type | Description |
| :--- | :--- | :--- |
| `Address` | `string` | Target server domain or IP |
| `Port` | `int` | Primary UDP port |
| `Password` | `string` | Authentication password |
| `Sni` | `string?` | TLS Server Name Indication |
| `Insecure` | `bool` | Skip certificate verification (`skip-cert-verify` / `insecure=1`) |
| `Alpn` | `string?` | Application-Layer Protocol Negotiation (e.g., `h3`) |
| `ObfsType` | `string?` | Obfuscation protocol (`salamander`) |
| `ObfsPassword` | `string?` | Password for salamander obfuscation |
| `Ports` | `string?` | Multi-port hopping range (e.g. `20000-40000`, `443,50000-60000`) |
| `HopInterval` | `int?` | Port hopping rotation interval in seconds |
| `UpMbps` | `int?` | Maximum client upload bandwidth limit |
| `DownMbps` | `int?` | Maximum client download bandwidth limit |

---

## 2. Ingestion Format Mapping

### URI Scheme (`hy2://` or `hysteria2://`)
```text
hy2://password123@server.example.com:8443?sni=sni.example.com&insecure=1&obfs=salamander&obfs-password=obfspass&alpn=h3#Hysteria2-Node
```

### Clash / Mihomo YAML
```yaml
proxies:
  - name: "Hysteria2-Node"
    type: hysteria2
    server: server.example.com
    port: 8443
    password: password123
    sni: sni.example.com
    skip-cert-verify: true
    alpn: [h3]
    obfs: salamander
    obfs-password: obfspass
    up: 100
    down: 200
```

### sing-box JSON
```json
{
  "type": "hysteria2",
  "tag": "Hysteria2-Node",
  "server": "server.example.com",
  "server_port": 8443,
  "password": "password123",
  "tls": {
    "enabled": true,
    "server_name": "sni.example.com",
    "insecure": true,
    "alpn": ["h3"]
  },
  "obfs": {
    "type": "salamander",
    "password": "obfspass"
  },
  "up_mbps": 100,
  "down_mbps": 200
}
```

---

## 3. Runtime Compatibility & Probing

- **Primary Core**: `sing-box` (version $\ge 1.8$). Dedicated adapter: `hysteria2` core client.
- **Protocol-Aware Health Check**:
  - Hysteria 2 uses QUIC over UDP.
  - Level 3 TCP socket pre-check is automatically skipped during `NodeProbeExecutor` health tests to avoid false-negative `ConnectionRefused` errors.
  - Full end-to-end verification launches an ephemeral core and performs real HTTP(S) requests through the local proxy.
