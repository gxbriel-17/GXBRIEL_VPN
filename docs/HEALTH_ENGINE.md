# Stage 5: Mass Health Engine Specification

## 1. Overview
The Mass Health Engine provides progressive, protocol-agnostic, and core-independent health verification for proxy nodes. Rather than relying on inaccurate ICMP pings or synthetic TCP handshakes to proxy ports, it executes real HTTP(S) requests through isolated ephemeral proxy core instances to neutral 204 endpoints.

---

## 2. Progressive Health Funnel
The health verification executes as a multi-level funnel to fail early and minimize resource usage:

```mermaid
flowchart TD
    L0["Level 0: Baseline Network Check<br/>(Physical Adapter & Neutral Probes)"] -->|Pass| L1["Level 1: Static Config Validation<br/>(Address, Port, Protocol Support)"]
    L0 -->|Fail| L0_Fail["Abort Session<br/>(Skip nodes, prevent false Dead)"]
    L1 -->|Pass| L2["Level 2: Endpoint DNS Resolution<br/>(Hostname -> IP with 2.5s budget)"]
    L1 -->|Fail| L1_Fail["Status: Unsupported"]
    L2 -->|Pass| L3["Level 3: Direct TCP Precheck<br/>(Endpoint Socket Connect 3.0s)"]
    L2 -->|Fail| L2_Fail["Status: Dead (DnsFailure)"]
    L3 -->|Pass| L4["Level 4: Ephemeral Core Launch<br/>(JobObject, Dynamic Ports, Inbound Ready)"]
    L3 -->|Fail| L3_Fail["Status: Dead (EndpointTimeout/Refused)"]
    L4 -->|Pass| L5["Level 5: HTTP(S) Through Proxy<br/>(GET Cloudflare/Gstatic 204)"]
    L4 -->|Fail| L4_Fail["Status: Dead (LocalInboundFailure)"]
    L5 -->|Pass| L6["Level 6: Multi-Sample Stability<br/>(Median, P95, MAD Jitter)"]
    L5 -->|Fail| L5_Fail["Status: Dead (Tls/Timeout/UnexpectedStatus)"]
    L6 --> Healthy["Status: Healthy / Degraded"]
```

### Funnel Levels:
1. **Level 0 (Baseline Check)**: Verifies physical network adapter availability and checks direct access to neutral endpoints (`https://cp.cloudflare.com/generate_204`, `https://www.gstatic.com/generate_204`). If offline, mass testing is aborted immediately to avoid marking working nodes as `Dead` due to local PC network loss.
2. **Level 1 (Static Validation)**: Checks required fields (Address, Port) and verifies that an installed core adapter supports the node's protocol, transport, and security configurations.
3. **Level 2 (Endpoint DNS)**: Resolves hostname via `Dns.GetHostAddressesAsync` (timeout 2500ms). Skips if already an IP.
4. **Level 3 (Endpoint TCP Precheck)**: Direct socket connection to `address:port` (timeout 3000ms). Records `EndpointConnectLatencyMs`.
5. **Level 4 (Ephemeral Core Launch & Handshake)**:
   - Allocates collision-free ephemeral port pair `(SocksPort, HttpPort)` via `SafePortAllocator`.
   - Generates minimal client configuration JSON.
   - Starts core process inside Win32 Job Object (`KILL_ON_JOB_CLOSE`).
   - Polls local inbound port readiness (2500ms budget).
6. **Level 5 (Real HTTP Through Proxy)**:
   - Configures `SocketsHttpHandler` with `WebProxy("http://127.0.0.1:{httpPort}")`.
   - Issues GET request to target URL (e.g. `https://cp.cloudflare.com/generate_204`).
   - Measures stopwatch HTTP round-trip latency and verifies 204/200 status code.
7. **Level 6 (Multi-Sample Stability)**:
   - In `Full` mode, gathers stability samples (e.g. 3 probes).
   - Computes median latency, p95 latency, and mean absolute deviation (MAD) jitter.

---

## 3. Core Isolation & Process Safety
- **No Active Core Interference**: The test harness writes temporary configurations to `runtime/temp/health/{sessionId}/` and executes ephemeral processes on dedicated ports without touching `runtime/configs/current.json` or disturbing active VPN sessions.
- **Job Object Guaranteed Cleanup**: All spawned test core processes are attached to a `WindowsJobObject` configured with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`. Process trees are terminated upon completion, failure, cancellation, or crash.
- **Safe Port Allocation**: `SafePortAllocator` tracks active ports in thread-safe collections and verifies loopback bind availability before returning port pairs.

---

## 4. Concurrency Management
- **Global Semaphore**: Limits total concurrent test cores (default: 8).
- **Per-Host Semaphore**: Limits concurrent connections to the same server IP/host (default: 2) to prevent self-inflicted server rate-limiting and false degraded readings.
- **Cancellation**: Linked `CancellationToken` terminates pending and in-flight probes cleanly.
