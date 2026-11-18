# TUN Mode Engine Architecture & Foundation (Stage 11)

## 1. Overview
Stage 11 lays the foundational layer for transparent, system-wide L3 virtual network interface (TUN) mode, supporting sing-box and Wintun driver on Windows.

## 2. Windows TUN Controller (`WindowsTunModeController`)

### A. Pre-flight Checks
- **Administrator Elevation Check**: Validates `WindowsIdentity.GetCurrent()` contains `WindowsBuiltInRole.Administrator`.
- **Wintun Driver Detection**: Checks runtime core folders and System32 for `wintun.dll` presence and architecture compatibility (x64/ARM64).

### B. OS & Network Event Subscriptions
- **Network Interface / Address Changes**: Subscribes to `NetworkChange.NetworkAddressChanged` to handle default gateway/DNS shifts and adapter resets.
- **Power Mode Changes (Sleep / Wake / Suspend / Resume)**:
  - Subscribes to `SystemEvents.PowerModeChanged`.
  - On `Suspend`: Stops packet processing, halts heartbeats.
  - On `Resume`: Re-verifies baseline connectivity, restarts core process, re-establishes TUN interface if routing was dropped.

### C. Stale Adapter Cleanup
- Cleans up orphaned or leftover Wintun virtual adapters before launching a new TUN instance to avoid IP conflict or duplicate default route issues.

## 3. Sing-Box TUN Configuration (`SingBoxCoreAdapter.GenerateTunConfigJsonAsync`)
- Emits structured sing-box JSON configuration containing:
  - `inbounds`: `type: "tun"`, `interface_name`, `inet4_address`, `auto_route: true`, `strict_route: true`, `stack: "mixed"` or `"gVisor"`.
  - `dns`: Local DNS hijack and remote DoH/DoT resolvers with rule-based routing.
  - `route`: Rules for DNS hijacking, direct bypass (private subnets `10.0.0.0/8`, `192.168.0.0/16`, `172.16.0.0/12`), and default proxy outbounds.
