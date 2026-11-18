# Stage 6: Deterministic Scoring Model Specification

## 1. Core Principles
The scoring engine separates the **Score (0–100)** (which represents node quality) from the **Confidence (0–100)** (which represents statistical evidence reliability and freshness).

---

## 2. Score Formulation
Score is computed as a weighted sum of 5 deterministic components:

$$\text{Score} = \text{Clamp}_{0}^{100}\Big(\text{Avail}_{35} + \text{Lat}_{30} + \text{Jitter}_{15} + \text{Streak}_{10} + \text{Fresh}_{10}\Big)$$

### Components Breakdown:
1. **Availability (35 points)**:
   $$\text{Avail}_{35} = 35.0 \times \text{Availability24h}$$
   Where $\text{Availability24h} = \frac{\text{Successful Probes in 24h}}{\text{Total Probes in 24h}}$.

2. **Latency (30 points)**:
   Piecewise continuous function based on median HTTP latency:
   $$\text{Lat}_{30} = 30.0 \times f_{\text{lat}}(\text{MedianRttMs})$$
   $$f_{\text{lat}}(L) = \begin{cases} 
   1.00 & L \le 60\text{ ms} \\
   1.00 - \frac{L - 60}{90} \times 0.15 & 60 < L \le 150\text{ ms} \\
   0.85 - \frac{L - 150}{250} \times 0.35 & 150 < L \le 400\text{ ms} \\
   0.50 - \frac{L - 400}{600} \times 0.35 & 400 < L \le 1000\text{ ms} \\
   0.15 - \frac{L - 1000}{1000} \times 0.15 & 1000 < L \le 2000\text{ ms} \\
   0.00 & L > 2000\text{ ms} \text{ or } L \le 0
   \end{cases}$$

3. **Jitter (15 points)**:
   $$\text{Jitter}_{15} = 15.0 \times f_{\text{jit}}(\text{JitterMs})$$
   Where jitter is computed as Mean Absolute Deviation (MAD):
   $$f_{\text{jit}}(J) = \begin{cases}
   1.00 & J \le 15\text{ ms} \\
   1.00 - \frac{J - 15}{35} \times 0.40 & 15 < J \le 50\text{ ms} \\
   0.60 - \frac{J - 50}{100} \times 0.60 & 50 < J \le 150\text{ ms} \\
   0.00 & J > 150\text{ ms}
   \end{cases}$$

4. **Failure Streak Penalty (10 points)**:
   Consecutive failures penalize score rapidly:
   $$\text{Streak}_{10} = 10.0 \times \max\Big(0.0, 1.0 - 0.334 \times \text{ConsecutiveFailures}\Big)$$

5. **Freshness & History (10 points)**:
   $$\text{Fresh}_{10} = 10.0 \times f_{\text{fresh}}(\text{Age})$$
   $$f_{\text{fresh}}(\text{Age}) = \begin{cases}
   1.00 & \text{Age} < 30\text{ min} \\
   0.70 & 30\text{ min} \le \text{Age} < 3\text{ hours} \\
   0.30 & 3\text{ hours} \le \text{Age} < 24\text{ hours} \\
   0.00 & \text{Age} \ge 24\text{ hours}
   \end{cases}$$

### Hard Overrides:
- If `Status == Dead` or `Status == Unsupported` or `Status == Unhealthy` or `SuccessCount == 0` or `ConsecutiveFailures >= 3`:
  $$\text{Score} = 0$$

---

## 3. Confidence Formulation (0–100)
Confidence measures how trustworthy the score is, combining sample volume, recency, and variance:

$$\text{Confidence} = \text{Clamp}_{0}^{100}\Big(\text{Volume}_{50} + \text{Recency}_{30} + \text{Stability}_{20}\Big)$$

1. **Volume (50 points)**:
   $$\text{Volume}_{50} = \min\left(50.0, \frac{N_{24\text{h}}}{10} \times 50.0\right)$$
2. **Recency (30 points)**:
   - $< 15\text{ min} \implies 30\text{ pts}$
   - $< 1\text{ hour} \implies 25\text{ pts}$
   - $< 6\text{ hours} \implies 15\text{ pts}$
   - $< 24\text{ hours} \implies 5\text{ pts}$
   - $\ge 24\text{ hours} \implies 0\text{ pts}$
3. **Stability & Low Variance (20 points)**:
   - $\text{Jitter} < 30\text{ ms and ConsecFailures} == 0 \implies 20\text{ pts}$
   - $\text{Jitter} < 80\text{ ms} \implies 12\text{ pts}$
   - Other $\implies 5\text{ pts}$

---

## 4. Auditability (`NodeScoreBreakdown`)
Each scoring computation produces an auditable `NodeScoreBreakdown` model preserving exact weights and components:
- `Score` (int)
- `Confidence` (int)
- `AvailabilityScore` (double)
- `LatencyScore` (double)
- `JitterScore` (double)
- `FailurePenalty` (double)
- `FreshnessHistoryScore` (double)
- `Explanation` (string)
