using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Health;

public sealed class HealthAggregator : IHealthAggregator
{
    public (int Median, int P95, int Jitter) CalculateLatencyMetrics(IReadOnlyList<int> latencies)
    {
        var valid = latencies.Where(l => l > 0).OrderBy(l => l).ToList();
        if (valid.Count == 0)
            return (-1, -1, -1);

        if (valid.Count == 1)
            return (valid[0], valid[0], 0);

        // Median
        int median;
        if (valid.Count % 2 == 1)
        {
            median = valid[valid.Count / 2];
        }
        else
        {
            var mid = valid.Count / 2;
            median = (valid[mid - 1] + valid[mid]) / 2;
        }

        // P95
        var p95Index = (int)Math.Ceiling(0.95 * valid.Count) - 1;
        p95Index = Math.Clamp(p95Index, 0, valid.Count - 1);
        var p95 = valid[p95Index];

        // Jitter (Mean Absolute Deviation from Mean)
        var mean = valid.Average();
        var mad = valid.Select(x => Math.Abs(x - mean)).Average();
        var jitter = (int)Math.Round(mad);

        return (median, p95, jitter);
    }

    public NodeHealth AggregateSamples(
        string nodeId,
        IReadOnlyList<NodeHealthSample> samples,
        NodeHealth? existing = null)
    {
        var health = existing ?? new NodeHealth { NodeId = nodeId };
        if (samples.Count == 0)
            return health;

        var allOrdered = samples.OrderBy(s => s.SampledAt).ToList();
        var latestObserved = allOrdered[^1];
        var ordered = allOrdered
            .Where(s => s.IsSuccess ||
                        (s.LevelReached == ProbeLevel.StaticValidation && !s.IsSuccess) ||
                        !ProbeOutcomePolicy.IsInconclusive(s.FailureType))
            .ToList();

        // A local failure (missing core, rejected config, unavailable WAN, or cancellation)
        // is useful diagnostic data, but it is not evidence that the remote node is dead.
        // Keep the last known network health while surfacing when and why the latest test ended.
        if (ordered.Count == 0)
        {
            health.LastTestedAt = latestObserved.SampledAt;
            health.LastLevelReached = latestObserved.LevelReached;
            health.LastFailureType = latestObserved.FailureType;
            if (!string.IsNullOrWhiteSpace(latestObserved.ErrorMessage))
                health.LastFailureReason = latestObserved.ErrorMessage;
            return health;
        }

        var now = DateTime.UtcNow;

        health.SampleCount = ordered.Count;
        health.SuccessCount = ordered.Count(s => s.IsSuccess);
        health.FailureCount = ordered.Count(s => !s.IsSuccess);

        // Calculate consecutive successes / failures from tail
        var consecFailures = 0;
        var consecSuccesses = 0;
        for (var i = ordered.Count - 1; i >= 0; i--)
        {
            if (ordered[i].IsSuccess)
            {
                if (consecFailures == 0) consecSuccesses++;
                else break;
            }
            else
            {
                if (consecSuccesses == 0) consecFailures++;
                else break;
            }
        }

        health.ConsecutiveFailures = consecFailures;
        health.ConsecutiveSuccesses = consecSuccesses;

        // Last sample info
        var latest = ordered[^1];
        health.LastTestedAt = latest.SampledAt;
        health.LastLevelReached = latest.LevelReached;
        health.LastFailureType = latest.FailureType;

        var lastSuccess = ordered.LastOrDefault(s => s.IsSuccess);
        if (lastSuccess != null)
        {
            health.LastSuccessAt = lastSuccess.SampledAt;
        }
        health.LastRttMs = latest.IsSuccess
            ? (latest.HttpLatencyMs > 0 ? latest.HttpLatencyMs : latest.TotalLatencyMs)
            : -1;

        var lastFailure = ordered.LastOrDefault(s => !s.IsSuccess);
        if (lastFailure != null)
        {
            health.LastFailureAt = lastFailure.SampledAt;
            health.LastFailureReason = !string.IsNullOrWhiteSpace(lastFailure.ErrorMessage)
                ? lastFailure.ErrorMessage
                : lastFailure.FailureType.ToString();
        }

        // Latency metrics from recent successful samples (up to last 30)
        var recentSuccesses = ordered.Where(s => s.IsSuccess).TakeLast(30).ToList();
        if (recentSuccesses.Count > 0)
        {
            var latencies = recentSuccesses
                .Select(s => s.HttpLatencyMs > 0 ? s.HttpLatencyMs : s.TotalLatencyMs)
                .ToList();

            var (median, p95, jitter) = CalculateLatencyMetrics(latencies);
            health.MedianRttMs = median;
            health.P95RttMs = p95;
            health.JitterMs = jitter;
        }
        else
        {
            health.MedianRttMs = -1;
            health.P95RttMs = -1;
            health.JitterMs = -1;
        }

        // Availability windows
        health.Availability1h = CalculateWindowAvailability(ordered, now.AddHours(-1));
        health.Availability24h = CalculateWindowAvailability(ordered, now.AddHours(-24));
        health.Availability7d = CalculateWindowAvailability(ordered, now.AddDays(-7));

        // Determine Status
        if (latest.LevelReached == ProbeLevel.StaticValidation && !latest.IsSuccess)
        {
            health.Status = NodeHealthStatus.Unsupported;
        }
        else if (consecFailures >= 3)
        {
            health.Status = NodeHealthStatus.Dead;
        }
        else if (consecFailures > 0)
        {
            health.Status = consecSuccesses > 0 ? NodeHealthStatus.Degraded : NodeHealthStatus.Unhealthy;
        }
        else if (latest.IsSuccess)
        {
            // Staged recovery: If node had previous failures in recent history and only 1 consecutive success,
            // place in Degraded (Probation) before promoting to Healthy after >= 2 consecutive successes.
            var hadRecentFailures = ordered.TakeLast(10).Any(s => !s.IsSuccess);
            if (hadRecentFailures && consecSuccesses < 2)
            {
                health.Status = NodeHealthStatus.Degraded;
            }
            else if (health.MedianRttMs > 800 || health.JitterMs > 150)
            {
                health.Status = NodeHealthStatus.Degraded;
            }
            else
            {
                health.Status = NodeHealthStatus.Healthy;
            }
        }
        else
        {
            health.Status = NodeHealthStatus.Unknown;
        }

        return health;
    }

    private static double CalculateWindowAvailability(IReadOnlyList<NodeHealthSample> samples, DateTime cutoff)
    {
        var windowSamples = samples.Where(s => s.SampledAt >= cutoff).ToList();
        if (windowSamples.Count == 0)
            return 0.65; // Neutral prior until tested in window

        var successes = windowSamples.Count(s => s.IsSuccess);
        return (double)successes / windowSamples.Count;
    }
}
