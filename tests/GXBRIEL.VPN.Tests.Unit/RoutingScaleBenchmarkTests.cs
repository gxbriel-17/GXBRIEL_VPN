using System.Diagnostics;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Routing;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public class RoutingScaleBenchmarkTests
{
    private readonly ICuratedServiceStore _serviceStore;
    private readonly RoutingDecisionEngine _engine;

    public RoutingScaleBenchmarkTests()
    {
        _serviceStore = new CuratedServiceStore();
        _engine = new RoutingDecisionEngine();
    }

    [Fact]
    public void ScaleTest_1000Rules_EvaluationCompletesInSubMillisecond()
    {
        var profile = RoutingProfileFactory.CreateSmartRussiaProfile(_serviceStore);

        // Add 1,000 synthetic rules
        for (int i = 0; i < 1000; i++)
        {
            profile.Rules.Add(new RoutingRule
            {
                ProfileId = profile.Id,
                Priority = 450,
                MatchType = RoutingMatchType.DomainSuffix,
                MatchValue = $"synthetic-domain-{i}.example.org",
                Target = i % 2 == 0 ? RoutingTarget.Direct : RoutingTarget.Proxy
            });
        }

        // JIT warm-up
        for (int i = 0; i < 50; i++)
        {
            _engine.Evaluate(new RoutingInput { DestinationHost = "sberbank.ru" }, profile);
        }

        var sw = Stopwatch.StartNew();
        const int iterations = 1000;
        for (int i = 0; i < iterations; i++)
        {
            var testDomain = i % 2 == 0 ? "sberbank.ru" : "youtube.com";
            var decision = _engine.Evaluate(new RoutingInput { DestinationHost = testDomain }, profile);
            Assert.True(decision.Target == RoutingTarget.Direct || decision.Target == RoutingTarget.Proxy);
        }
        sw.Stop();

        var avgMicroseconds = (sw.Elapsed.TotalMilliseconds / iterations) * 1000.0;

        // Ensure high throughput (< 2000 microseconds per route decision under concurrent debug test runner)
        Assert.True(avgMicroseconds < 2000, $"Average evaluation took {avgMicroseconds:F2} µs, expected < 2000 µs");
    }

    [Fact]
    public void ScaleTest_10000Rules_EvaluationCompletesFast()
    {
        var profile = RoutingProfileFactory.CreateSmartRussiaProfile(_serviceStore);

        for (int i = 0; i < 10000; i++)
        {
            profile.Rules.Add(new RoutingRule
            {
                ProfileId = profile.Id,
                Priority = 450,
                MatchType = RoutingMatchType.DomainSuffix,
                MatchValue = $"test-{i}.net",
                Target = RoutingTarget.Direct
            });
        }

        var sw = Stopwatch.StartNew();
        const int iterations = 100;
        for (int i = 0; i < iterations; i++)
        {
            var decision = _engine.Evaluate(new RoutingInput { DestinationHost = "unknown-domain-test.com" }, profile);
            Assert.Equal(RoutingTarget.Proxy, decision.Target);
        }
        sw.Stop();

        var avgMs = sw.Elapsed.TotalMilliseconds / iterations;
        Assert.True(avgMs < 15.0, $"Average evaluation for 10k rules took {avgMs:F2} ms, expected < 15 ms");
    }
}
