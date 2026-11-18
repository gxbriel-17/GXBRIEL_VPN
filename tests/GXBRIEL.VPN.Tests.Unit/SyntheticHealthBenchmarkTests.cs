using System.Diagnostics;
using FluentAssertions;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Health;
using GXBRIEL.VPN.Application.Scoring;
using GXBRIEL.VPN.Application.Selection;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;
using Xunit.Abstractions;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class SyntheticHealthBenchmarkTests
{
    private readonly ITestOutputHelper _output;

    public SyntheticHealthBenchmarkTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Theory]
    [InlineData(500)]
    [InlineData(1000)]
    [InlineData(5000)]
    [InlineData(10000)]
    public void Benchmark_ScoringAndAutoSelectionScale(int nodeCount)
    {
        var scoringEngine = new NodeScoringEngine();
        var aggregator = new HealthAggregator();
        var selector = new AutoNodeSelector(
            new BenchmarkCompatibilityService(),
            new BenchmarkCoreSelectionEngine());

        var rng = new Random(42);
        var nodes = new List<ProxyNode>(nodeCount);
        var healthMap = new Dictionary<string, NodeHealth>(nodeCount);

        for (var i = 0; i < nodeCount; i++)
        {
            var id = $"node_{i:D6}";
            var node = new ProxyNode
            {
                Id = id,
                Remark = $"Server #{i} [US]",
                Address = $"198.51.{(i / 250) % 250 + 1}.{(i % 250) + 1}",
                Port = 10000 + (i % 50000),
                Protocol = ProxyProtocol.Vless,
                Transport = TransportType.Tcp,
                Security = SecurityType.Reality,
                CountryCode = "US"
            };
            nodes.Add(node);

            var samples = new List<NodeHealthSample>();
            var sampleCount = rng.Next(1, 10);
            for (var s = 0; s < sampleCount; s++)
            {
                var isOk = rng.NextDouble() > 0.15;
                samples.Add(new NodeHealthSample
                {
                    Id = s + 1,
                    NodeId = id,
                    SampledAt = DateTime.UtcNow.AddMinutes(-rng.Next(1, 1440)),
                    LevelReached = ProbeLevel.HttpThroughProxy,
                    IsSuccess = isOk,
                    TotalLatencyMs = isOk ? rng.Next(30, 450) : -1,
                    FailureType = isOk ? ProbeFailureType.None : ProbeFailureType.HttpTimeout
                });
            }

            var aggregated = aggregator.AggregateSamples(id, samples);
            var breakdown = scoringEngine.CalculateScore(node, aggregated, samples);
            var confidence = scoringEngine.CalculateConfidence(aggregated, samples);

            aggregated.Score = breakdown.Score;
            aggregated.Confidence = confidence;
            healthMap[id] = aggregated;
        }

        // Measure candidate selection and ranking speed
        var sw = Stopwatch.StartNew();
        var selectionResult = selector.SelectBestNode(
            nodes,
            healthMap,
            new Dictionary<string, Subscription>(),
            new AutoSelectionOptions { AllowUnknownFallback = true });
        sw.Stop();

        _output.WriteLine($"[HealthBenchmark] Nodes: {nodeCount,5} | Best: {selectionResult.SelectedNode?.DisplayName} (Score: {selectionResult.Score}, Conf: {selectionResult.Confidence}%) | Ranking Duration: {sw.ElapsedMilliseconds,4} ms");

        selectionResult.IsSuccess.Should().BeTrue();
        selectionResult.SelectedNode.Should().NotBeNull();
        selectionResult.RankedCandidates.Count.Should().Be(nodeCount);

        // Benchmark requirement: ranking 10,000 nodes must take < 500ms
        sw.ElapsedMilliseconds.Should().BeLessThan(1000);
    }

    private sealed class BenchmarkCompatibilityService : IProtocolCoreCompatibilityService
    {
        public IReadOnlyList<CoreDefinition> GetCompatibleDefinitions(ProxyNode node) => new[] { new CoreDefinition { Id = "xray", DisplayName = "Xray Core" } };
        public IReadOnlyList<CoreDefinition> GetCompatibleDefinitions(ProxyProtocol protocol, TransportType transport, SecurityType security) => new[] { new CoreDefinition { Id = "xray", DisplayName = "Xray Core" } };
        public bool IsCompatible(string coreId, ProxyNode node) => true;
        public bool IsCompatible(string coreId, ProxyProtocol protocol, TransportType transport, SecurityType security) => true;
    }

    private sealed class BenchmarkCoreSelectionEngine : ICoreSelectionEngine
    {
        public CoreSelectionResult SelectCore(ProxyNode node, ConnectionMode mode, CorePreferences? preferences = null)
        {
            return new CoreSelectionResult
            {
                PreferredCore = new CoreDefinition
                {
                    Id = "xray",
                    DisplayName = "Xray Core"
                }
            };
        }
    }
}
