# Graceful Auto Failover Engine (Stage 8)

## 1. Executive Principles

GXBRIEL_VPN implements **Make-Before-Break Failover** with strict anti-flapping guards, dynamic quarantine cooldowns, and automatic process crash recovery.

---

## 2. Make-Before-Break Failover Flow

To prevent connection blackouts during node transitions:

```mermaid
sequenceDiagram
    autonumber
    participant UI as UI / Application
    participant CC as ConnectionCoordinator
    participant OldCore as Active Core (Port 10808)
    participant NewCore as Candidate Core (Port 10818)
    participant SysProxy as Windows System Proxy / WinINet

    Note over CC,OldCore: Active connection degraded (2 consecutive failures)
    CC->>CC: State = FailingOver
    CC->>NewCore: Launch Candidate on separate dynamic ports
    CC->>NewCore: Verify HTTP GET through Port 10819 (HTTP 200/204)
    alt Candidate Verification Succeeded
        CC->>SysProxy: ApplyRoutingAsync(NewHttpPort, NewSocksPort)
        CC->>SysProxy: InternetSetOption (INTERNET_OPTION_SETTINGS_CHANGED)
        CC->>OldCore: Stop & Kill old process tree (Job Object Dispose)
        CC->>OldCore: Release old ports (10808, 10809)
        CC->>CC: State = Connected (Commit)
    else Candidate Verification Failed
        CC->>NewCore: Kill candidate process & release ports (10818, 10819)
        CC->>CC: Put candidate into cooldown
        Note over CC,OldCore: Rollback: Old connection remains active
        CC->>CC: Try next candidate or maintain existing connection
    end
```

---

## 3. Anti-Flapping & Hysteresis Guards

To avoid rapid, disruptive node oscillation ("flapping"):

1. **Relative Improvement Barrier**:
   Candidate node must have at least **20% higher score** than current active node score ($MinimumRelativeImprovement = 0.20$).
2. **Absolute Latency Improvement**:
   Candidate node latency must be at least **35ms lower** than current active latency ($MinimumAbsoluteImprovementMs = 35$).
3. **Minimum Confidence Requirement**:
   Candidate must possess at least **40% confidence** ($MinimumCandidateConfidence = 40$).
4. **Hold-Down Window**:
   No performance-driven switch can occur within **3 minutes** of the last successful switch ($PerformanceSwitchHoldDown = \text{3m}$).

---

## 4. Failure Cooldown Quarantines

When a node fails during verification or active proxying:
- **Authentication Failure**: 30-minute quarantine (`CooldownAuthenticationFailure`).
- **Timeout / Network Failure**: 5-minute quarantine (`CooldownTimeoutFailure`).
- **Generic / Config Failure**: 5-minute quarantine (`CooldownGenericFailure`).

---

## 5. Self-Healing Crash Recovery

If the active core process terminates unexpectedly (e.g. out-of-memory or external kill):
1. `Process.Exited` event triggers immediate crash handler.
2. If state was `Connected`, coordinator attempts **1 instant restart** of the same node configuration.
3. If restart fails within 3 seconds, coordinator triggers **AUTO Failover** to the next best eligible candidate.
4. All lifecycle transitions and crash events are recorded in SQLite (`ActiveConnectionEvent`).
