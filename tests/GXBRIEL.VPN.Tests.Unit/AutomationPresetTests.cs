using GXBRIEL.VPN.Application.Automation;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public class AutomationPresetTests
{
    [Fact]
    public void BalancedPreset_HasBalancedWeightsAndThresholds()
    {
        var policy = AutomationPolicyFactory.CreatePolicy(AutomationPreset.Balanced);

        Assert.Equal(AutomationPreset.Balanced, policy.Preset);
        Assert.Equal(0.50, policy.LatencyWeight, 2);
        Assert.Equal(0.50, policy.StabilityWeight, 2);
        Assert.Equal(0.30, policy.ConfidenceWeight, 2);
        Assert.Equal(20.0, policy.MinConfidenceRequirement, 2);
        Assert.Equal(3, policy.MaxConsecutiveFailuresBeforeFailover);
    }

    [Fact]
    public void LowestLatencyPreset_PrioritizesLatencyAndHasFastThresholds()
    {
        var policy = AutomationPolicyFactory.CreatePolicy(AutomationPreset.LowestLatency);

        Assert.Equal(AutomationPreset.LowestLatency, policy.Preset);
        Assert.Equal(0.80, policy.LatencyWeight, 2);
        Assert.Equal(0.20, policy.StabilityWeight, 2);
        Assert.Equal(30.0, policy.MinConfidenceRequirement, 2);
        Assert.Equal(2, policy.MaxConsecutiveFailuresBeforeFailover);
        Assert.Equal(60, policy.FailoverHoldDownSeconds);
    }

    [Fact]
    public void MaximumStabilityPreset_PrioritizesStabilityAndHighConfidence()
    {
        var policy = AutomationPolicyFactory.CreatePolicy(AutomationPreset.MaximumStability);

        Assert.Equal(AutomationPreset.MaximumStability, policy.Preset);
        Assert.Equal(0.20, policy.LatencyWeight, 2);
        Assert.Equal(0.80, policy.StabilityWeight, 2);
        Assert.Equal(0.50, policy.ConfidenceWeight, 2);
        Assert.Equal(50.0, policy.MinConfidenceRequirement, 2);
        Assert.Equal(4, policy.MaxConsecutiveFailuresBeforeFailover);
        Assert.Equal(30.0, policy.FailoverScoreHysteresisPercent, 2);
    }

    [Fact]
    public void ManualPreset_DisablesAutomationWeights()
    {
        var policy = AutomationPolicyFactory.CreatePolicy(AutomationPreset.Manual);

        Assert.Equal(AutomationPreset.Manual, policy.Preset);
        Assert.Equal(0.0, policy.LatencyWeight, 2);
        Assert.Equal(0.0, policy.StabilityWeight, 2);
        Assert.Equal(999, policy.MaxConsecutiveFailuresBeforeFailover);
    }

    [Fact]
    public void AutomationSettings_Normalize_EnforcesSafeBounds()
    {
        var settings = new AutomationSettings
        {
            SubscriptionUpdateIntervalMinutes = 2, // too low (< 15)
            HealthCheckIntervalMinutes = 0, // too low (< 5)
            FailureConfirmationCount = -1, // too low (< 1)
            DeadNodeRetentionDays = -5, // negative (< 0)
            CleanupIntervalHours = 0 // too low (< 1)
        };

        settings.Normalize();

        Assert.Equal(15, settings.SubscriptionUpdateIntervalMinutes);
        Assert.Equal(5, settings.HealthCheckIntervalMinutes);
        Assert.Equal(1, settings.FailureConfirmationCount);
        Assert.Equal(0, settings.DeadNodeRetentionDays);
        Assert.Equal(1, settings.CleanupIntervalHours);
    }
}
