using GXBRIEL.VPN.Application.Automation;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public class QuarantineUnitTests
{
    private sealed class InMemoryQuarantineRepository : INodeQuarantineRepository
    {
        private readonly Dictionary<string, NodeQuarantine> _items = new();

        public Task<NodeQuarantine?> GetActiveQuarantineAsync(string nodeId, CancellationToken ct = default)
        {
            if (_items.TryGetValue(nodeId, out var q) && q.IsActive)
                return Task.FromResult<NodeQuarantine?>(q);
            return Task.FromResult<NodeQuarantine?>(null);
        }

        public Task<IReadOnlyList<NodeQuarantine>> GetActiveQuarantinesAsync(CancellationToken ct = default)
        {
            var active = _items.Values.Where(x => x.IsActive).ToList();
            return Task.FromResult<IReadOnlyList<NodeQuarantine>>(active);
        }

        public Task SaveQuarantineAsync(NodeQuarantine quarantine, CancellationToken ct = default)
        {
            _items[quarantine.NodeId] = quarantine;
            return Task.CompletedTask;
        }

        public Task DeactivateQuarantineAsync(string nodeId, CancellationToken ct = default)
        {
            if (_items.TryGetValue(nodeId, out var q))
            {
                q.IsActive = false;
            }
            return Task.CompletedTask;
        }

        public Task<int> PruneExpiredQuarantinesAsync(DateTime cutoff, CancellationToken ct = default)
        {
            var keys = _items.Where(x => x.Value.ExpiresAt < cutoff && !x.Value.IsActive).Select(x => x.Key).ToList();
            foreach (var k in keys) _items.Remove(k);
            return Task.FromResult(keys.Count);
        }
    }

    [Fact]
    public async Task TransientFailure_ScalesCooldownExponentially()
    {
        var repo = new InMemoryQuarantineRepository();
        var service = new NodeQuarantineService(repo, NullLogger<NodeQuarantineService>.Instance);

        const string nodeId = "node-1";

        // Failure 1 -> 1 min
        var q1 = await service.RecordFailureAsync(nodeId, ProbeFailureType.HttpTimeout, "timeout");
        Assert.NotNull(q1);
        Assert.Equal(1, q1.FailureCount);
        Assert.True(q1.ExpiresAt > DateTime.UtcNow.AddSeconds(50));
        Assert.True(q1.ExpiresAt <= DateTime.UtcNow.AddMinutes(2));

        // Failure 2 -> 5 min
        var q2 = await service.RecordFailureAsync(nodeId, ProbeFailureType.HttpTimeout, "timeout");
        Assert.NotNull(q2);
        Assert.Equal(2, q2.FailureCount);
        Assert.True(q2.ExpiresAt > DateTime.UtcNow.AddMinutes(4));

        // Failure 3 -> 15 min
        var q3 = await service.RecordFailureAsync(nodeId, ProbeFailureType.HttpTimeout, "timeout");
        Assert.NotNull(q3);
        Assert.Equal(3, q3.FailureCount);
        Assert.True(q3.ExpiresAt > DateTime.UtcNow.AddMinutes(14));

        // Failure 4+ -> 1 hour
        var q4 = await service.RecordFailureAsync(nodeId, ProbeFailureType.HttpTimeout, "timeout");
        Assert.NotNull(q4);
        Assert.Equal(4, q4.FailureCount);
        Assert.True(q4.ExpiresAt > DateTime.UtcNow.AddMinutes(55));
    }

    [Fact]
    public async Task AuthenticationFailure_ImmediatelyGets2HourCooldown()
    {
        var repo = new InMemoryQuarantineRepository();
        var service = new NodeQuarantineService(repo, NullLogger<NodeQuarantineService>.Instance);

        var q = await service.RecordFailureAsync("node-auth", ProbeFailureType.AuthenticationFailure, "bad auth");
        Assert.NotNull(q);
        Assert.True(q.ExpiresAt > DateTime.UtcNow.AddHours(1.9));
        Assert.Contains("ошибка авторизации", q.Reason);
    }

    [Fact]
    public async Task LocalBaselineOrCancelledFailures_DoNotTriggerQuarantine()
    {
        var repo = new InMemoryQuarantineRepository();
        var service = new NodeQuarantineService(repo, NullLogger<NodeQuarantineService>.Instance);

        var q1 = await service.RecordFailureAsync("node-base", ProbeFailureType.BaselineUnavailable, "no internet");
        Assert.Null(q1);
        Assert.False(await service.IsQuarantinedAsync("node-base"));

        var q2 = await service.RecordFailureAsync("node-dns", ProbeFailureType.LocalDnsUnavailable, "dns down");
        Assert.Null(q2);
        Assert.False(await service.IsQuarantinedAsync("node-dns"));

        var q3 = await service.RecordFailureAsync("node-cancel", ProbeFailureType.Cancelled, "user cancel");
        Assert.Null(q3);
        Assert.False(await service.IsQuarantinedAsync("node-cancel"));
    }

    [Fact]
    public async Task Success_RehabilitatesNodeImmediately()
    {
        var repo = new InMemoryQuarantineRepository();
        var service = new NodeQuarantineService(repo, NullLogger<NodeQuarantineService>.Instance);

        const string nodeId = "node-rehab";
        await service.RecordFailureAsync(nodeId, ProbeFailureType.RealityHandshakeFailure, "handshake fail");
        Assert.True(await service.IsQuarantinedAsync(nodeId));

        await service.RecordSuccessAsync(nodeId);
        Assert.False(await service.IsQuarantinedAsync(nodeId));
    }

    [Fact]
    public void AutoNodeSelector_RespectsDeadQuarantine_EvenForFavorites()
    {
        var favDead = new ProxyNode
        {
            Id = "fav-dead",
            Remark = "My Favorite (Dead)",
            IsFavorite = true,
            Address = "1.2.3.4",
            Port = 443
        };

        var workingNode = new ProxyNode
        {
            Id = "working-node",
            Remark = "Working Node",
            IsFavorite = false,
            Address = "5.6.7.8",
            Port = 443
        };

        var healthMap = new Dictionary<string, NodeHealth>
        {
            ["fav-dead"] = new NodeHealth
            {
                NodeId = "fav-dead",
                Status = NodeHealthStatus.Dead,
                ConsecutiveFailures = 5,
                Score = 10,
                Confidence = 90
            },
            ["working-node"] = new NodeHealth
            {
                NodeId = "working-node",
                Status = NodeHealthStatus.Healthy,
                ConsecutiveFailures = 0,
                Score = 80,
                Confidence = 70
            }
        };

        var selector = new GXBRIEL.VPN.Application.Selection.AutoNodeSelector(new TestProtocolCompat(), new TestCoreSelection());
        var selected = selector.SelectBestNode([favDead, workingNode], healthMap, new Dictionary<string, Subscription>(), new AutoSelectionOptions
        {
            Policy = AutomationPolicyFactory.CreateBalancedPolicy()
        });

        Assert.True(selected.IsSuccess);
        Assert.NotNull(selected.SelectedNode);
        Assert.Equal("working-node", selected.SelectedNode!.Id);
    }

    private sealed class TestProtocolCompat : IProtocolCoreCompatibilityService
    {
        public IReadOnlyList<CoreDefinition> GetCompatibleDefinitions(ProxyNode node) => new[] { new CoreDefinition { Id = "xray", DisplayName = "Xray" } };
        public IReadOnlyList<CoreDefinition> GetCompatibleDefinitions(ProxyProtocol protocol, TransportType transport, SecurityType security) => new[] { new CoreDefinition { Id = "xray", DisplayName = "Xray" } };
        public bool IsCompatible(string coreId, ProxyNode node) => true;
        public bool IsCompatible(string coreId, ProxyProtocol protocol, TransportType transport, SecurityType security) => true;
    }

    private sealed class TestCoreSelection : ICoreSelectionEngine
    {
        public CoreSelectionResult SelectCore(ProxyNode node, ConnectionMode mode, CorePreferences? preferences = null)
        {
            return new CoreSelectionResult
            {
                PreferredCore = new CoreDefinition { Id = "xray", DisplayName = "Xray", Capabilities = CoreCapabilities.SystemProxy }
            };
        }
    }
}
