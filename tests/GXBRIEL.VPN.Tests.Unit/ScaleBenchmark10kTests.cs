using System.Diagnostics;
using GXBRIEL.VPN.Application.Automation;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;
using Xunit.Abstractions;

namespace GXBRIEL.VPN.Tests.Unit;

public class ScaleBenchmark10kTests
{
    private readonly ITestOutputHelper _output;

    public ScaleBenchmark10kTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void Scale10k_QuarantineEvaluation_ExecutesUnder100ms()
    {
        const int count = 10_000;
        var nodes = new List<ProxyNode>(count);
        var quarantines = new Dictionary<string, NodeQuarantine>(count);
        var now = DateTime.UtcNow;

        for (int i = 0; i < count; i++)
        {
            var id = $"node-{i:D6}";
            nodes.Add(new ProxyNode
            {
                Id = id,
                Remark = $"Server {i}",
                Address = "1.2.3.4",
                Port = 443
            });

            // 20% in quarantine
            if (i % 5 == 0)
            {
                quarantines[id] = new NodeQuarantine
                {
                    Id = $"q-{i}",
                    NodeId = id,
                    FailureType = ProbeFailureType.HttpTimeout,
                    Reason = "Timeout",
                    StartedAt = now.AddMinutes(-5),
                    ExpiresAt = now.AddMinutes(10),
                    FailureCount = 2,
                    IsActive = true
                };
            }
        }

        var sw = Stopwatch.StartNew();

        int availableCount = 0;
        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            if (quarantines.TryGetValue(node.Id, out var q) && !q.IsExpired())
            {
                // In active quarantine
                continue;
            }
            availableCount++;
        }

        sw.Stop();
        _output.WriteLine($"[Benchmark-10k] Evaluated {count} nodes with {quarantines.Count} quarantines in {sw.ElapsedMilliseconds}ms ({sw.ElapsedTicks} ticks). Available: {availableCount}");

        Assert.Equal(8000, availableCount);
        Assert.True(sw.ElapsedMilliseconds < 100, $"Scale evaluation took {sw.ElapsedMilliseconds}ms, expected < 100ms");
    }
}
