using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public class SubscriptionDiffAutomationTests
{
    [Fact]
    public void SubscriptionDiffResult_ComputesAccurateCounts()
    {
        var diff = new SubscriptionDiffResult();

        var node1 = new ProxyNode { Id = "n1", Remark = "Node 1" };
        var node2 = new ProxyNode { Id = "n2", Remark = "Node 2" };

        diff.AddedNodes.Add(node1);
        diff.RemovedNodeIds.Add("old-1");
        diff.RemovedNodeIds.Add("old-2");
        diff.ChangedNodes.Add(node2);
        diff.UnchangedCount = 10;

        Assert.Single(diff.AddedNodes);
        Assert.Equal(2, diff.RemovedNodeIds.Count);
        Assert.Single(diff.ChangedNodes);
        Assert.Equal(10, diff.UnchangedCount);
    }
}
