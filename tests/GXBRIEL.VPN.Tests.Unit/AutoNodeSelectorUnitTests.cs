using FluentAssertions;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Selection;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class AutoNodeSelectorUnitTests
{
    private readonly AutoNodeSelector _selector;

    public AutoNodeSelectorUnitTests()
    {
        var compatService = new TestProtocolCoreCompatibilityService();
        var coreSelectionEngine = new TestCoreSelectionEngine();
        _selector = new AutoNodeSelector(compatService, coreSelectionEngine);
    }

    [Fact]
    public void SelectBestNode_ExcludesDeadNodes()
    {
        var node1 = CreateNode("n1", "Dead Node");
        var node2 = CreateNode("n2", "Healthy Node");

        var healthMap = new Dictionary<string, NodeHealth>
        {
            ["n1"] = new() { NodeId = "n1", Status = NodeHealthStatus.Dead, ConsecutiveFailures = 3, Score = 0 },
            ["n2"] = new() { NodeId = "n2", Status = NodeHealthStatus.Healthy, Score = 85, Confidence = 90 }
        };

        var result = _selector.SelectBestNode(
            new[] { node1, node2 },
            healthMap,
            new Dictionary<string, Subscription>(),
            new AutoSelectionOptions());

        result.IsSuccess.Should().BeTrue();
        result.SelectedNode.Should().NotBeNull();
        result.SelectedNode!.Id.Should().Be("n2");
        result.RankedCandidates.First(c => c.NodeId == "n1").Eligibility.Should().Be(CandidateEligibility.ExcludedDead);
    }

    [Fact]
    public void SelectBestNode_RevalidatesStaleDeadNodeEvenWhenUnknownFallbackIsDisabled()
    {
        var staleDead = CreateNode("stale", "Stale Dead Node");
        var health = new NodeHealth
        {
            NodeId = staleDead.Id,
            Status = NodeHealthStatus.Dead,
            ConsecutiveFailures = 4,
            LastFailureAt = DateTime.UtcNow.AddMinutes(-20),
            LastTestedAt = DateTime.UtcNow.AddMinutes(-20)
        };

        var result = _selector.SelectBestNode([staleDead], new Dictionary<string, NodeHealth> { [staleDead.Id] = health },
            new Dictionary<string, Subscription>(), new AutoSelectionOptions
            {
                AllowUnknownFallback = false,
                MaxStaleFailureAge = TimeSpan.FromMinutes(15)
            });

        result.SelectedNode.Should().Be(staleDead);
        result.RankedCandidates.Single().Eligibility.Should().Be(CandidateEligibility.EligibleUnknownFallback);
    }

    [Fact]
    public void SelectBestNode_ExcludeDeadSettingIsIndependentFromUnknownFallback()
    {
        var dead = CreateNode("dead", "Recently Dead Node");
        var health = new NodeHealth
        {
            NodeId = dead.Id,
            Status = NodeHealthStatus.Dead,
            ConsecutiveFailures = 3,
            LastFailureAt = DateTime.UtcNow.AddMinutes(-1),
            LastTestedAt = DateTime.UtcNow.AddMinutes(-1)
        };

        var result = _selector.SelectBestNode([dead], new Dictionary<string, NodeHealth> { [dead.Id] = health },
            new Dictionary<string, Subscription>(), new AutoSelectionOptions
            {
                AllowUnknownFallback = false,
                ExcludeDeadFromAuto = false
            });

        result.SelectedNode.Should().Be(dead);
        result.RankedCandidates.Single().Eligibility.Should().Be(CandidateEligibility.EligibleUnknownFallback);
    }

    [Fact]
    public void SelectBestNode_DoesNotRevalidateDeadNodesDuringCooldown()
    {
        var staleDead = CreateNode("stale", "Stale Dead Node");
        var health = new NodeHealth
        {
            NodeId = staleDead.Id,
            Status = NodeHealthStatus.Dead,
            ConsecutiveFailures = 4,
            LastFailureAt = DateTime.UtcNow.AddDays(-1),
            LastTestedAt = DateTime.UtcNow.AddDays(-1)
        };

        var result = _selector.SelectBestNode([staleDead], new Dictionary<string, NodeHealth> { [staleDead.Id] = health },
            new Dictionary<string, Subscription>(), new AutoSelectionOptions
            {
                AllowUnknownFallback = false,
                MaxStaleFailureAge = TimeSpan.FromMinutes(15)
            }, nodeCooldowns: new Dictionary<string, DateTime> { [staleDead.Id] = DateTime.UtcNow.AddMinutes(2) });

        result.IsSuccess.Should().BeFalse();
        result.RankedCandidates.Single().Eligibility.Should().Be(CandidateEligibility.ExcludedCooldown);
    }

    [Fact]
    public void SelectBestNode_ExcludesUnsupportedNodes()
    {
        var node1 = CreateNode("n1", "Unsupported Node");
        var node2 = CreateNode("n2", "Healthy Node");

        var healthMap = new Dictionary<string, NodeHealth>
        {
            ["n1"] = new() { NodeId = "n1", Status = NodeHealthStatus.Unsupported, Score = 0 },
            ["n2"] = new() { NodeId = "n2", Status = NodeHealthStatus.Healthy, Score = 80, Confidence = 80 }
        };

        var result = _selector.SelectBestNode(
            new[] { node1, node2 },
            healthMap,
            new Dictionary<string, Subscription>(),
            new AutoSelectionOptions());

        result.IsSuccess.Should().BeTrue();
        result.SelectedNode!.Id.Should().Be("n2");
        result.RankedCandidates.First(c => c.NodeId == "n1").Eligibility.Should().Be(CandidateEligibility.ExcludedUnsupported);
    }

    [Fact]
    public void SelectBestNode_ExcludesCooldownNodes()
    {
        var node1 = CreateNode("n1", "Cooldown Node");
        var node2 = CreateNode("n2", "Available Node");

        var healthMap = new Dictionary<string, NodeHealth>
        {
            ["n1"] = new() { NodeId = "n1", Status = NodeHealthStatus.Healthy, Score = 95, Confidence = 95 },
            ["n2"] = new() { NodeId = "n2", Status = NodeHealthStatus.Healthy, Score = 70, Confidence = 70 }
        };

        var cooldowns = new Dictionary<string, DateTime>
        {
            ["n1"] = DateTime.UtcNow.AddMinutes(10)
        };

        var result = _selector.SelectBestNode(
            new[] { node1, node2 },
            healthMap,
            new Dictionary<string, Subscription>(),
            new AutoSelectionOptions(),
            nodeCooldowns: cooldowns);

        result.IsSuccess.Should().BeTrue();
        result.SelectedNode!.Id.Should().Be("n2");
        result.RankedCandidates.First(c => c.NodeId == "n1").Eligibility.Should().Be(CandidateEligibility.ExcludedCooldown);
    }

    [Fact]
    public void SelectBestNode_ExcludesUserExcludedNodes()
    {
        var node1 = CreateNode("n1", "User Excluded Node");
        node1.IsExcluded = true;
        var node2 = CreateNode("n2", "Normal Node");

        var healthMap = new Dictionary<string, NodeHealth>
        {
            ["n1"] = new() { NodeId = "n1", Status = NodeHealthStatus.Healthy, Score = 99, Confidence = 99 },
            ["n2"] = new() { NodeId = "n2", Status = NodeHealthStatus.Healthy, Score = 75, Confidence = 80 }
        };

        var result = _selector.SelectBestNode(
            new[] { node1, node2 },
            healthMap,
            new Dictionary<string, Subscription>(),
            new AutoSelectionOptions());

        result.IsSuccess.Should().BeTrue();
        result.SelectedNode!.Id.Should().Be("n2");
        result.RankedCandidates.First(c => c.NodeId == "n1").Eligibility.Should().Be(CandidateEligibility.ExcludedUserExcluded);
    }

    [Fact]
    public void SelectBestNode_ExcludesDisabledSubscriptionNodes()
    {
        var sub1 = new Subscription { Id = "sub-disabled", Name = "Disabled Sub", Enabled = false, Url = "https://example.com" };
        var sub2 = new Subscription { Id = "sub-active", Name = "Active Sub", Enabled = true, Url = "https://example.com" };

        var node1 = CreateNode("n1", "Node Sub 1");
        node1.SubscriptionId = sub1.Id;
        var node2 = CreateNode("n2", "Node Sub 2");
        node2.SubscriptionId = sub2.Id;

        var healthMap = new Dictionary<string, NodeHealth>
        {
            ["n1"] = new() { NodeId = "n1", Status = NodeHealthStatus.Healthy, Score = 90, Confidence = 90 },
            ["n2"] = new() { NodeId = "n2", Status = NodeHealthStatus.Healthy, Score = 70, Confidence = 70 }
        };

        var subMap = new Dictionary<string, Subscription>
        {
            [sub1.Id] = sub1,
            [sub2.Id] = sub2
        };

        var result = _selector.SelectBestNode(
            new[] { node1, node2 },
            healthMap,
            subMap,
            new AutoSelectionOptions());

        result.IsSuccess.Should().BeTrue();
        result.SelectedNode!.Id.Should().Be("n2");
        result.RankedCandidates.First(c => c.NodeId == "n1").Eligibility.Should().Be(CandidateEligibility.ExcludedDisabledSubscription);
    }

    [Fact]
    public void SelectBestNode_ExcludesCountryFilter()
    {
        var node1 = CreateNode("n1", "Russian Node");
        node1.CountryCode = "RU";
        var node2 = CreateNode("n2", "German Node");
        node2.CountryCode = "DE";

        var healthMap = new Dictionary<string, NodeHealth>
        {
            ["n1"] = new() { NodeId = "n1", Status = NodeHealthStatus.Healthy, Score = 95, Confidence = 90 },
            ["n2"] = new() { NodeId = "n2", Status = NodeHealthStatus.Healthy, Score = 75, Confidence = 80 }
        };

        var options = new AutoSelectionOptions
        {
            ExcludedCountries = new[] { "RU" }
        };

        var result = _selector.SelectBestNode(
            new[] { node1, node2 },
            healthMap,
            new Dictionary<string, Subscription>(),
            options);

        result.IsSuccess.Should().BeTrue();
        result.SelectedNode!.Id.Should().Be("n2");
        result.RankedCandidates.First(c => c.NodeId == "n1").Eligibility.Should().Be(CandidateEligibility.ExcludedCountryFilter);
    }

    [Fact]
    public void SelectBestNode_RanksByScoreAndConfidence()
    {
        var nodeLow = CreateNode("n1", "Low Quality");
        var nodeHigh = CreateNode("n2", "High Quality");

        var healthMap = new Dictionary<string, NodeHealth>
        {
            ["n1"] = new() { NodeId = "n1", Status = NodeHealthStatus.Healthy, Score = 50, Confidence = 60 },
            ["n2"] = new() { NodeId = "n2", Status = NodeHealthStatus.Healthy, Score = 92, Confidence = 95 }
        };

        var result = _selector.SelectBestNode(
            new[] { nodeLow, nodeHigh },
            healthMap,
            new Dictionary<string, Subscription>(),
            new AutoSelectionOptions());

        result.IsSuccess.Should().BeTrue();
        result.SelectedNode!.Id.Should().Be("n2");
        result.Score.Should().Be(92);
        result.Confidence.Should().Be(95);
    }

    [Fact]
    public void SelectBestNode_AppliesPreferenceBonuses()
    {
        var nodeNormal = CreateNode("n1", "Normal High Score");
        var nodeFavorite = CreateNode("n2", "Favorite Moderate Score");
        nodeFavorite.IsFavorite = true;

        var healthMap = new Dictionary<string, NodeHealth>
        {
            ["n1"] = new() { NodeId = "n1", Status = NodeHealthStatus.Healthy, Score = 82, Confidence = 80 }, // weighted: ~81.4
            ["n2"] = new() { NodeId = "n2", Status = NodeHealthStatus.Healthy, Score = 75, Confidence = 80 }  // weighted: ~76.5 + 15 = 91.5
        };

        var result = _selector.SelectBestNode(
            new[] { nodeNormal, nodeFavorite },
            healthMap,
            new Dictionary<string, Subscription>(),
            new AutoSelectionOptions());

        result.IsSuccess.Should().BeTrue();
        result.SelectedNode!.Id.Should().Be("n2");
    }

    [Fact]
    public void SelectBestNode_FallbackToUnknown_WhenAllowed()
    {
        var nodeUnknown = CreateNode("n_untested", "Untested Node");

        var healthMap = new Dictionary<string, NodeHealth>(); // No health data

        var options = new AutoSelectionOptions { AllowUnknownFallback = true };

        var result = _selector.SelectBestNode(
            new[] { nodeUnknown },
            healthMap,
            new Dictionary<string, Subscription>(),
            options);

        result.IsSuccess.Should().BeTrue();
        result.SelectedNode!.Id.Should().Be("n_untested");
        result.RankedCandidates.First().Eligibility.Should().Be(CandidateEligibility.EligibleUnknownFallback);
    }

    [Fact]
    public void SelectBestNode_ExcludesUnknown_WhenDisallowed()
    {
        var nodeUnknown = CreateNode("n_untested", "Untested Node");

        var healthMap = new Dictionary<string, NodeHealth>();

        var options = new AutoSelectionOptions { AllowUnknownFallback = false };

        var result = _selector.SelectBestNode(
            new[] { nodeUnknown },
            healthMap,
            new Dictionary<string, Subscription>(),
            options);

        result.IsSuccess.Should().BeFalse();
        result.SelectedNode.Should().BeNull();
        result.RankedCandidates.First().Eligibility.Should().Be(CandidateEligibility.ExcludedDead);
    }

    [Fact]
    public void RequiredCountry_IsStrictForWinnerAlternativesAndUnknownFallback()
    {
        var nl = CreateNode("nl", "Netherlands-1");
        var de = CreateNode("de", "Germany-1");
        var otherNl = CreateNode("nl2", "Netherlands-2");
        var result = _selector.SelectBestNode([de, nl, otherNl], new Dictionary<string, NodeHealth>(),
            new Dictionary<string, Subscription>(), new AutoSelectionOptions { RequiredCountryCode = "nl" });
        Assert.Equal("nl", result.SelectedNode?.Id);
        Assert.Equal("nl2", Assert.Single(result.AlternativeCandidates).Id);
        Assert.Equal(CandidateEligibility.ExcludedCountryFilter, result.RankedCandidates.Single(c => c.NodeId == "de").Eligibility);
        var empty = _selector.SelectBestNode([de], new Dictionary<string, NodeHealth>(),
            new Dictionary<string, Subscription>(), new AutoSelectionOptions { RequiredCountryCode = "NL" });
        Assert.False(empty.IsSuccess);
    }

    [Fact]
    public async Task RequiredCountry_RestrictsFirstRunProbeBatch()
    {
        var engine = new CapturingHealthEngine();
        await _selector.SelectAndVerifyCandidateAsync([CreateNode("de", "Germany-1"), CreateNode("nl", "Netherlands-1")],
            new Dictionary<string, NodeHealth>(), new Dictionary<string, Subscription>(),
            new AutoSelectionOptions { RequiredCountryCode = "NL" }, engine);
        Assert.Equal("nl", Assert.Single(engine.Nodes).Id);
    }

    [Fact]
    public async Task FirstRunProbeSkipsDisabledExcludedAndDeadNodes()
    {
        var disabled = CreateNode("disabled", "Disabled");
        disabled.SubscriptionId = "disabled-sub";
        var excluded = CreateNode("excluded", "Excluded");
        excluded.IsExcluded = true;
        var dead = CreateNode("dead", "Dead");
        var allowed = CreateNode("allowed", "Allowed");
        var engine = new CapturingHealthEngine();
        await _selector.SelectAndVerifyCandidateAsync([disabled, excluded, dead, allowed],
            new Dictionary<string, NodeHealth> { [dead.Id] = new() { NodeId = dead.Id, Status = NodeHealthStatus.Dead } },
            new Dictionary<string, Subscription> { ["disabled-sub"] = new() { Id = "disabled-sub", Enabled = false } },
            new AutoSelectionOptions(), engine);
        Assert.Equal("allowed", Assert.Single(engine.Nodes).Id);
    }

    private sealed class CapturingHealthEngine : INodeHealthEngine
    {
        public IReadOnlyList<ProxyNode> Nodes = [];
#pragma warning disable CS0067
        public event Action<HealthProgress>? ProgressChanged;
        public event Action<NodeProbeResult>? NodeTested;
#pragma warning restore CS0067
        public bool IsTesting => false;
        public Task CancelAsync() => Task.CompletedTask;
        public Task<HealthTestSession> RunTestAsync(IReadOnlyList<ProxyNode> nodes, HealthTestOptions options, CancellationToken ct = default)
        {
            Nodes = nodes;
            return Task.FromResult(new HealthTestSession { TotalNodes = nodes.Count });
        }
    }

    private static ProxyNode CreateNode(string id, string name)
    {
        return new ProxyNode
        {
            Id = id,
            Remark = name,
            Address = "192.0.2.1",
            Port = 443,
            Protocol = ProxyProtocol.Vless,
            Transport = TransportType.Tcp,
            Security = SecurityType.Reality,
            UserId = Guid.NewGuid().ToString()
        };
    }

    private sealed class TestProtocolCoreCompatibilityService : IProtocolCoreCompatibilityService
    {
        public IReadOnlyList<CoreDefinition> GetCompatibleDefinitions(ProxyNode node) => new[] { new CoreDefinition { Id = "xray", DisplayName = "Xray Core" } };
        public IReadOnlyList<CoreDefinition> GetCompatibleDefinitions(ProxyProtocol protocol, TransportType transport, SecurityType security) => new[] { new CoreDefinition { Id = "xray", DisplayName = "Xray Core" } };
        public bool IsCompatible(string coreId, ProxyNode node) => true;
        public bool IsCompatible(string coreId, ProxyProtocol protocol, TransportType transport, SecurityType security) => true;
    }

    private sealed class TestCoreSelectionEngine : ICoreSelectionEngine
    {
        public CoreSelectionResult SelectCore(ProxyNode node, ConnectionMode mode, CorePreferences? preferences = null)
        {
            return new CoreSelectionResult
            {
                PreferredCore = new CoreDefinition
                {
                    Id = "xray",
                    DisplayName = "Xray Core",
                    Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.Tun
                }
            };
        }
    }
}
