# Connection Coordinator (Stage 8)

## 1. Overview

The `ConnectionCoordinator` is the central operational state machine of GXBRIEL_VPN. It governs core lifecycle management, Windows routing integration, candidate connection budgets, and active connection monitoring.

---

## 2. State Machine Specification

```mermaid
stateDiagram-v2
    [*] --> Disconnected
    Disconnected --> WaitingForNetwork: Baseline Offline
    Disconnected --> SelectingCandidate: Connect Request
    WaitingForNetwork --> SelectingCandidate: Baseline Restored
    SelectingCandidate --> Connecting: Candidate Chosen
    SelectingCandidate --> Error: No Candidates / Selection Failed
    Connecting --> Connected: Verification Passed (HTTP 200/204)
    Connecting --> SelectingCandidate: Candidate Failed (Budget Remaining)
    Connecting --> Error: All Candidates Failed
    Connected --> Degraded: Latency Spike / Single Failure
    Connected --> FailingOver: Consecutive Failures / Crash
    Degraded --> Connected: Latency Normalizes
    Degraded --> FailingOver: Threshold Reached
    FailingOver --> Connected: Failover Success (Make-Before-Break)
    FailingOver --> Connected: Failover Rollback (Keep Old Active)
    FailingOver --> Error: Both Old & New Core Dead
    Connected --> Stopping: Disconnect Request
    Stopping --> Disconnected: Clean Shutdown
    Error --> Disconnected: Reset / User Action
```

---

## 3. Attempt Budget & Candidate Sequencing

When initiating a connection or performing failover:
1. Up to `MaxCandidatesPerAttempt` (default 3) candidates are queued in ranked order.
2. For each candidate:
   - Dynamic port pair is allocated (`IPortAllocator`).
   - Isolated ephemeral working directory created.
   - Core configuration generated and validated (`adapter.ValidateConfigAsync`).
   - Core launched under Win32 Job Object sandbox.
   - Verification HTTP GET dispatched through local proxy port (timeout 6s).
3. If candidate succeeds $\to$ transition to `Connected`.
4. If candidate fails $\to$ clean up candidate resources immediately, record failure in SQLite, apply cooldown, and attempt next queued candidate.

---

## 4. Active Connection Monitoring

The `ActiveConnectionMonitor` runs a periodic lightweight probe:
- **Interval**: 25 seconds (default).
- **Target**: Captive portal 204 endpoint.
- **Metrics**: Records latency samples and detects failures.
- **Degradation Detection**: 2 consecutive probe failures trigger failover coordination.
