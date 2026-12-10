using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Contracts;

public sealed class AutoSelectionOptions
{
    public string? RequiredCountryCode { get; set; }
    public int MinimumCandidateConfidence { get; set; } = 25;
    public int FastCandidateBatchSize { get; set; } = 3;
    public bool AllowUnknownFallback { get; set; } = true;
    public bool ExcludeDeadFromAuto { get; set; } = true;
    public double ScoreWeight { get; set; } = 0.70;
    public double ConfidenceWeight { get; set; } = 0.30;
    public TimeSpan MaxStaleFailureAge { get; set; } = TimeSpan.FromMinutes(15);
    public TimeSpan DefaultCooldownPeriod { get; set; } = TimeSpan.FromMinutes(5);
    public IReadOnlyList<string>? PreferredCountries { get; set; }
    public IReadOnlyList<string>? ExcludedCountries { get; set; }
    public IReadOnlyList<ProxyProtocol>? PreferredProtocols { get; set; }
    public string? PreferredSubscriptionId { get; set; }
    public HashSet<string>? FavoriteNodeIds { get; set; }
    public HashSet<string>? ExcludedNodeIds { get; set; }
    public AutomationPolicy? Policy { get; set; }
}

public sealed class CandidateRankingEntry
{
    public string NodeId { get; set; } = string.Empty;
    public CandidateEligibility Eligibility { get; set; } = CandidateEligibility.Eligible;
    public int Score { get; set; }
    public int Confidence { get; set; }
    public double WeightedRankScore { get; set; }
    public string? SelectedCoreId { get; set; }
    public string FinalRankReason { get; set; } = string.Empty;
    public string? RejectedReason { get; set; }
}

public sealed class AutoSelectionResult
{
    public bool IsSuccess => SelectedNode != null;
    public ProxyNode? SelectedNode { get; set; }
    public string? SelectedCoreId { get; set; }
    public int Score { get; set; }
    public int Confidence { get; set; }
    public string Reason { get; set; } = string.Empty;
    public IReadOnlyList<CandidateRankingEntry> RankedCandidates { get; set; } = [];
    public IReadOnlyList<ProxyNode> AlternativeCandidates { get; set; } = [];
    public DateTime SelectionTimestamp { get; set; } = DateTime.UtcNow;
}

public interface IAutoNodeSelector
{
    AutoSelectionResult SelectBestNode(
        IReadOnlyList<ProxyNode> candidates,
        IReadOnlyDictionary<string, NodeHealth> healthMap,
        IReadOnlyDictionary<string, Subscription> subMap,
        AutoSelectionOptions options,
        ConnectionMode mode = ConnectionMode.SystemProxy,
        IReadOnlyDictionary<string, DateTime>? nodeCooldowns = null);

    Task<AutoSelectionResult> SelectAndVerifyCandidateAsync(
        IReadOnlyList<ProxyNode> candidates,
        IReadOnlyDictionary<string, NodeHealth> healthMap,
        IReadOnlyDictionary<string, Subscription> subMap,
        AutoSelectionOptions options,
        INodeHealthEngine healthEngine,
        CancellationToken ct = default)
        => SelectAndVerifyCandidateAsync(candidates, healthMap, subMap, options, healthEngine, ConnectionMode.SystemProxy, ct);

    Task<AutoSelectionResult> SelectAndVerifyCandidateAsync(
        IReadOnlyList<ProxyNode> candidates,
        IReadOnlyDictionary<string, NodeHealth> healthMap,
        IReadOnlyDictionary<string, Subscription> subMap,
        AutoSelectionOptions options,
        INodeHealthEngine healthEngine,
        ConnectionMode mode,
        CancellationToken ct = default);
}
