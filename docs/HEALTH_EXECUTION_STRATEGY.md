# Health Execution Strategy: Ephemeral Isolated Cores vs Batched Multi-Outbound

## 1. Executive Architectural Decision

GXBRIEL_VPN implements **Isolated Ephemeral Core Probing** bounded by a strict Semaphore concurrency pool and Windows Job Objects with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`.

### Comparative Evaluation

| Dimension | Ephemeral Isolated Cores (Implemented) | Batched Multi-Outbound (Rejected) |
|---|---|---|
| **Fault Isolation** | Complete. If node test triggers core panic/crash, only 1 sample is affected. | Poor. A crash in 1 faulty node out of 500 kills all concurrent tests. |
| **Config Mutation** | Zero shared state. Each probe creates an isolated temp directory & ports. | High risk. Dynamic route rebuilding requires reloads or complex tag routing. |
| **Port Collision** | Atomically managed via `SafePortAllocator` dynamic loopback binding. | Static multiplexed ports prone to routing conflicts. |
| **Resource Cleanup** | Guaranteed OS-level termination via Win32 Job Objects. | Zombie sub-threads or leaking sockets inside monolithic daemon. |
| **Throughput** | High parallel dispatch (~50-100 nodes/sec with concurrency 8-16). | High initial build time; slow incremental tests. |

---

## 2. Multi-Level Probe Pipeline Architecture

Every health probe progresses deterministically through defined evaluation levels:

```
[Level 1: Baseline Internet Check]
              │
              ▼
[Level 2: Static Schema & URI Validation]
              │
              ▼
[Level 3: DNS Resolution of Host]
              │
              ▼
[Level 4: TCP Handshake Pre-check]
              │
              ▼
[Level 5: Core Launch & Local Inbound Readiness]
              │
              ▼
[Level 6: Real HTTP GET Through Proxy to Captive Target]
              │
              ▼
[Level 7: Stability Jitter & Sample Distribution]
              │
              ▼
[Level 8: Public Egress IP Discovery (Optional)]
```

### Critical Level Separation: Level 5 vs Level 6

> [!IMPORTANT]
> **Level 5 (`CoreLaunchAndLocalInbound`)** verifies that the core executable started and opened its local loopback HTTP/SOCKS listening port. It does **NOT** prove remote network proxying.
> 
> **Level 6 (`HttpThroughProxy`)** sends a real HTTP GET request (`http://cp.cloudflare.com/generate_204` or `http://www.gstatic.com/generate_204`) *through* the local proxy port to a remote endpoint and verifies HTTP status code 200/204. Only reaching Level 6 marks a node as `Healthy` or `Reachable`.

---

## 3. Concurrency, Throttling, and Host Protection

To prevent overwhelming local loopback resources or triggering target-side rate limits:
- **Global Concurrency Semaphore**: Defaults to 8 concurrent test threads (configurable up to 32).
- **Per-Host Throttling**: Max 2 concurrent tests against the same remote IP/host.
- **Port Allocation**: Dynamic ephemeral port pairs assigned from range `10000..60000` via active TCP loopback binding.
- **Job Object Sandbox**: Every spawned core process is registered in a Win32 Job Object configured with `KILL_ON_JOB_CLOSE`, ensuring zero orphan processes even on unexpected application crashes.
