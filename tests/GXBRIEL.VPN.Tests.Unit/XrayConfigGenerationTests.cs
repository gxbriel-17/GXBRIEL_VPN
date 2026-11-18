using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public class XrayConfigGenerationTests
{
    [Fact]
    public async Task GenerateClientConfigJsonAsync_VlessReality_GeneratesValidStructure()
    {
        // Arrange
        var adapter = new XrayCoreAdapter();
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vless,
            Address = "198.51.100.1",
            Port = 443,
            UserId = "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
            Security = SecurityType.Reality,
            Sni = "example.com",
            FingerprintTls = "chrome",
            PublicKey = "fakePublicKey1234567890abcdef",
            ShortId = "12345678",
            Flow = "xtls-rprx-vision",
            Transport = TransportType.Tcp,
            Remark = "Frankfurt"
        };

        // Act
        var jsonString = await adapter.GenerateClientConfigJsonAsync(node, 10808, 10809);

        // Assert
        jsonString.Should().NotBeNullOrWhiteSpace();
        var rootNode = JsonNode.Parse(jsonString);
        rootNode.Should().NotBeNull();

        var inbounds = rootNode!["inbounds"]?.AsArray();
        inbounds.Should().NotBeNull();
        inbounds!.Count.Should().Be(2);

        var socksInbound = inbounds[0];
        socksInbound?["protocol"]?.GetValue<string>().Should().Be("mixed");
        socksInbound?["port"]?.GetValue<int>().Should().Be(10808);

        var httpInbound = inbounds[1];
        httpInbound?["protocol"]?.GetValue<string>().Should().Be("http");
        httpInbound?["port"]?.GetValue<int>().Should().Be(10809);

        var outbounds = rootNode["outbounds"]?.AsArray();
        outbounds.Should().NotBeNull();
        outbounds!.Count.Should().BeGreaterThanOrEqualTo(3);

        var proxyOutbound = outbounds[0];
        proxyOutbound?["protocol"]?.GetValue<string>().Should().Be("vless");
        proxyOutbound?["streamSettings"]?["security"]?.GetValue<string>().Should().Be("reality");
        proxyOutbound?["streamSettings"]?["realitySettings"]?["publicKey"]?.GetValue<string>().Should().Be("fakePublicKey1234567890abcdef");
    }

    [Fact]
    public async Task GenerateClientConfigJsonAsync_VmessQuic_EmitsQuicSettings()
    {
        var adapter = new XrayCoreAdapter();
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vmess,
            Address = "198.51.100.2",
            Port = 443,
            UserId = "e9b28bf9-6b3a-4467-8cfb-60a373b50c11",
            Transport = TransportType.Quic,
            Security = SecurityType.None,
            Host = "aes-128-gcm",
            Path = "secret-key",
            HeaderType = "wechat-video",
            AlterId = 4,
            SsMethod = "chacha20-poly1305",
            Remark = "Legacy-VMess-QUIC"
        };

        var jsonString = await adapter.GenerateClientConfigJsonAsync(node, 10808, 10809);
        var rootNode = JsonNode.Parse(jsonString);

        var proxyOutbound = rootNode!["outbounds"]!.AsArray()[0]!;
        var user = proxyOutbound["settings"]!["vnext"]!.AsArray()[0]!["users"]!.AsArray()[0]!;
        user["alterId"]!.GetValue<int>().Should().Be(4);
        user["security"]!.GetValue<string>().Should().Be("chacha20-poly1305");
        proxyOutbound["streamSettings"]!["network"]!.GetValue<string>().Should().Be("quic");
        proxyOutbound["streamSettings"]!["quicSettings"]!["security"]!.GetValue<string>().Should().Be("aes-128-gcm");
        proxyOutbound["streamSettings"]!["quicSettings"]!["key"]!.GetValue<string>().Should().Be("secret-key");
        proxyOutbound["streamSettings"]!["quicSettings"]!["header"]!["type"]!.GetValue<string>().Should().Be("wechat-video");
    }
}
