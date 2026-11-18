# AUTOMATION POLICY SPECIFICATION — GXBRIEL_VPN

## 1. Overview
Stage 13 establishes a unified, predictable automation policy engine in `GXBRIEL.VPN.Application.Automation`. It consolidates low-level background tasks, subscription synchronization, health probes, AUTO node selection, and automatic failover into coherent user-configurable presets.

---

## 2. Automation Presets

| Preset | Purpose | Latency Weight | Stability Weight | Confidence Threshold | Max Failures Before Switch | Failover Hysteresis |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **Balanced** *(Default)* | Optimal balance between speed, low ping, and connection stability. Recommended for general usage. | 0.50 | 0.50 | 20.0% | 3 | 20% |
| **LowestLatency** | Priority on minimum RTT and ping. Fast failover reaction for gaming/real-time traffic. | 0.80 | 0.20 | 30.0% | 2 | 10% (HoldDown: 60s) |
| **MaximumStability** | Priority on proven uptime and low failure rates. High tolerance to minor spikes. | 0.20 | 0.80 | 50.0% | 4 | 30% (HoldDown: 300s) |
| **Manual** | Full user control. Automatic selection, periodic probes, and failover disabled. | 0.00 | 0.00 | 0.0% | N/A | N/A |

---

## 3. Automation Settings Model (`AutomationSettings`)
Persisted in SQLite table `AutomationSettings` as a singleton document:

- `AutoSelectEnabled` *(bool)*: Enables automated candidate selection upon connect.
- `AutoFailoverEnabled` *(bool)*: Enables graceful background failover if active node degrades or drops.
- `BackgroundHealthEnabled` *(bool)*: Enables bounded tiered periodic health checks.
- `SubscriptionAutoUpdateEnabled` *(bool)*: Automatically refreshes active subscriptions at intervals.
- `SubscriptionUpdateIntervalMinutes` *(int, min: 15, default: 60)*.
- `TestNewNodesAfterUpdate` *(bool)*: Triggers quick health check batch immediately upon importing new nodes.
- `ExcludeDeadFromAuto` *(bool)*: Strictly excludes quarantined or dead nodes from AUTO selection.
- `DeadNodeRetentionDays` *(int, default: 7)*: Retention period before orphan nodes are eligible for cleanup.
- `HealthCheckIntervalMinutes` *(int, min: 5, default: 30)*.
- `FailureConfirmationCount` *(int, min: 1, default: 3)*.
- `Preset` *(enum: Balanced, LowestLatency, MaximumStability, Manual)*.
- `CleanupEnabled` *(bool, default: true)*.
- `CleanupIntervalHours` *(int, min: 1, default: 24)*.

---

## 4. Background Health Monitoring Strategy
To avoid network saturation and battery drain:
1. **Network-Awareness**: Probing strictly checks `IBaselineNetworkChecker.IsNetworkAvailableAsync()`. If local internet is down, probes are deferred.
2. **Scheduler Jitter**: 1–5 seconds of cryptographic jitter is added to intervals to prevent synchronized thundering herds.
3. **Tiered Sampling**:
   - High Priority: Active connecting node & newly imported nodes (bounded batch $\le 25$).
   - Warm Priority: Untested or previously healthy nodes (bounded batch $\le 15$, concurrency $\le 4$).
   - Cold/Dead: Low-frequency background rehabilitation.
