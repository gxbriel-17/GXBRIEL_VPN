using System.Text.Json.Nodes;
using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class MihomoAdapterTests
{
    private readonly MihomoCoreAdapter _adapter = new();

    [Fact]
    public async Task GeneratesVlessRealityConfigWithMihomoFields()
    {
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vless, Transport = TransportType.Tcp, Security = SecurityType.Reality,
            Address = "example.com", Port = 443, UserId = "b7449c23-7740-4286-905e-518f8e4e6f43",
            Sni = "www.example.com", Flow = "xtls-rprx-vision", FingerprintTls = "chrome",
            PublicKey = "Z_y9o00L8lW1z6ZqL-_Yt5K8Z1jZgV-y71K1j1Z1j1Y", ShortId = "12345678"
        };

        var config = JsonNode.Parse(await _adapter.GenerateClientConfigJsonAsync(node, 10808, 10809))!;
        var proxy = config["proxies"]![0]!;

        Assert.Equal(10809, config["port"]!.GetValue<int>());
        Assert.Equal("127.0.0.1:10811", config["external-controller"]!.GetValue<string>());
        Assert.Equal("vless", proxy["type"]!.GetValue<string>());
        Assert.Equal("www.example.com", proxy["servername"]!.GetValue<string>());
        Assert.Equal(node.PublicKey, proxy["reality-opts"]!["public-key"]!.GetValue<string>());
        Assert.Equal(node.ShortId, proxy["reality-opts"]!["short-id"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(TransportType.Ws, "ws")]
    [InlineData(TransportType.Grpc, "grpc")]
    [InlineData(TransportType.HttpUpgrade, "http")]
    [InlineData(TransportType.Xhttp, "xhttp")]
    public async Task MapsSupportedTransportsToMihomoSchema(TransportType transport, string network)
    {
        var node = CreateVlessNode();
        node.Transport = transport;
        node.Security = SecurityType.Tls;

        var config = JsonNode.Parse(await _adapter.GenerateClientConfigJsonAsync(node, 10808, 10809))!;

        Assert.Equal(network, config["proxies"]![0]!["network"]!.GetValue<string>());
    }

    [Fact]
    public async Task BatchConfigBindsEachListenerToOneCoreProxy()
    {
        var first = CreateVlessNode();
        var second = CreateVlessNode();
        second.Remark = "Second";

        var config = JsonNode.Parse(await _adapter.GenerateBatchClientConfigJsonAsync([(first, 19080), (second, 19081)]))!;

        Assert.Equal(2, config["proxies"]!.AsArray().Count);
        Assert.Equal("GXBRIEL-0-Vless", config["listeners"]![0]!["proxy"]!.GetValue<string>());
        Assert.Equal("GXBRIEL-1-Vless", config["listeners"]![1]!["proxy"]!.GetValue<string>());
    }

    [Fact]
    public async Task TunConfigIncludesWindowsInterfaceAndDnsLeakControls()
    {
        var config = JsonNode.Parse(await _adapter.GenerateTunConfigJsonAsync(CreateVlessNode(), new TunOptions()))!;

        Assert.True(config["tun"]!["enable"]!.GetValue<bool>());
        Assert.True(config["tun"]!["strict-route"]!.GetValue<bool>());
        Assert.Equal("127.0.0.1:10811", config["external-controller"]!.GetValue<string>());
        Assert.Contains("any:53", config["tun"]!["dns-hijack"]!.AsArray().Select(v => v!.GetValue<string>()));
        Assert.True(config["dns"]!["enable"]!.GetValue<bool>());
    }

    [Fact]
    public async Task DoesNotClaimUnsupportedCoreProtocolsOrTransports()
    {
        Assert.False(_adapter.Supports(ProxyProtocol.Juicity, TransportType.Quic, SecurityType.Tls));
        Assert.False(_adapter.Supports(ProxyProtocol.Vless, TransportType.Kcp, SecurityType.Tls));
        Assert.False(_adapter.Supports(ProxyProtocol.Tuic, TransportType.Tcp, SecurityType.Tls));
        await Assert.ThrowsAsync<NotSupportedException>(() => _adapter.GenerateClientConfigJsonAsync(
            new ProxyNode { Protocol = ProxyProtocol.Juicity, Transport = TransportType.Quic, Security = SecurityType.Tls }, 10808, 10809));
    }

    private static ProxyNode CreateVlessNode() => new()
    {
        Protocol = ProxyProtocol.Vless, Transport = TransportType.Tcp, Security = SecurityType.Tls,
        Address = "example.com", Port = 443, UserId = "b7449c23-7740-4286-905e-518f8e4e6f43",
        Sni = "www.example.com", Host = "www.example.com"
    };
}
