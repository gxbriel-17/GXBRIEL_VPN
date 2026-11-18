using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Scoring;

public sealed class NodeScoringEngine : INodeScoringEngine
{
    public NodeScoreBreakdown CalculateScore(
        ProxyNode node,
        NodeHealth health,
        IReadOnlyList<NodeHealthSample> recentSamples)
    {
        var breakdown = new NodeScoreBreakdown
        {
            NodeId = node.Id
        };

        if (health.Status is NodeHealthStatus.Unsupported or NodeHealthStatus.Dead or NodeHealthStatus.Unhealthy
            || health.ConsecutiveFailures >= 3
            || health.SuccessCount == 0)
        {
            breakdown.Score = 0;
            breakdown.Confidence = CalculateConfidence(health, recentSamples);
            breakdown.Explanation = $"Node is {health.Status} (Successes: {health.SuccessCount}, Consecutive failures: {health.ConsecutiveFailures}).";
            return breakdown;
        }

        // 1. Availability Component (35%)
        var avail24h = Math.Clamp(health.Availability24h, 0.0, 1.0);
        breakdown.AvailabilityScore = Math.Round(35.0 * avail24h, 2);

        // 2. Latency Component (30%)
        var latFactor = CalculateLatencyFactor(health.MedianRttMs > 0 ? health.MedianRttMs : health.LastRttMs);
        breakdown.LatencyScore = Math.Round(30.0 * latFactor, 2);

        // 3. Jitter Component (15%)
        var jitterFactor = CalculateJitterFactor(health.JitterMs);
        breakdown.JitterScore = Math.Round(15.0 * jitterFactor, 2);

        // 4. Failure Streak Component (10%)
        var streakFactor = Math.Max(0.0, 1.0 - (0.334 * health.ConsecutiveFailures));
        breakdown.FailurePenalty = Math.Round(10.0 * streakFactor, 2);

        // 5. Freshness Component (10%)
        var freshFactor = CalculateFreshnessFactor(health.LastTestedAt);
        breakdown.FreshnessHistoryScore = Math.Round(10.0 * freshFactor, 2);

        // Total Score
        var totalRaw = breakdown.AvailabilityScore +
                       breakdown.LatencyScore +
                       breakdown.JitterScore +
                       breakdown.FailurePenalty +
                       breakdown.FreshnessHistoryScore;

        var score = (int)Math.Round(Math.Clamp(totalRaw, 0.0, 100.0));
        breakdown.Score = score;
        breakdown.Confidence = CalculateConfidence(health, recentSamples);

        breakdown.Explanation = $"Score: {score}/100 [Avail(35%): {breakdown.AvailabilityScore}, Lat(30%): {breakdown.LatencyScore}, Jitter(15%): {breakdown.JitterScore}, Streak(10%): {breakdown.FailurePenalty}, Fresh(10%): {breakdown.FreshnessHistoryScore}]";

        return breakdown;
    }

    public int CalculateConfidence(NodeHealth health, IReadOnlyList<NodeHealthSample> recentSamples)
    {
        if (recentSamples.Count == 0 && health.SampleCount == 0)
            return 0;

        var now = DateTime.UtcNow;
        var samples24h = recentSamples.Count > 0
            ? recentSamples.Count(s => s.SampledAt >= now.AddHours(-24))
            : Math.Min(health.SampleCount, 10);

        // Volume Factor (0-50 pts)
        var volumePts = Math.Min(50.0, (samples24h / 10.0) * 50.0);

        // Recency Factor (0-30 pts)
        double recencyPts = 0.0;
        if (health.LastTestedAt.HasValue)
        {
            var age = now - health.LastTestedAt.Value;
            if (age < TimeSpan.FromMinutes(15)) recencyPts = 30.0;
            else if (age < TimeSpan.FromHours(1)) recencyPts = 25.0;
            else if (age < TimeSpan.FromHours(6)) recencyPts = 15.0;
            else if (age < TimeSpan.FromHours(24)) recencyPts = 5.0;
        }

        // Stability / Variance Factor (0-20 pts)
        double stabilityPts = 5.0;
        if (health.JitterMs >= 0 && health.JitterMs < 30 && health.ConsecutiveFailures == 0)
        {
            stabilityPts = 20.0;
        }
        else if (health.JitterMs >= 0 && health.JitterMs < 80)
        {
            stabilityPts = 12.0;
        }

        var confidence = (int)Math.Round(Math.Clamp(volumePts + recencyPts + stabilityPts, 0.0, 100.0));
        return confidence;
    }

    public static double CalculateLatencyFactor(int latencyMs)
    {
        if (latencyMs <= 0) return 0.0;
        if (latencyMs <= 60) return 1.0;
        if (latencyMs <= 150)
        {
            // Linear from 1.0 down to 0.85
            return 1.0 - ((latencyMs - 60.0) / 90.0) * 0.15;
        }
        if (latencyMs <= 400)
        {
            // Linear from 0.85 down to 0.50
            return 0.85 - ((latencyMs - 150.0) / 250.0) * 0.35;
        }
        if (latencyMs <= 1000)
        {
            // Linear from 0.50 down to 0.15
            return 0.50 - ((latencyMs - 400.0) / 600.0) * 0.35;
        }
        if (latencyMs <= 2000)
        {
            // Linear from 0.15 down to 0.0
            return 0.15 - ((latencyMs - 1000.0) / 1000.0) * 0.15;
        }

        return 0.0;
    }

    public static double CalculateJitterFactor(int jitterMs)
    {
        if (jitterMs < 0) return 0.5; // Unknown jitter gets neutral factor
        if (jitterMs <= 15) return 1.0;
        if (jitterMs <= 50)
        {
            return 1.0 - ((jitterMs - 15.0) / 35.0) * 0.40;
        }
        if (jitterMs <= 150)
        {
            return 0.60 - ((jitterMs - 50.0) / 100.0) * 0.60;
        }

        return 0.0;
    }

    public static double CalculateFreshnessFactor(DateTime? lastTestedAt)
    {
        if (!lastTestedAt.HasValue) return 0.0;
        var age = DateTime.UtcNow - lastTestedAt.Value;
        if (age < TimeSpan.FromMinutes(30)) return 1.0;
        if (age < TimeSpan.FromHours(3)) return 0.7;
        if (age < TimeSpan.FromHours(24)) return 0.3;
        return 0.0;
    }
}
