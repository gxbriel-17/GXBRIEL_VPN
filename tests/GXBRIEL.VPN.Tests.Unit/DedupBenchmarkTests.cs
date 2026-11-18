using System.Diagnostics;
using System.Text;
using FluentAssertions;
using GXBRIEL.VPN.Application.Subscriptions;
using Xunit;
using Xunit.Abstractions;

namespace GXBRIEL.VPN.Tests.Unit;

public class DedupBenchmarkTests
{
    private readonly ITestOutputHelper _output;

    public DedupBenchmarkTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Theory]
    [InlineData(500)]
    [InlineData(1000)]
    [InlineData(5000)]
    [InlineData(10000)]
    public void Benchmark_ParseAndDedupScale(int count)
    {
        var sb = new StringBuilder();
        var parser = new SubscriptionParser();

        // Generate dataset with ~20% duplicates
        for (var i = 0; i < count; i++)
        {
            var nodeIndex = i % (int)(count * 0.8 + 1);
            var port = 1000 + (nodeIndex % 50000);
            sb.AppendLine($"vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.{nodeIndex % 250 + 1}:{port}?security=reality&sni=yahoo.com#Node-{nodeIndex}");
        }

        var input = sb.ToString();

        var sw = Stopwatch.StartNew();
        var result = parser.Parse(input);
        sw.Stop();

        _output.WriteLine($"[Benchmark] Count: {count,5} | Parsed: {result.ParsedCount,5} | Skipped(Dups): {result.SkippedCount,5} | Duration: {sw.ElapsedMilliseconds,4} ms");

        result.ParsedCount.Should().BeGreaterThan(0);
        sw.ElapsedMilliseconds.Should().BeLessThan(3000, because: "Parsing and deduplication must be linear O(N) and fast.");
    }
}
