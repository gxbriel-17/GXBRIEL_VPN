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
        socksInbound?["protocol"]?.GetValue<string>().Should().Be("socks");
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
    public async Task GenerateClientConfigJsonAsync_VmessQuic_RejectsRemovedTransport()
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

        await Assert.ThrowsAsync<NotSupportedException>(() => adapter.GenerateClientConfigJsonAsync(node, 10808, 10809));
    }

    [Theory]
    [InlineData("none", "auto")]
    [InlineData("NONE", "auto")]
    [InlineData("", "auto")]
    [InlineData("unknown-mode", "auto")]
    [InlineData("packet-up", "packet-up")]
    [InlineData("stream-up", "stream-up")]
    [InlineData("stream-one", "stream-one")]
    public async Task GenerateClientConfigJsonAsync_XhttpNormalizesTransportMode(string input, string expected)
    {
        var adapter = new XrayCoreAdapter();
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vless,
            Address = "example.com",
            Port = 8010,
            UserId = "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
            Security = SecurityType.Tls,
            Transport = TransportType.Xhttp,
            Sni = "example.com",
            Host = "example.com",
            HeaderType = input
        };

        var json = JsonNode.Parse(await adapter.GenerateClientConfigJsonAsync(node, 10808, 10809));
        json!["outbounds"]!.AsArray()[0]!["streamSettings"]!["xhttpSettings"]!["mode"]!
            .GetValue<string>().Should().Be(expected);
    }

    [Fact]
    public async Task GenerateClientConfigJsonAsync_VlessWithoutTls_RejectsXrayAndUsesSingBox()
    {
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vless,
            Address = "170.114.45.6",
            Port = 80,
            UserId = "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
            Transport = TransportType.Ws,
            Security = SecurityType.None,
            Host = "example.com",
            Path = "/ws"
        };

        var xray = new XrayCoreAdapter();
        xray.Supports(node.Protocol, node.Transport, node.Security).Should().BeFalse();
        await Assert.ThrowsAsync<NotSupportedException>(() => xray.GenerateClientConfigJsonAsync(node, 10808, 10809));

        var singBox = new SingBoxCoreAdapter();
        singBox.Supports(node.Protocol, node.Transport, node.Security).Should().BeTrue();
        var json = JsonNode.Parse(await singBox.GenerateClientConfigJsonAsync(node, 10808, 10809));
        json!["outbounds"]!.AsArray()[0]!["type"]!.GetValue<string>().Should().Be("vless");
        json["outbounds"]!.AsArray()[0]!["tls"].Should().BeNull();
    }

    [Fact]
    public async Task TlsConfig_OmitsRemovedXrayAllowInsecureAndSingBoxHandlesInsecureNode()
    {
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vmess,
            Address = "198.51.100.10",
            Port = 443,
            UserId = "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
            Transport = TransportType.Ws,
            Security = SecurityType.Tls,
            Insecure = true,
            Host = "front.example.invalid",
            Sni = "front.example.invalid",
            Path = "/ws"
        };

        var xray = new XrayCoreAdapter();
        xray.Supports(node).Should().BeFalse();
        await Assert.ThrowsAsync<NotSupportedException>(() => xray.GenerateClientConfigJsonAsync(node, 10808, 10809));

        node.Insecure = false;
        var xrayConfig = JsonNode.Parse(await xray.GenerateClientConfigJsonAsync(node, 10808, 10809))!;
        xrayConfig["outbounds"]!.AsArray()[0]!["streamSettings"]!["tlsSettings"]!["allowInsecure"].Should().BeNull();

        node.Insecure = true;
        var singBox = new SingBoxCoreAdapter();
        singBox.Supports(node).Should().BeTrue();
        var singBoxConfig = JsonNode.Parse(await singBox.GenerateClientConfigJsonAsync(node, 10808, 10809))!;
        singBoxConfig["outbounds"]!.AsArray()[0]!["tls"]!["insecure"]!.GetValue<bool>().Should().BeTrue();
    }
}
