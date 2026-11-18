using FluentAssertions;
using GXBRIEL.VPN.Application.Subscriptions;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public class SubscriptionSanityPolicyTests
{
    private readonly SubscriptionSanityPolicy _policy = new(new SubscriptionSanityOptions
    {
        MinRetentionRatio = 0.20,
        SignificantSnapshotThreshold = 20,
        RejectZeroWhenPreviouslyNonEmpty = true
    });

    [Fact]
    public void Evaluate_FreshSubscription_AcceptsAnyPositiveCount()
    {
        var sub = new Subscription
        {
            LastImportedNodeCount = 0,
            LastHealthySnapshotNodeCount = 0
        };

        var (isAcceptable, reason) = _policy.Evaluate(sub, newValidNodeCount: 15);

        isAcceptable.Should().BeTrue();
        reason.Should().BeNull();
    }

    [Fact]
    public void Evaluate_PreviousHealthySnapshotDropToZero_RejectsUpdate()
    {
        var sub = new Subscription
        {
            LastImportedNodeCount = 50,
            LastHealthySnapshotNodeCount = 50
        };

        var (isAcceptable, reason) = _policy.Evaluate(sub, newValidNodeCount: 0);

        isAcceptable.Should().BeFalse();
        reason.Should().Contain("Sanity check rejected");
    }

    [Fact]
    public void Evaluate_MassiveDropBelow20Percent_RejectsUpdate()
    {
        var sub = new Subscription
        {
            LastImportedNodeCount = 100,
            LastHealthySnapshotNodeCount = 100
        };

        var (isAcceptable, reason) = _policy.Evaluate(sub, newValidNodeCount: 5);

        isAcceptable.Should().BeFalse();
        reason.Should().Contain("Massive node count drop");
    }

    [Fact]
    public void Evaluate_NormalDropWithinPolicy_AcceptsUpdate()
    {
        var sub = new Subscription
        {
            LastImportedNodeCount = 100,
            LastHealthySnapshotNodeCount = 100
        };

        var (isAcceptable, reason) = _policy.Evaluate(sub, newValidNodeCount: 92);

        isAcceptable.Should().BeTrue();
        reason.Should().BeNull();
    }
}
