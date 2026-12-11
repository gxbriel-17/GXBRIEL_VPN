using System.Text.Json.Nodes;
using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class SingBoxExtendedProtocolTests
{
    private readonly SingBoxCoreAdapter _adapter = new();

    [Fact]
    public async Task GeneratesHysteriaV1OutboundWithAuthenticationAndTls()
    {
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Hysteria, Transport = TransportType.Quic, Security = SecurityType.Tls,
            Address = "example.com", Port = 443, Password = "secret", Sni = "example.com",
            UpMbps = 25, DownMbps = 80, ObfsPassword = "obfs-secret"
        };

        Assert.True(_adapter.Supports(node));
        var config = JsonNode.Parse(await _adapter.GenerateClientConfigJsonAsync(node, 10808, 10809))!;
        var outbound = config["outbounds"]![0]!;

        Assert.Equal("127.0.0.1:10811", config["experimental"]!["clash_api"]!["external_controller"]!.GetValue<string>());
        Assert.Equal("hysteria", outbound["type"]!.GetValue<string>());
        Assert.Equal("secret", outbound["auth_str"]!.GetValue<string>());
        Assert.Equal(25, outbound["up_mbps"]!.GetValue<int>());
        Assert.Equal(80, outbound["down_mbps"]!.GetValue<int>());
        Assert.Equal("obfs-secret", outbound["obfs"]!.GetValue<string>());
        Assert.True(outbound["tls"]!["enabled"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData(TransportType.Tcp, false)]
    [InlineData(TransportType.Quic, true)]
    public async Task GeneratesNaiveProxyOutboundAndSelectsTransport(TransportType transport, bool quic)
    {
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Naive, Transport = transport, Security = SecurityType.Tls,
            Address = "example.com", Port = 443, UserId = "user", Password = "secret", Sni = "example.com"
        };

        Assert.True(_adapter.Supports(node));
        var config = JsonNode.Parse(await _adapter.GenerateClientConfigJsonAsync(node, 10808, 10809))!;
        var outbound = config["outbounds"]![0]!;

        Assert.Equal("naive", outbound["type"]!.GetValue<string>());
        Assert.Equal("user", outbound["username"]!.GetValue<string>());
        Assert.Equal("secret", outbound["password"]!.GetValue<string>());
        Assert.Equal(quic, outbound["quic"]!.GetValue<bool>());
        Assert.True(outbound["tls"]!["enabled"]!.GetValue<bool>());
    }
}
