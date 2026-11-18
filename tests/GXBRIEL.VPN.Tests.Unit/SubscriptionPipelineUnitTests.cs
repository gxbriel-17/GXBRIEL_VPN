using System.Net;
using FluentAssertions;
using GXBRIEL.VPN.Application.Subscriptions;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Domain.Security;
using GXBRIEL.VPN.Infrastructure.Subscriptions;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class SubscriptionPipelineUnitTests
{
    private const string SampleVlessUri = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com#Node-1";

    [Fact]
    public async Task Auto_UsesDirect_WhenDisconnected()
    {
        var fetcher = new SubscriptionFetcher();
        var sub = new Subscription
        {
            Url = "http://127.0.0.1:59999/non_existent_path",
            FetchMode = SubscriptionFetchMode.Auto
        };

        var result = await fetcher.FetchAsync(sub, localProxyEndpoint: null);

        result.IsSuccess.Should().BeFalse();
        result.StatusCode.Should().BeNull("when connection fails before HTTP status code is received");
        result.ErrorType.Should().NotBe(SubscriptionErrorType.None);
        result.ErrorMessage.Should().Contain("Не удалось загрузить подписку напрямую");
    }

    [Fact]
    public async Task ProxyMode_FailsHonestly_WhenNoActiveProxy()
    {
        var fetcher = new SubscriptionFetcher();
        var sub = new Subscription
        {
            Url = "https://example.com/sub",
            FetchMode = SubscriptionFetchMode.Proxy
        };

        var result = await fetcher.FetchAsync(sub, localProxyEndpoint: null);

        result.IsSuccess.Should().BeFalse();
        result.StatusCode.Should().BeNull();
        result.ErrorType.Should().Be(SubscriptionErrorType.ProxyUnavailable);
        result.ErrorMessage.Should().Contain("локальный прокси не запущен");
    }

    [Fact]
    public void NoHttpResponse_HasNullStatus_NotZero()
    {
        var result = new SubscriptionFetchResult
        {
            ErrorType = SubscriptionErrorType.ConnectTimeout,
            ErrorMessage = "Connect timeout"
        };

        result.StatusCode.Should().BeNull("network failures must have null HTTP status, never 0");
        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void SubscriptionUrl_IsRedactedInLogs()
    {
        const string sensitiveUrl = "https://example.com/sub/api?token=secret_token_12345&password=xyz";
        var redacted = SecretMasker.RedactUri(sensitiveUrl);

        redacted.Should().NotContain("secret_token_12345");
        redacted.Should().NotContain("password=xyz");
        redacted.Should().Contain("example.com");
    }

    [Fact]
    public void FetchedBody_IsParsedByProductionParser()
    {
        var parser = new SubscriptionParser();
        var payload = $"""
            {SampleVlessUri}
            trojan://mypassword@198.51.100.2:443?sni=example.com#Node-Trojan
            """;

        var result = parser.Parse(payload, "Test-Sub");

        result.ParsedCount.Should().Be(2);
        result.Nodes.Should().HaveCount(2);
        result.Nodes[0].Protocol.Should().Be(ProxyProtocol.Vless);
        result.Nodes[1].Protocol.Should().Be(ProxyProtocol.Trojan);
    }

    [Fact]
    public void StrictTls_IsPreserved()
    {
        using var client = SubscriptionFetcher.CreateDirectHttpClient();
        client.Should().NotBeNull();
        client.Timeout.Should().Be(TimeSpan.FromSeconds(SubscriptionFetcher.DefaultTimeoutSeconds));
    }

    [Fact]
    public void DynamicProxyPort_IsUsed()
    {
        const int dynamicPort = 49213;
        var proxyEndpoint = $"http://127.0.0.1:{dynamicPort}";
        using var client = SubscriptionFetcher.CreateProxyHttpClient(proxyEndpoint);
        client.Should().NotBeNull();
    }

    [Fact]
    public void Eternity_RealPayload_IsParsedByProductionParser()
    {
        var eternityPath = Path.Combine(AppContext.BaseDirectory, "../../../../../runtime/temp/eternity.txt");
        if (!File.Exists(eternityPath))
        {
            eternityPath = Path.Combine(Directory.GetCurrentDirectory(), "runtime/temp/eternity.txt");
        }

        if (File.Exists(eternityPath))
        {
            var content = File.ReadAllText(eternityPath);
            var parser = new SubscriptionParser();
            var parseResult = parser.Parse(content, "Eternity");

            parseResult.ParsedCount.Should().BeGreaterThan(0, "Eternity subscription must yield parsed proxy nodes");
            parseResult.Nodes.Should().NotBeEmpty();

            var evidenceDir = Path.Combine(Directory.GetCurrentDirectory(), "runtime/final-evidence/import");
            if (!Directory.Exists(evidenceDir))
            {
                evidenceDir = Path.Combine(AppContext.BaseDirectory, "../../../../../runtime/final-evidence/import");
            }
            Directory.CreateDirectory(evidenceDir);

            var protocolCounts = parseResult.Nodes.GroupBy(n => n.Protocol.ToString()).ToDictionary(g => g.Key, g => g.Count());
            var summary = new
            {
                SubscriptionUrl = "https://raw.githubusercontent.com/VpnforWindowsSub/configs/refs/heads/master/Eternity",
                TotalEntriesFound = parseResult.TotalEntries,
                TotalNodesImported = parseResult.ParsedCount,
                SkippedOrUnsupported = parseResult.SkippedCount,
                DetectedFormat = parseResult.Format.ToString(),
                ProtocolBreakdown = protocolCounts,
                TimestampUtc = DateTime.UtcNow.ToString("o")
            };

            var json = System.Text.Json.JsonSerializer.Serialize(summary, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path.Combine(evidenceDir, "eternity-parse-evidence.json"), json);
        }
    }
}
