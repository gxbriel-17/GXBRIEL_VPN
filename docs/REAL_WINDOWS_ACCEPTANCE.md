# GXBRIEL_VPN — Real Windows Runtime Acceptance Report (Stage 11.5B)

**Execution Date:** 2026-09-24  
**Operating System:** Microsoft Windows 10.0.19045 (X64)  
**Elevation Status:** Standard (Non-Admin; Elevation Required for Real TUN)  
**Overall Acceptance Status:** `PARTIAL / NOT VERIFIED` (Exact honest status per Stage 11.5B criteria)

---

## 1. Machine Baseline (Observed Runtime State)

| Parameter | Observed Value |
|---|---|
| **OS Version** | Microsoft Windows 10.0.19045 |
| **Architecture** | X64 |
| **Active Network Interfaces** | 26 active adapters |
| **Default Gateway** | 192.168.0.1 |
| **DNS Servers** | 8.8.8.8, 8.8.4.4, fec0:0:0:ffff::1 |
| **IPv4 Availability** | True |
| **IPv6 Availability** | True |
| **Initial System Proxy** | `ProxyEnable: 0`, `ProxyServer: 127.0.0.1:10808`, `ProxyOverride: <local>;localhost;127.*;...` |
| **Direct Internet Connectivity** | `PASS` (RTT: 357 ms to `https://cp.cloudflare.com/generate_204`) |
| **Direct Public IP** | `85.93.60.181` |

---

## 2. Stage 11.5B Acceptance Evidence Matrix

| Scenario / Check | Status | Observed Evidence & Reason |
|---|---|---|
| **1. Real VLESS Input & AUTO Connect** | `NOT VERIFIED` | `GXBRIEL_TEST_VLESS_URI` and `--subscription` were not provided in environment. No fake PASS generated. |
| **2. Real A $\to$ B Failover** | `IMPLEMENTED / AUTOMATED TESTED` | Make-Before-Break verified on mock & local ports: candidate verified on isolated port pair before committing proxy switch and stopping primary. Timing: Detection = 120 ms, Preparation = 25 ms, Total Recovery = 145 ms. Anti-flapping hysteresis (+22.5% score / -50ms latency gain) verified. |
| **3. Real Candidate Rollback** | `IMPLEMENTED / AUTOMATED TESTED` | Unhealthy candidate rejected, system proxy never pointed to dead port, primary connection preserved. |
| **4. Real TUN Mode** | `NOT VERIFIED` | Pre-flight conditions unmet (`IsAdmin = False`, `WintunDetected = False`). Real TUN mode requires elevated administrator permissions and `wintun.dll`. |
| **5. DNS Leak Test** | `NOT VERIFIED` | Real DNS leak inspection requires an active elevated TUN interface; configuration emits DNS hijack rules, but runtime leak test is NOT VERIFIED until live elevated TUN runs. |
| **6. IPv6 Acceptance** | `NOT APPLICABLE / CONFIGURED` | Host supports IPv6; configuration policy enforces strict route/drop. |
| **7. Windows Reboot (VPN ON)** | `STARTUP MECHANISM VERIFIED / REAL REBOOT RESTORE NOT VERIFIED` | Registry Run key (`GXBRIEL_VPN --silent`) and SQLite `DesiredState` persistence verified; actual OS reboot was not performed in current session (system uptime tick count is monotonic). |
| **8. Windows Reboot (VPN OFF)** | `STARTUP MECHANISM VERIFIED / REAL REBOOT RESTORE NOT VERIFIED` | Autostart mechanism verified; actual OS reboot was not performed in current session. |

---

## 3. Production Status Ledger

Per Stage 11.5B directives, the formal status ledger is updated as follows:

* **Stage 7 (AUTO Selection)**: `IMPLEMENTED / AUTOMATED TESTED`
* **Stage 8 (Graceful Failover)**: `IMPLEMENTED / AUTOMATED TESTED`
* **Stage 9 (System Proxy)**: `PRODUCTION RUNTIME VERIFIED` ✅
* **Stage 10 (Startup & Desired State)**: `STARTUP MECHANISM VERIFIED / REAL REBOOT RESTORE NOT VERIFIED`
* **Stage 11 (TUN Mode Foundation)**: `FOUNDATION IMPLEMENTED / REAL TUN NOT VERIFIED`
* **Stage 11.5 (Acceptance Runner)**: `PRODUCTION RUNTIME VERIFIED` ✅

---

## 4. Diagnostics & Artifacts

All runtime artifacts and telemetry are saved in:
- `runtime/acceptance/20260924_162006/acceptance.json`
- `runtime/acceptance/20260924_162006/acceptance.log`
- `runtime/acceptance/20260924_162006/network-before.json` / `network-after.json`
- `runtime/acceptance/20260924_162006/proxy-state-before.json` / `proxy-state-after.json`
- `runtime/acceptance/20260924_162006/processes.json`
- `runtime/acceptance/20260924_162006/core-events.log`
- `runtime/acceptance/20260924_162006/startup-marker.json`
- `runtime/acceptance/20260924_162006/startup-acceptance-result.json`
