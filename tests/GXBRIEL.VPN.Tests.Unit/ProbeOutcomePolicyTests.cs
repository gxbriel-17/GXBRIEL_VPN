using GXBRIEL.VPN.Application.Health;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Tests.Unit;

public class ProbeOutcomePolicyTests
{
    [Theory]
    [InlineData(ProbeFailureType.NoCompatibleCore)]
    [InlineData(ProbeFailureType.CoreLaunchFailure)]
    [InlineData(ProbeFailureType.CoreCrash)]
    [InlineData(ProbeFailureType.CoreConfigRejected)]
    [InlineData(ProbeFailureType.LocalInboundFailure)]
    [InlineData(ProbeFailureType.BaselineUnavailable)]
    [InlineData(ProbeFailureType.LocalDnsUnavailable)]
    [InlineData(ProbeFailureType.HealthTargetUnavailable)]
    [InlineData(ProbeFailureType.Cancelled)]
    [InlineData(ProbeFailureType.Unknown)]
    [InlineData(ProbeFailureType.UnsupportedProtocol)]
    [InlineData(ProbeFailureType.None)]
    public void LocalOrInconclusiveFailureNeverDeletesNode(ProbeFailureType failure)
    {
        Assert.Empty(ProbeOutcomePolicy.GetFailedNodeIds([Failed("keep", failure)]));
    }

    [Theory]
    [InlineData(ProbeFailureType.EndpointTimeout)]
    [InlineData(ProbeFailureType.EndpointRefused)]
    [InlineData(ProbeFailureType.AuthenticationFailure)]
    [InlineData(ProbeFailureType.HttpTimeout)]
    public void ConclusiveFailedPingIsEligibleForCleanup(ProbeFailureType failure)
    {
        Assert.Equal(["dead"], ProbeOutcomePolicy.GetFailedNodeIds([Failed("dead", failure)]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SuccessProtectsNodeRegardlessOfCallbackOrder(bool successFirst)
    {
        var success = new NodeProbeResult { NodeId = "alive", IsSuccess = true };
        var failure = Failed("alive", ProbeFailureType.HttpTimeout);
        NodeProbeResult[] results = successFirst ? [success, failure] : [failure, success];
        Assert.Empty(ProbeOutcomePolicy.GetFailedNodeIds(results));
    }

    [Fact]
    public void AmbiguousAndMissingResultsDoNotDeleteUntestedNodes()
    {
        var results = new[]
        {
            Failed("dead", ProbeFailureType.HttpTimeout),
            Failed("dead", ProbeFailureType.HttpTimeout),
            Failed("", ProbeFailureType.HttpTimeout),
            Failed("keep", ProbeFailureType.HttpTimeout),
            Failed("keep", ProbeFailureType.Cancelled)
        };
        Assert.Equal(["dead"], ProbeOutcomePolicy.GetFailedNodeIds(results));
        Assert.Empty(ProbeOutcomePolicy.GetFailedNodeIds([]));
    }

    private static NodeProbeResult Failed(string id, ProbeFailureType failure) =>
        new() { NodeId = id, IsSuccess = false, FailureType = failure };
}
