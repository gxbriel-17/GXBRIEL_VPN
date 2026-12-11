using System.Text.Json.Nodes;
using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class V2FlyAdapterTests
{
    private readonly V2FlyCoreAdapter _adapter = new();

    [Fact]
    public async Task GeneratesV4SocksInboundAndPreservesTlsAndWebSocketHost()
    {
        var json = JsonNode.Parse(await _adapter.GenerateClientConfigJsonAsync(new ProxyNode
        {
            Protocol = ProxyProtocol.Vmess, Transport = TransportType.Ws, Security = SecurityType.Tls,
            UserId = "b7449c23-7740-4286-905e-518f8e4e6f43", Address = "192.0.2.1", Port = 443,
            Host = "example.invalid", Sni = "example.invalid", Path = "/test"
        }, 19080, 19081))!;
        Assert.Equal("socks", json["inbounds"]![0]!["protocol"]!.GetValue<string>());
        Assert.Equal("127.0.0.1", json["inbounds"]![0]!["listen"]!.GetValue<string>());
        var stream = json["outbounds"]![0]!["streamSettings"]!;
        Assert.Equal("example.invalid", stream["wsSettings"]!["headers"]!["Host"]!.GetValue<string>());
        Assert.Null(stream["tlsSettings"]!["fingerprint"]);
        Assert.False(stream["tlsSettings"]!["allowInsecure"]!.GetValue<bool>());
    }

    [Fact]
    public async Task DoesNotSilentlyDowngradeRealityOrVision()
    {
        Assert.False(_adapter.Supports(ProxyProtocol.Vless, TransportType.Tcp, SecurityType.Reality));
        await Assert.ThrowsAsync<NotSupportedException>(() => _adapter.GenerateClientConfigJsonAsync(new ProxyNode
        { Protocol = ProxyProtocol.Vless, Security = SecurityType.Reality }, 19080, 19081));
        await Assert.ThrowsAsync<NotSupportedException>(() => _adapter.GenerateClientConfigJsonAsync(new ProxyNode
        { Protocol = ProxyProtocol.Vless, Security = SecurityType.Tls, Flow = "xtls-rprx-vision" }, 19080, 19081));
    }

    [Fact]
    public async Task GeneratesPlainVlessConfigSupportedByV2Fly()
    {
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vless,
            Transport = TransportType.Tcp,
            Security = SecurityType.None,
            UserId = "b7449c23-7740-4286-905e-518f8e4e6f43",
            Address = "example.invalid",
            Port = 443
        };

        Assert.True(_adapter.Supports(node));
        var json = JsonNode.Parse(await _adapter.GenerateClientConfigJsonAsync(node, 19080, 19081))!;

        Assert.Equal("vless", json["outbounds"]![0]!["protocol"]!.GetValue<string>());
    }

    [Fact]
    public async Task BatchInboundsRemainIsolatedAndUseSocks()
    {
        var node = new ProxyNode { Protocol = ProxyProtocol.Vless, Address = "192.0.2.1", Port = 443,
            UserId = "b7449c23-7740-4286-905e-518f8e4e6f43" };
        var root = JsonNode.Parse(await _adapter.GenerateBatchClientConfigJsonAsync(new[] { (node, 19080), (node, 19081) }))!;
        Assert.Equal(2, root["inbounds"]!.AsArray().Count);
        Assert.All(root["inbounds"]!.AsArray(), inbound => Assert.Equal("socks", inbound!["protocol"]!.GetValue<string>()));
    }
}
