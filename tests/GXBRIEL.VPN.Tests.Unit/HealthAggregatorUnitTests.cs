using GXBRIEL.VPN.Application.Health;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class HealthAggregatorUnitTests
{
    private readonly HealthAggregator _aggregator = new();

    [Fact]
    public void CalculateLatencyMetrics_EmptyList_ReturnsNegativeOnes()
    {
        var (median, p95, jitter) = _aggregator.CalculateLatencyMetrics([]);
        Assert.Equal(-1, median);
        Assert.Equal(-1, p95);
        Assert.Equal(-1, jitter);
    }

    [Fact]
    public void CalculateLatencyMetrics_SingleSample_ReturnsSameLatencyAndZeroJitter()
    {
        var (median, p95, jitter) = _aggregator.CalculateLatencyMetrics([120]);
        Assert.Equal(120, median);
        Assert.Equal(120, p95);
        Assert.Equal(0, jitter);
    }

    [Fact]
    public void CalculateLatencyMetrics_MultipleSamples_CalculatesMedianAndP95AndMadJitter()
    {
        var latencies = new List<int> { 100, 110, 120, 130, 200 };
        var (median, p95, jitter) = _aggregator.CalculateLatencyMetrics(latencies);

        Assert.Equal(120, median);
        Assert.Equal(200, p95);
        // Mean = 132. |100-132| + |110-132| + |120-132| + |130-132| + |200-132| = 32 + 22 + 12 + 2 + 68 = 136 / 5 = 27.2 -> 27
        Assert.Equal(27, jitter);
    }

    [Fact]
    public void AggregateSamples_ConsecutiveFailures_TransitionsToDeadAtThree()
    {
        var now = DateTime.UtcNow;
        var samples = new List<NodeHealthSample>
        {
            new() { NodeId = "node1", SampledAt = now.AddMinutes(-30), IsSuccess = true, HttpLatencyMs = 80 },
            new() { NodeId = "node1", SampledAt = now.AddMinutes(-20), IsSuccess = false, FailureType = ProbeFailureType.HttpTimeout },
            new() { NodeId = "node1", SampledAt = now.AddMinutes(-10), IsSuccess = false, FailureType = ProbeFailureType.HttpTimeout },
            new() { NodeId = "node1", SampledAt = now, IsSuccess = false, FailureType = ProbeFailureType.HttpTimeout }
        };

        var health = _aggregator.AggregateSamples("node1", samples);

        Assert.Equal(3, health.ConsecutiveFailures);
        Assert.Equal(0, health.ConsecutiveSuccesses);
        Assert.Equal(NodeHealthStatus.Dead, health.Status);
        Assert.Equal(4, health.SampleCount);
        Assert.Equal(1, health.SuccessCount);
        Assert.Equal(3, health.FailureCount);
    }

    [Fact]
    public void AggregateSamples_RecentSuccess_TransitionsToHealthy()
    {
        var now = DateTime.UtcNow;
        var samples = new List<NodeHealthSample>
        {
            new() { NodeId = "node2", SampledAt = now.AddMinutes(-20), IsSuccess = false, FailureType = ProbeFailureType.HttpTimeout },
            new() { NodeId = "node2", SampledAt = now.AddMinutes(-10), IsSuccess = true, HttpLatencyMs = 90, TotalLatencyMs = 110 },
            new() { NodeId = "node2", SampledAt = now, IsSuccess = true, HttpLatencyMs = 95, TotalLatencyMs = 115 }
        };

        var health = _aggregator.AggregateSamples("node2", samples);

        Assert.Equal(0, health.ConsecutiveFailures);
        Assert.Equal(2, health.ConsecutiveSuccesses);
        Assert.Equal(NodeHealthStatus.Healthy, health.Status);
        Assert.Equal(92, health.MedianRttMs);
        Assert.True(health.Availability24h > 0.6);
    }

    [Fact]
    public void AggregateSamples_StaticValidationFailure_TransitionsToUnsupported()
    {
        var now = DateTime.UtcNow;
        var samples = new List<NodeHealthSample>
        {
            new()
            {
                NodeId = "node3",
                SampledAt = now,
                IsSuccess = false,
                LevelReached = ProbeLevel.StaticValidation,
                FailureType = ProbeFailureType.UnsupportedProtocol,
                ErrorMessage = "Unsupported protocol"
            }
        };

        var health = _aggregator.AggregateSamples("node3", samples);

        Assert.Equal(NodeHealthStatus.Unsupported, health.Status);
        Assert.Equal(ProbeLevel.StaticValidation, health.LastLevelReached);
        Assert.Equal(ProbeFailureType.UnsupportedProtocol, health.LastFailureType);
    }

    [Theory]
    [InlineData(ProbeFailureType.CoreConfigRejected)]
    [InlineData(ProbeFailureType.CoreLaunchFailure)]
    [InlineData(ProbeFailureType.BaselineUnavailable)]
    [InlineData(ProbeFailureType.Cancelled)]
    public void AggregateSamples_InconclusiveFailures_PreserveLastKnownNodeHealth(ProbeFailureType failureType)
    {
        var existing = new NodeHealth
        {
            NodeId = "node-local-failure",
            Status = NodeHealthStatus.Healthy,
            Score = 81,
            SampleCount = 5,
            SuccessCount = 4,
            FailureCount = 1,
            ConsecutiveFailures = 0,
            ConsecutiveSuccesses = 2,
            LastSuccessAt = DateTime.UtcNow.AddMinutes(-2),
            MedianRttMs = 95
        };
        var sample = new NodeHealthSample
        {
            NodeId = existing.NodeId,
            SampledAt = DateTime.UtcNow,
            IsSuccess = false,
            FailureType = failureType,
            ErrorMessage = "Local test could not complete."
        };

        var health = _aggregator.AggregateSamples(existing.NodeId, [sample], existing);

        Assert.Equal(NodeHealthStatus.Healthy, health.Status);
        Assert.Equal(81, health.Score);
        Assert.Equal(5, health.SampleCount);
        Assert.Equal(1, health.FailureCount);
        Assert.Equal(0, health.ConsecutiveFailures);
        Assert.Equal(2, health.ConsecutiveSuccesses);
        Assert.Equal(sample.FailureType, health.LastFailureType);
        Assert.Equal(sample.ErrorMessage, health.LastFailureReason);
    }

    [Fact]
    public void AggregateSamples_InconclusiveFailureBetweenRemoteFailures_DoesNotCountAsNodeFailure()
    {
        var now = DateTime.UtcNow;
        var samples = new List<NodeHealthSample>
        {
            new() { NodeId = "node-mixed", SampledAt = now.AddMinutes(-4), IsSuccess = false, FailureType = ProbeFailureType.HttpTimeout },
            new() { NodeId = "node-mixed", SampledAt = now.AddMinutes(-3), IsSuccess = false, FailureType = ProbeFailureType.CoreLaunchFailure },
            new() { NodeId = "node-mixed", SampledAt = now.AddMinutes(-2), IsSuccess = false, FailureType = ProbeFailureType.HttpTimeout },
            new() { NodeId = "node-mixed", SampledAt = now, IsSuccess = false, FailureType = ProbeFailureType.HttpTimeout }
        };

        var health = _aggregator.AggregateSamples("node-mixed", samples);

        Assert.Equal(NodeHealthStatus.Dead, health.Status);
        Assert.Equal(3, health.ConsecutiveFailures);
        Assert.Equal(3, health.FailureCount);
        Assert.Equal(0, health.SuccessCount);
    }
}
