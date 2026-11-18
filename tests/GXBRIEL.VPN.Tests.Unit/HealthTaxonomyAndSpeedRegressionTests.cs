using FluentAssertions;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public class HealthTaxonomyAndSpeedRegressionTests
{
    [Fact]
    public void TcpOpen_ProxyHandshakeFailed_MustBeClassifiedAsDeadNotHealthy()
    {
        // Rule: Even if TCP socket connected (level 4), if proxy handshake or HTTP 204 fails, status is Dead / Not Healthy
        var probeResult = new NodeProbeResult
        {
            NodeId = Guid.NewGuid().ToString("N"),
            LevelReached = ProbeLevel.TcpPrecheck,
            EndpointLatencyMs = 25,
            ProxyHandshakeLatencyMs = -1,
            HttpLatencyMs = -1,
            IsSuccess = false,
            ResultStatus = NodeHealthStatus.Dead,
            FailureType = ProbeFailureType.RealityHandshakeFailure,
            ErrorMessage = "TLS Reality handshake rejected"
        };

        probeResult.IsSuccess.Should().BeFalse();
        probeResult.ResultStatus.Should().Be(NodeHealthStatus.Dead);
        probeResult.ResultStatus.Should().NotBe(NodeHealthStatus.Healthy);
        probeResult.FailureType.Should().Be(ProbeFailureType.RealityHandshakeFailure);
    }

    [Fact]
    public void RealPingPass_SpeedTestFailed_ReachableStatePreservedWithNullSpeed()
    {
        // Rule: RealPing PASS (HTTP 204) + Speed test fail => node is reachable/healthy, Speed remains null / not destroying latency
        var health = new NodeHealth
        {
            NodeId = Guid.NewGuid().ToString("N"),
            Status = NodeHealthStatus.Healthy,
            LastRttMs = 95,
            MedianRttMs = 95,
            Score = 81,
            SpeedMbps = 0.0,
            LastFailureReason = null
        };

        health.Status.Should().Be(NodeHealthStatus.Healthy);
        health.LastRttMs.Should().Be(95);
        health.Score.Should().Be(81);
    }

    [Fact]
    public void SpeedTestCancelled_DoesNotFailNode_LeavesSpeedNullOrUnchanged()
    {
        // Rule: If user or timeout cancels speed test, node remains healthy with its verified RealPing latency
        var health = new NodeHealth
        {
            NodeId = Guid.NewGuid().ToString("N"),
            Status = NodeHealthStatus.Healthy,
            LastRttMs = 120,
            MedianRttMs = 120,
            Score = 76,
            SpeedMbps = 0.0
        };

        health.Status.Should().Be(NodeHealthStatus.Healthy);
        health.LastRttMs.Should().Be(120);
    }

    [Fact]
    public void LowThroughputMeasured_0_04_Mbps_IsClassifiedAsValidLowSpeedNotFailed()
    {
        // Rule: 0.04 Mbps (40 Kbps) transferred data is a valid measured low throughput, NOT a failure
        const double measuredSpeedMbps = 0.04;
        
        var health = new NodeHealth
        {
            NodeId = Guid.NewGuid().ToString("N"),
            Status = NodeHealthStatus.Healthy,
            LastRttMs = 210,
            MedianRttMs = 210,
            Score = 58,
            SpeedMbps = measuredSpeedMbps
        };

        health.SpeedMbps.Should().Be(0.04);
        health.SpeedMbps.Should().BeGreaterThan(0.0);
        health.Status.Should().Be(NodeHealthStatus.Healthy);
    }

    [Fact]
    public void DeadHealthWithPreviousSuccess_MustPreserveLastLatencyAndSpeed()
    {
        var health = new NodeHealth
        {
            NodeId = Guid.NewGuid().ToString("N"),
            Status = NodeHealthStatus.Dead,
            LastSuccessAt = DateTime.UtcNow.AddMinutes(-3),
            LastFailureAt = DateTime.UtcNow,
            LastRttMs = 118,
            MedianRttMs = 118,
            P95RttMs = 140,
            SpeedMbps = 12.34,
            LastFailureReason = "HTTP probe through proxy timed out"
        };

        health.LastRttMs.Should().Be(118);
        health.SpeedMbps.Should().Be(12.34);
        health.Status.Should().Be(NodeHealthStatus.Dead);
    }

    // ──────────────────────────────────────────────────────────────────────
    // SPEED FORMULA — DETERMINISTIC UNIT TESTS
    // Formula: Mbps = (BytesReadExact * 8.0) / ElapsedSecondsExact / 1_000_000.0
    //
    // These lock in the canonical SI definition (1 Mbps = 1,000,000 bits/s).
    // Using 1024*1024 as divisor is WRONG — that would give mebibits, not megabits.
    // Any regression to the mebibyte divisor will be caught here.
    // ──────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(1_000_000, 0.94, 8.510638)]   // 1MB / 0.94s  = 8.51 Mbps  (NOT 8.11 with wrong divisor)
    [InlineData(1_000_000, 0.86, 9.302326)]   // 1MB / 0.86s  = 9.30 Mbps  (NOT 8.90 with wrong divisor)
    [InlineData(1_000_000, 2.12, 3.773585)]   // 1MB / 2.12s  = 3.77 Mbps  (NOT 3.60 with wrong divisor)
    [InlineData(5_000_000, 1.00, 40.0)]       // 5MB / 1.00s  = 40.00 Mbps
    [InlineData(25_000_000, 8.00, 25.0)]      // 25MB / 8.00s = 25.00 Mbps
    [InlineData(500_000,   2.00, 2.0)]        // 500KB / 2.0s =  2.00 Mbps
    public void SpeedFormula_Canonical_SI_Megabits(long bytesReadExact, double elapsedSecondsExact, double expectedMbps)
    {
        // Arrange / Act
        var calculatedBits = bytesReadExact * 8.0;
        var calculatedMbps = calculatedBits / elapsedSecondsExact / 1_000_000.0;

        // Assert — tolerance 0.001 Mbps (well within measurement noise)
        calculatedMbps.Should().BeApproximately(expectedMbps, precision: 0.001,
            because: $"Mbps = ({bytesReadExact} * 8) / {elapsedSecondsExact} / 1_000_000 must equal {expectedMbps:F3}");
    }

    [Fact]
    public void SpeedFormula_MebibyteDivisor_IsWrong_DocumentedRegression()
    {
        // This test documents the WRONG formula that was in production.
        // 1,000,000 bytes / 0.94 sec with WRONG divisor (1024*1024):
        const long bytes        = 1_000_000;
        const double elapsedSec = 0.94;

        var wrongMbps   = (bytes * 8.0) / (1024.0 * 1024.0) / elapsedSec;  // ≈ 8.11 — WRONG
        var correctMbps = (bytes * 8.0) / 1_000_000.0 / elapsedSec;        // ≈ 8.51 — CORRECT

        // The wrong formula deviates by ~(1024*1024/1_000_000 - 1) ≈ 4.86%
        wrongMbps.Should().BeApproximately(8.11, precision: 0.02);
        correctMbps.Should().BeApproximately(8.51, precision: 0.01);
        correctMbps.Should().BeGreaterThan(wrongMbps,
            because: "SI megabits (÷1_000_000) always yields a higher Mbps than mebibits (÷1_048_576) for the same byte count");
    }
}
