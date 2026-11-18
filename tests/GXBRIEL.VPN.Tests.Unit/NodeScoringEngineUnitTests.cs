using GXBRIEL.VPN.Application.Scoring;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class NodeScoringEngineUnitTests
{
    private readonly NodeScoringEngine _engine = new();

    [Theory]
    [InlineData(0, 0.0)]
    [InlineData(50, 1.0)]
    [InlineData(60, 1.0)]
    [InlineData(105, 0.925)]
    [InlineData(150, 0.85)]
    [InlineData(275, 0.675)]
    [InlineData(400, 0.50)]
    [InlineData(700, 0.325)]
    [InlineData(1000, 0.15)]
    [InlineData(1500, 0.075)]
    [InlineData(2000, 0.0)]
    [InlineData(3000, 0.0)]
    public void CalculateLatencyFactor_MatchesPiecewiseBreakpoints(int latencyMs, double expectedFactor)
    {
        var factor = NodeScoringEngine.CalculateLatencyFactor(latencyMs);
        Assert.Equal(expectedFactor, factor, 3);
    }

    [Fact]
    public void CalculateLatencyFactor_IsStrictlyMonotonicDecreasing()
    {
        var previousFactor = 1.0;
        for (var lat = 60; lat <= 2000; lat += 25)
        {
            var factor = NodeScoringEngine.CalculateLatencyFactor(lat);
            Assert.True(factor <= previousFactor, $"Factor at {lat}ms ({factor}) should be <= previous ({previousFactor})");
            previousFactor = factor;
        }
    }

    [Theory]
    [InlineData(10, 1.0)]
    [InlineData(15, 1.0)]
    [InlineData(32, 0.81)]
    [InlineData(50, 0.60)]
    [InlineData(100, 0.30)]
    [InlineData(150, 0.0)]
    [InlineData(200, 0.0)]
    public void CalculateJitterFactor_MatchesPiecewiseBreakpoints(int jitterMs, double expectedFactor)
    {
        var factor = NodeScoringEngine.CalculateJitterFactor(jitterMs);
        Assert.Equal(expectedFactor, factor, 2);
    }

    [Fact]
    public void CalculateScore_IdealNode_ReceivesTopScore()
    {
        var node = new ProxyNode { Id = "ideal" };
        var now = DateTime.UtcNow;
        var health = new NodeHealth
        {
            NodeId = "ideal",
            Status = NodeHealthStatus.Healthy,
            Availability24h = 1.0,
            MedianRttMs = 50,
            JitterMs = 10,
            ConsecutiveFailures = 0,
            LastTestedAt = now.AddMinutes(-5),
            SampleCount = 10,
            SuccessCount = 10
        };

        var breakdown = _engine.CalculateScore(node, health, []);

        Assert.True(breakdown.Score >= 95, $"Score {breakdown.Score} should be >= 95");
        Assert.Equal(35.0, breakdown.AvailabilityScore);
        Assert.Equal(30.0, breakdown.LatencyScore);
        Assert.Equal(15.0, breakdown.JitterScore);
        Assert.Equal(10.0, breakdown.FailurePenalty);
        Assert.Equal(10.0, breakdown.FreshnessHistoryScore);
    }

    [Fact]
    public void CalculateScore_DeadOrUnsupportedNode_ReturnsStrictlyZero()
    {
        var node = new ProxyNode { Id = "dead_node" };
        var health = new NodeHealth
        {
            NodeId = "dead_node",
            Status = NodeHealthStatus.Dead,
            ConsecutiveFailures = 3,
            Availability24h = 0.0,
            MedianRttMs = 50
        };

        var breakdown = _engine.CalculateScore(node, health, []);

        Assert.Equal(0, breakdown.Score);
    }

    [Fact]
    public void CalculateConfidence_ScalesWithVolumeRecencyAndStability()
    {
        var node = new ProxyNode { Id = "conf_node" };
        var now = DateTime.UtcNow;

        // No samples -> 0 confidence
        var healthEmpty = new NodeHealth { NodeId = "conf_node", SampleCount = 0 };
        var conf0 = _engine.CalculateConfidence(healthEmpty, []);
        Assert.Equal(0, conf0);

        // 1 sample -> moderate initial confidence
        var sample1 = new NodeHealthSample { NodeId = "conf_node", SampledAt = now.AddMinutes(-5), IsSuccess = true };
        var health1 = new NodeHealth
        {
            NodeId = "conf_node",
            SampleCount = 1,
            LastTestedAt = now.AddMinutes(-5),
            JitterMs = 10
        };
        var conf1 = _engine.CalculateConfidence(health1, [sample1]);
        Assert.InRange(conf1, 30, 60);

        // 10+ samples, fresh, low jitter -> high confidence (>90%)
        var samples10 = Enumerable.Range(0, 10).Select(i => new NodeHealthSample
        {
            NodeId = "conf_node",
            SampledAt = now.AddMinutes(-i * 10),
            IsSuccess = true,
            HttpLatencyMs = 80
        }).ToList();

        var health10 = new NodeHealth
        {
            NodeId = "conf_node",
            SampleCount = 10,
            LastTestedAt = now.AddMinutes(-2),
            JitterMs = 8,
            ConsecutiveFailures = 0
        };
        var conf10 = _engine.CalculateConfidence(health10, samples10);
        Assert.True(conf10 >= 90, $"Confidence {conf10} should be >= 90");
    }
}
