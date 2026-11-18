# Auto Node Selection Engine (Stage 7)

## 1. Overview

The `AutoNodeSelector` implements deterministic, multi-signal candidate selection for automatic connection and failover. It decouples node health assessment from candidate ranking and enforces strict eligibility rules.

---

## 2. Eligibility Pipeline

Before any candidate is ranked by performance score, it must pass the eligibility filter:

```mermaid
flowchart TD
    Candidate[Candidate ProxyNode] --> ExcludedCheck{Explicitly Excluded?}
    ExcludedCheck -- Yes --> ExUser[ExcludedUserExcluded]
    ExcludedCheck -- No --> SubCheck{Subscription Enabled?}
    SubCheck -- No --> ExSub[ExcludedDisabledSubscription]
    SubCheck -- Yes --> CountryCheck{Country in Excluded List?}
    CountryCheck -- Yes --> ExCountry[ExcludedCountryFilter]
    CountryCheck -- No --> CooldownCheck{Active Cooldown?}
    CooldownCheck -- Yes --> ExCooldown[ExcludedCooldown]
    CooldownCheck -- No --> CoreCompatCheck{Compatible Core Available?}
    CoreCompatCheck -- No --> ExCore[ExcludedIncompatibleCore]
    CoreCompatCheck -- Yes --> HealthCheck{Health Status?}
    HealthCheck -- Dead / FailStreak >= 3 --> ExDead[ExcludedDead]
    HealthCheck -- Unsupported --> ExUnsupported[ExcludedUnsupported]
    HealthCheck -- Stale Failures --> ExStale[ExcludedStaleFailure]
    HealthCheck -- Untested (Unknown) --> FallbackCheck{Allow Unknown Fallback?}
    FallbackCheck -- Yes --> EligUnknown[EligibleUnknownFallback]
    FallbackCheck -- No --> ExDead
    HealthCheck -- Healthy / Reachable / Degraded --> Eligible[Eligible]
```

### Eligibility Categories

| Eligibility State | Action |
|---|---|
| `Eligible` | Full candidate ranking with computed Score and Confidence. |
| `EligibleUnknownFallback` | Included with baseline score (20.0), ranked below verified healthy nodes. |
| `ExcludedDisabledSubscription` | Parent subscription was disabled by user. |
| `ExcludedDead` | Node failed 3+ consecutive probes or marked Dead. |
| `ExcludedUnsupported` | Protocol or encryption not supported by available cores. |
| `ExcludedCooldown` | Temporarily backoff-quarantined due to recent connection/verification failure. |
| `ExcludedUserExcluded` | Explicitly marked excluded by user. |
| `ExcludedIncompatibleCore` | No installed core supports this transport/security mode. |
| `ExcludedCountryFilter` | Country code excluded by user preferences. |

---

## 3. Multi-Signal Ranking Algorithm

For eligible nodes, the ranking score is calculated as follows:

$$\text{BaseScore} = \left( (\text{Score} \times W_{\text{score}}) + (\text{Confidence} \times W_{\text{conf}}) \right) \times F_{\text{confidence}}$$

Where:
- $W_{\text{score}} = 0.70$ (Score weight)
- $W_{\text{conf}} = 0.30$ (Confidence weight)
- $F_{\text{confidence}} = \begin{cases} 1.0 & \text{if } \text{Confidence} \ge \text{MinConfidence} (25\%) \\ \frac{\text{Confidence}}{\text{MinConfidence}} & \text{if } \text{Confidence} < \text{MinConfidence} \end{cases}$

### User Preference Bonuses:
- **Favorite Node**: $+15.0$
- **Preferred Country**: $+10.0$
- **Preferred Protocol**: $+5.0$
- **Preferred Subscription**: $+5.0$

Final rank score is clamped between $0.0$ and $150.0$.

---

## 4. Fast First-Connection Strategy (JIT Verification)

When the application is started for the first time or all nodes are in `Unknown` state:
1. The selector identifies the top promising batch (up to `FastCandidateBatchSize`, default 10) prioritized by user favorites and preferred countries.
2. An asynchronous, high-concurrency quick test is dispatched via `INodeHealthEngine`.
3. The candidate ranking is re-evaluated immediately with the fresh probe results, allowing fast (< 2s) verified connection establishment.
