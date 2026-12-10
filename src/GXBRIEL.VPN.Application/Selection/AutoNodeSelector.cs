using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Domain.Helpers;

namespace GXBRIEL.VPN.Application.Selection;

public sealed class AutoNodeSelector : IAutoNodeSelector
{
    private readonly IProtocolCoreCompatibilityService _compatibilityService;
    private readonly ICoreSelectionEngine _coreSelectionEngine;

    public AutoNodeSelector(
        IProtocolCoreCompatibilityService compatibilityService,
        ICoreSelectionEngine coreSelectionEngine)
    {
        _compatibilityService = compatibilityService;
        _coreSelectionEngine = coreSelectionEngine;
    }

    public AutoSelectionResult SelectBestNode(
        IReadOnlyList<ProxyNode> candidates,
        IReadOnlyDictionary<string, NodeHealth> healthMap,
        IReadOnlyDictionary<string, Subscription> subMap,
        AutoSelectionOptions options,
        ConnectionMode mode = ConnectionMode.SystemProxy,
        IReadOnlyDictionary<string, DateTime>? nodeCooldowns = null)
    {
        var result = new AutoSelectionResult
        {
            SelectionTimestamp = DateTime.UtcNow
        };

        if (candidates.Count == 0)
        {
            result.Reason = "No candidate nodes available.";
            return result;
        }

        var rankingEntries = new List<CandidateRankingEntry>();
        var eligibleNodes = new List<(ProxyNode Node, CandidateRankingEntry Entry)>();

        foreach (var node in candidates)
        {
            healthMap.TryGetValue(node.Id, out var health);
            var (eligibility, rejectReason) = EvaluateEligibility(node, health, subMap, options, nodeCooldowns);

            var entry = new CandidateRankingEntry
            {
                NodeId = node.Id,
                Eligibility = eligibility,
                Score = health?.Score ?? 0,
                Confidence = health?.Confidence ?? 0,
                RejectedReason = rejectReason
            };

            // Select compatible core
            var coreResult = _coreSelectionEngine.SelectCore(node, mode);
            if (!coreResult.IsSupported)
            {
                entry.Eligibility = CandidateEligibility.ExcludedIncompatibleCore;
                entry.RejectedReason = $"No compatible core: {coreResult.Reason}";
            }
            else
            {
                entry.SelectedCoreId = coreResult.PreferredCore?.Id;
            }

            if (entry.Eligibility is CandidateEligibility.Eligible or CandidateEligibility.EligibleUnknownFallback)
            {
                var weightedScore = CalculateRankScore(node, health, entry.Eligibility, options);
                entry.WeightedRankScore = weightedScore;
                entry.FinalRankReason = $"WeightedScore: {weightedScore:F1} (Score: {entry.Score}, Conf: {entry.Confidence}%, Core: {entry.SelectedCoreId})";
                eligibleNodes.Add((node, entry));
            }
            else
            {
                entry.FinalRankReason = $"Excluded: {entry.RejectedReason}";
            }

            rankingEntries.Add(entry);
        }

        result.RankedCandidates = rankingEntries.OrderByDescending(e => e.WeightedRankScore).ToList();

        if (eligibleNodes.Count == 0)
        {
            result.Reason = string.IsNullOrEmpty(options.RequiredCountryCode)
                ? "Нет доступных кандидатов для автоматического подключения."
                : $"Нет доступных серверов в выбранной стране ({options.RequiredCountryCode}).";
            return result;
        }

        // Sort eligible nodes: Tested Eligible above Unknown Fallback, then by WeightedRankScore (speed bonus is already factored inside WeightedRankScore)
        var sortedEligible = eligibleNodes
            .OrderByDescending(x => x.Entry.Eligibility == CandidateEligibility.Eligible)
            .ThenByDescending(x => x.Entry.WeightedRankScore)
            .ToList();

        var winner = sortedEligible[0];
        result.SelectedNode = winner.Node;
        result.SelectedCoreId = winner.Entry.SelectedCoreId;
        result.Score = winner.Entry.Score;
        result.Confidence = winner.Entry.Confidence;
        result.Reason = $"Selected best candidate '{winner.Node.DisplayName}' with weighted score {winner.Entry.WeightedRankScore:F1}.";
        result.AlternativeCandidates = sortedEligible.Skip(1).Take(5).Select(x => x.Node).ToList();

        return result;
    }

    public Task<AutoSelectionResult> SelectAndVerifyCandidateAsync(
        IReadOnlyList<ProxyNode> candidates,
        IReadOnlyDictionary<string, NodeHealth> healthMap,
        IReadOnlyDictionary<string, Subscription> subMap,
        AutoSelectionOptions options,
        INodeHealthEngine healthEngine,
        CancellationToken ct = default)
        => SelectAndVerifyCandidateAsync(candidates, healthMap, subMap, options, healthEngine, ConnectionMode.SystemProxy, ct);

    public async Task<AutoSelectionResult> SelectAndVerifyCandidateAsync(
        IReadOnlyList<ProxyNode> candidates,
        IReadOnlyDictionary<string, NodeHealth> healthMap,
        IReadOnlyDictionary<string, Subscription> subMap,
        AutoSelectionOptions options,
        INodeHealthEngine healthEngine,
        ConnectionMode mode,
        CancellationToken ct = default)
    {
        // First attempt standard selection
        var initialResult = SelectBestNode(candidates, healthMap, subMap, options, mode);
        if (initialResult.IsSuccess && initialResult.SelectedNode != null &&
            initialResult.RankedCandidates.Any(c => c.Eligibility == CandidateEligibility.Eligible))
        {
            var topHealth = healthMap.TryGetValue(initialResult.SelectedNode.Id, out var h) ? h : null;
            var isFreshHealthy = topHealth != null && topHealth.Status == NodeHealthStatus.Healthy &&
                topHealth.LastSuccessAt.HasValue && DateTime.UtcNow - topHealth.LastSuccessAt.Value <= TimeSpan.FromHours(6);
            if (isFreshHealthy || options.Policy?.Preset == AutomationPreset.Manual)
            {
                return initialResult;
            }
        }

        // Fast First-Connection Strategy:
        // If 0 tested nodes exist or top candidates are stale/degraded, take a small promising batch and test them JIT
        var eligibleIds = initialResult.RankedCandidates
            .Where(c => c.Eligibility is CandidateEligibility.Eligible or CandidateEligibility.EligibleUnknownFallback)
            .Select(c => c.NodeId).ToHashSet(StringComparer.Ordinal);
        var candidatesById = candidates.GroupBy(n => n.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var promisingBatch = initialResult.RankedCandidates
            .Where(entry => eligibleIds.Contains(entry.NodeId) && candidatesById.ContainsKey(entry.NodeId))
            .Select(entry => candidatesById[entry.NodeId])
            .Take(Math.Clamp(options.FastCandidateBatchSize, 1, 3))
            .ToList();

        if (promisingBatch.Count == 0)
        {
            return initialResult;
        }

        var testOptions = new HealthTestOptions
        {
            Mode = HealthTestMode.Quick,
            Concurrency = Math.Min(4, Math.Max(1, promisingBatch.Count)),
            TimeoutSeconds = 10
        };

        var probeResults = new System.Collections.Concurrent.ConcurrentDictionary<string, NodeProbeResult>();
        Action<NodeProbeResult> onTested = probe =>
        {
            if (!string.IsNullOrEmpty(probe.NodeId))
            {
                probeResults[probe.NodeId] = probe;
            }
        };

        healthEngine.NodeTested += onTested;
        HealthTestSession session;
        try
        {
            session = await healthEngine.RunTestAsync(promisingBatch, testOptions, ct);
        }
        catch (InvalidOperationException)
        {
            // Another background/manual health session is already running; return cached selection cleanly
            return initialResult;
        }
        finally
        {
            healthEngine.NodeTested -= onTested;
        }

        // Re-run selection with updated health
        // Re-run selection with updated health map merging fresh JIT probe results
        var updatedHealthMap = new Dictionary<string, NodeHealth>(healthMap);
        foreach (var (nodeId, probe) in probeResults)
        {
            var existing = updatedHealthMap.TryGetValue(nodeId, out var h) ? h : new NodeHealth { NodeId = nodeId };
            var newHealth = new NodeHealth
            {
                NodeId = nodeId,
                Status = probe.IsSuccess ? NodeHealthStatus.Healthy : NodeHealthStatus.Dead,
                LastTestedAt = probe.Timestamp,
                LastSuccessAt = probe.IsSuccess ? probe.Timestamp : existing.LastSuccessAt,
                LastFailureAt = !probe.IsSuccess ? probe.Timestamp : existing.LastFailureAt,
                LastFailureReason = probe.ErrorMessage,
                LastFailureType = probe.FailureType,
                LastLevelReached = probe.LevelReached,
                SuccessCount = existing.SuccessCount + (probe.IsSuccess ? 1 : 0),
                FailureCount = existing.FailureCount + (probe.IsSuccess ? 0 : 1),
                ConsecutiveSuccesses = probe.IsSuccess ? existing.ConsecutiveSuccesses + 1 : 0,
                ConsecutiveFailures = probe.IsSuccess ? 0 : existing.ConsecutiveFailures + 1,
                LastRttMs = probe.TotalLatencyMs,
                MedianRttMs = probe.TotalLatencyMs,
                P95RttMs = probe.TotalLatencyMs,
                Score = probe.IsSuccess ? (int)Math.Clamp(100.0 - (probe.TotalLatencyMs / 20.0), 10.0, 100.0) : 0,
                Confidence = probe.IsSuccess ? 70 : 10,
                SampleCount = existing.SampleCount + 1
            };
            updatedHealthMap[nodeId] = newHealth;
        }

        var reResult = SelectBestNode(candidates, updatedHealthMap, subMap, options, mode);
        if (reResult.IsSuccess)
        {
            reResult.Reason = $"JIT verified {session.CompletedNodes} candidate nodes. Selected best verified candidate '{reResult.SelectedNode?.DisplayName}'.";
        }

        return reResult;
    }

    private static (CandidateEligibility Eligibility, string? Reason) EvaluateEligibility(
        ProxyNode node,
        NodeHealth? health,
        IReadOnlyDictionary<string, Subscription> subMap,
        AutoSelectionOptions options,
        IReadOnlyDictionary<string, DateTime>? nodeCooldowns)
    {
        if (!NodeCountry.Matches(node, options.RequiredCountryCode))
            return (CandidateEligibility.ExcludedCountryFilter, $"Required country: {options.RequiredCountryCode}.");

        if (node.IsExcluded || (options.ExcludedNodeIds != null && options.ExcludedNodeIds.Contains(node.Id)))
        {
            return (CandidateEligibility.ExcludedUserExcluded, "Node is explicitly excluded by user.");
        }

        if (!string.IsNullOrEmpty(node.SubscriptionId) && subMap.TryGetValue(node.SubscriptionId, out var sub) && !sub.Enabled)
        {
            return (CandidateEligibility.ExcludedDisabledSubscription, "Parent subscription is disabled.");
        }

        if (!string.IsNullOrEmpty(node.CountryCode) && options.ExcludedCountries != null && options.ExcludedCountries.Contains(node.CountryCode, StringComparer.OrdinalIgnoreCase))
        {
            return (CandidateEligibility.ExcludedCountryFilter, $"Country '{node.CountryCode}' is in excluded list.");
        }

        if (nodeCooldowns != null && nodeCooldowns.TryGetValue(node.Id, out var cooldownExpires) && cooldownExpires > DateTime.UtcNow)
        {
            var remaining = cooldownExpires - DateTime.UtcNow;
            return (CandidateEligibility.ExcludedCooldown, $"Node is in cooldown for {remaining.TotalSeconds:F0}s.");
        }

        if (health != null)
        {
            if (health.Status == NodeHealthStatus.Unsupported)
            {
                return (CandidateEligibility.ExcludedUnsupported, "Node protocol or configuration is unsupported.");
            }

            var failedPayloadTest = health.SpeedMbps == 0.0 &&
                health.LastFailureReason?.Contains("0 Mbps", StringComparison.OrdinalIgnoreCase) == true;
            var isDead = health.Status == NodeHealthStatus.Dead || health.ConsecutiveFailures >= 3 || failedPayloadTest;
            if (isDead)
            {
                var failureAt = health.LastFailureAt ?? health.LastTestedAt;
                var staleAfter = options.MaxStaleFailureAge < TimeSpan.Zero ? TimeSpan.Zero : options.MaxStaleFailureAge;
                var isStale = failureAt.HasValue && failureAt.Value <= DateTime.UtcNow - staleAfter;

                if (options.ExcludeDeadFromAuto && !isStale)
                    return (CandidateEligibility.ExcludedDead, $"Node is Dead ({health.ConsecutiveFailures} consecutive failures).");

                var reason = failedPayloadTest
                    ? "Stale 0 Mbps result will be revalidated through a real tunnel."
                    : "Stale Dead health will be revalidated through a real tunnel.";
                return (CandidateEligibility.EligibleUnknownFallback, reason);
            }

            if (options.Policy != null && health.Score < options.Policy.MinScoreRequirement && health.Status != NodeHealthStatus.Unknown)
            {
                return (CandidateEligibility.ExcludedDead, $"Score {health.Score} is below policy minimum requirement {options.Policy.MinScoreRequirement}.");
            }

            if (health.LastFailureAt.HasValue && health.LastFailureAt.Value > DateTime.UtcNow - options.MaxStaleFailureAge && health.ConsecutiveFailures >= 2)
            {
                return (CandidateEligibility.ExcludedStaleFailure, "Node experienced recent repeated failures.");
            }
        }

        var allowUnknown = options.Policy?.AllowUnknownFallback ?? options.AllowUnknownFallback;
        if (health == null || health.Status == NodeHealthStatus.Unknown)
        {
            if (allowUnknown)
            {
                return (CandidateEligibility.EligibleUnknownFallback, "Node is untested (Unknown fallback).");
            }
            return (CandidateEligibility.ExcludedDead, "Node is untested and unknown fallback is disabled.");
        }

        return (CandidateEligibility.Eligible, null);
    }

    private static double CalculateRankScore(
        ProxyNode node,
        NodeHealth? health,
        CandidateEligibility eligibility,
        AutoSelectionOptions options)
    {
        var policy = options.Policy;
        double baseScore;

        if (eligibility == CandidateEligibility.EligibleUnknownFallback || health == null)
        {
            baseScore = 20.0; // Untested baseline
        }
        else
        {
            var latencyDerivedScore = health.LastRttMs > 0
                ? (int)Math.Clamp(100.0 - (health.LastRttMs / 10.0), 10.0, 100.0)
                : health.MedianRttMs > 0
                    ? (int)Math.Clamp(100.0 - (health.MedianRttMs / 10.0), 10.0, 100.0)
                    : 0;
            var score = health.Score > 0 ? health.Score : latencyDerivedScore;
            if (score <= 0 && health.Status == NodeHealthStatus.Healthy)
            {
                score = 60;
            }

            var conf = health.Confidence > 0 ? health.Confidence : (health.Status == NodeHealthStatus.Healthy ? 35 : 0);
            var minConf = policy?.MinConfidenceRequirement ?? options.MinimumCandidateConfidence;

            var confidenceFactor = conf >= minConf
                ? 1.0
                : (double)conf / Math.Max(1, minConf);

            if (policy != null)
            {
                // Component-based weighting
                var latencyScore = health.MedianRttMs > 0 ? Math.Max(0.0, 100.0 - (health.MedianRttMs / 10.0)) : (double)score;
                var stabilityScore = (health.Availability24h * 100.0) - (health.ConsecutiveFailures * 15.0 * policy.StreakPenaltyMultiplier);
                stabilityScore = Math.Clamp(stabilityScore, 0.0, 100.0);

                var weighted = (latencyScore * policy.LatencyWeight) +
                               (stabilityScore * policy.StabilityWeight) +
                               (conf * policy.ConfidenceWeight);

                baseScore = weighted * confidenceFactor;
            }
            else
            {
                baseScore = ((score * options.ScoreWeight) + (conf * options.ConfidenceWeight)) * confidenceFactor;
            }

            var lastSignal = health.LastSuccessAt ?? health.LastTestedAt;
            if (lastSignal.HasValue)
            {
                var age = DateTime.UtcNow - lastSignal.Value;
                if (age <= TimeSpan.FromMinutes(30))
                {
                    baseScore += 8.0;
                }
                else if (age <= TimeSpan.FromHours(6))
                {
                    baseScore += 4.0;
                }
                else if (age > TimeSpan.FromDays(3))
                {
                    baseScore -= 12.0;
                }
                else if (age > TimeSpan.FromDays(1))
                {
                    baseScore -= 6.0;
                }
            }

            if (health.SpeedMbps >= 50)
            {
                baseScore += 25.0;
            }
            else if (health.SpeedMbps >= 20)
            {
                baseScore += 18.0;
            }
            else if (health.SpeedMbps >= 5)
            {
                baseScore += 12.0;
            }
            else if (health.SpeedMbps >= 1.0)
            {
                baseScore += 6.0;
            }
            else if (health.SpeedMbps > 0)
            {
                baseScore -= 5.0; // Extremely sluggish measured throughput (<1 Mbps) should not beat fast healthy servers
            }
        }

        // User Preference Bonuses
        if (node.IsFavorite || (options.FavoriteNodeIds != null && options.FavoriteNodeIds.Contains(node.Id)))
        {
            baseScore += 15.0;
        }

        if (!string.IsNullOrEmpty(node.CountryCode) && options.PreferredCountries != null && options.PreferredCountries.Contains(node.CountryCode, StringComparer.OrdinalIgnoreCase))
        {
            baseScore += 10.0;
        }

        if (options.PreferredProtocols != null && options.PreferredProtocols.Contains(node.Protocol))
        {
            baseScore += 5.0;
        }

        if (!string.IsNullOrEmpty(options.PreferredSubscriptionId) && node.SubscriptionId == options.PreferredSubscriptionId)
        {
            baseScore += 5.0;
        }

        return Math.Clamp(baseScore, 0.0, 150.0);
    }
}
