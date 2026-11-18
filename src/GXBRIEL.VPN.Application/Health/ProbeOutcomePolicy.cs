using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Health;

public static class ProbeOutcomePolicy
{
    public static bool IsInconclusive(ProbeFailureType failure) => failure is
        ProbeFailureType.BaselineUnavailable or
        ProbeFailureType.LocalDnsUnavailable or
        ProbeFailureType.NoCompatibleCore or
        ProbeFailureType.UnsupportedProtocol or
        ProbeFailureType.CoreConfigRejected or
        ProbeFailureType.CoreLaunchFailure or
        ProbeFailureType.CoreCrash or
        ProbeFailureType.LocalInboundFailure or
        ProbeFailureType.HealthTargetUnavailable or
        ProbeFailureType.Cancelled or
        ProbeFailureType.Unknown or
        ProbeFailureType.None;

    public static bool IsInconclusive(NodeProbeResult result) =>
        !result.IsSuccess && IsInconclusive(result.FailureType);

    public static IReadOnlyList<string> GetFailedNodeIds(IEnumerable<NodeProbeResult> results) =>
        results
            .Where(r => !string.IsNullOrWhiteSpace(r.NodeId))
            .GroupBy(r => r.NodeId, StringComparer.Ordinal)
            // Callback order is not chronological; any success protects the node.
            .Where(g => g.All(r => !r.IsSuccess && !IsInconclusive(r)))
            .Select(g => g.Key)
            .ToArray();
}
