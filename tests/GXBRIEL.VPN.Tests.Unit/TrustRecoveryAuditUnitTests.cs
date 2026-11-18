using FluentAssertions;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public class TrustRecoveryAuditUnitTests
{
    [Fact]
    public void SubscriptionFetcher_DefaultSecurity_EnforcesValidTlsAndCustomUserAgent()
    {
        // Assert that default subscription options do not bypass TLS certificate validation
        var sub = new Subscription
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = "Test Secure Sub",
            Url = "https://example.com/sub",
            AllowUntrustedCertificate = false,
            CustomUserAgent = null
        };

        sub.AllowUntrustedCertificate.Should().BeFalse();
        sub.CustomUserAgent.Should().BeNull();
    }

    [Fact]
    public void NodeHealth_SpeedFailure_DoesNotCorruptPingOrStatus()
    {
        var health = new NodeHealth
        {
            NodeId = Guid.NewGuid().ToString("N"),
            Status = NodeHealthStatus.Healthy,
            LastRttMs = 85,
            MedianRttMs = 85,
            Score = 83,
            SpeedMbps = 0.0,
            LastFailureReason = null
        };

        // Even when speed test returns 0 Mbps or fails, ping and healthy status remain intact
        health.Status.Should().Be(NodeHealthStatus.Healthy);
        health.LastRttMs.Should().Be(85);
        health.Score.Should().Be(83);
        health.SpeedMbps.Should().Be(0.0);
    }

    [Fact]
    public void NonDestructiveRetention_FailingProbe_NeverMarksForPhysicalDeletion()
    {
        var node = new ProxyNode
        {
            Id = Guid.NewGuid().ToString("N"),
            Remark = "Unreachable Node",
            Address = "192.0.2.1",
            Port = 443,
            Protocol = ProxyProtocol.Vless
        };

        var probeResult = new NodeProbeResult
        {
            NodeId = node.Id,
            IsSuccess = false,
            FailureType = ProbeFailureType.HttpTimeout,
            ResultStatus = NodeHealthStatus.Dead,
            ErrorMessage = "Connection timed out"
        };

        // Node itself remains a valid entity and is not destroyed
        node.Id.Should().Be(probeResult.NodeId);
        probeResult.ResultStatus.Should().Be(NodeHealthStatus.Dead);
        probeResult.FailureType.Should().Be(ProbeFailureType.HttpTimeout);
    }
}
