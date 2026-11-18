# Runtime Protocol Compatibility Matrix (Stage 15)

## Overview
This matrix defines which networking cores can execute each proxy protocol supported by GXBRIEL_VPN, along with supported connection modes and transport options.

---

## Compatibility Matrix

| Protocol | Primary Core | Secondary Core | Dedicated Core | System Proxy | TUN Mode | Smart Routing |
| :--- | :--- | :--- | :--- | :---: | :---: | :---: |
| **VLESS Reality** | `xray` | `sing-box` | - | YES | YES | YES |
| **VLESS TLS / Plain** | `xray` | `sing-box` | - | YES | YES | YES |
| **VMess** | `xray` | `sing-box` | - | YES | YES | YES |
| **Trojan** | `xray` | `sing-box` | - | YES | YES | YES |
| **Shadowsocks** | `xray` | `sing-box` | - | YES | YES | YES |
| **Hysteria 2** | `sing-box` | `mihomo` | `hysteria2` | YES | YES | YES |
| **TUIC (v5)** | `sing-box` | `mihomo` | `tuic` | YES | YES | YES |
| **Hysteria Legacy (v1)**| `sing-box` | - | `hysteria` | YES | YES | YES |
| **WireGuard** | `sing-box` | `xray` | - | YES | YES | YES |
| **NaiveProxy** | `sing-box` | - | `naiveproxy`| YES | NO | YES |
| **Juicity** | - | - | `juicity` | YES | YES | YES |
| **Brook** | - | - | `brook` | YES | YES | YES |
| **Mieru** | - | - | `mieru` | YES | YES | YES |
| **OverTLS** | - | - | `overtls` | YES | YES | YES |
| **ShadowQUIC** | - | - | `shadowquic` | YES | YES | YES |

---

## Core Selection Precedence

When multiple cores support a given node:
1. If in `TUN` mode: Check `CorePreferences.DefaultTunCoreId` (defaults to `sing-box`).
2. Check `CorePreferences.ProtocolCoreOverrides[protocol]`.
3. If in `SystemProxy` mode: Check `CorePreferences.DefaultSystemProxyCoreId` (defaults to `xray` for VLESS/VMess/Trojan/SS, `sing-box` for Hysteria2/TUIC).
4. Fall back to highest priority installed core (`CoreDefinition.PriorityOrder`).
