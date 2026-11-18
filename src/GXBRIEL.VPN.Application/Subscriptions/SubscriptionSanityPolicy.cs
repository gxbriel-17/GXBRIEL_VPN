using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Subscriptions;

public sealed class SubscriptionSanityOptions
{
    /// <summary>Minimum retention ratio when previous snapshot had significant nodes (default 20% / 0.20).</summary>
    public double MinRetentionRatio { get; set; } = 0.20;

    /// <summary>Minimum snapshot threshold to classify drop as massive (default 20 nodes).</summary>
    public int SignificantSnapshotThreshold { get; set; } = 20;

    /// <summary>Reject immediately if new count is zero and previous count was greater than zero (default true).</summary>
    public bool RejectZeroWhenPreviouslyNonEmpty { get; set; } = true;
}

public sealed class SubscriptionSanityPolicy : ISubscriptionSanityPolicy
{
    private readonly SubscriptionSanityOptions _options;

    public SubscriptionSanityPolicy(SubscriptionSanityOptions? options = null)
    {
        _options = options ?? new SubscriptionSanityOptions();
    }

    public (bool IsAcceptable, string? Reason) Evaluate(Subscription subscription, int newValidNodeCount)
    {
        ArgumentNullException.ThrowIfNull(subscription);

        var previousCount = subscription.LastHealthySnapshotNodeCount > 0
            ? subscription.LastHealthySnapshotNodeCount
            : subscription.LastImportedNodeCount;

        // If new count is 0 and previous count > 0, reject to protect against empty / malformed update
        if (previousCount > 0 && newValidNodeCount == 0)
        {
            return (false, $"Sanity check rejected: Previous snapshot had {previousCount} nodes, but new update parsed 0 valid nodes. Old dataset preserved.");
        }

        if (newValidNodeCount == 0)
        {
            return (false, "Subscription response contained 0 valid nodes.");
        }

        // Check for massive drop if previous count was significant
        if (_options.SignificantSnapshotThreshold > 0 && 
            previousCount >= _options.SignificantSnapshotThreshold && 
            _options.MinRetentionRatio > 0 && 
            newValidNodeCount < (int)Math.Ceiling(previousCount * _options.MinRetentionRatio))
        {
            return (false, $"Massive node count drop: previous={previousCount}, new={newValidNodeCount} (Retention ratio threshold: {_options.MinRetentionRatio:P0}). Old dataset preserved.");
        }

        return (true, null);
    }
}
