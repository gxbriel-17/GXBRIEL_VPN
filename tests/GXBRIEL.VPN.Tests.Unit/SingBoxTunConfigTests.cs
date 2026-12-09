using System.Text.Json.Nodes;
using FluentAssertions;
using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class SingBoxTunConfigTests
{
    [Fact]
    public async Task GenerateTunConfigJsonAsync_ContainsTunInboundAndDnsConfiguration()
    {
        var adapter = new SingBoxCoreAdapter();
        var node = new ProxyNode
        {
            Id = "node-vless",
            Remark = "Test Server",
            Address = "example.com",
            Port = 443,
            Protocol = ProxyProtocol.Vless,
            Transport = TransportType.Tcp,
            Security = SecurityType.Reality,
            UserId = Guid.NewGuid().ToString(),
            PublicKey = "test_key",
            ShortId = "abcd"
        };

        var tunOptions = new TunOptions
        {
            InterfaceName = "wintun",
            Inet4Address = "172.19.0.1/30",
            Inet6Address = "fdfe:dcba:9876::1/126",
            AutoRoute = true,
            StrictRoute = true,
            Stack = "system",
            Mtu = 9000
        };

        var profile = new RoutingProfile
        {
            DnsSettings = new DnsRoutingSettings
            {
                DirectDnsServer = "77.88.8.8",
                ProxyDnsServer = "https://1.1.1.1/dns-query"
            }
        };
        var configJson = await adapter.GenerateTunConfigJsonAsync(node, tunOptions, profile);

        configJson.Should().NotBeNullOrWhiteSpace();

        var parsed = JsonNode.Parse(configJson);
        parsed.Should().NotBeNull();

        // Inbounds validation
        var inbounds = parsed!["inbounds"]?.AsArray();
        inbounds.Should().NotBeNull();
        inbounds.Should().HaveCount(1);

        var tunInbound = inbounds![0];
        tunInbound!["type"]!.GetValue<string>().Should().Be("tun");
        tunInbound["interface_name"]!.GetValue<string>().Should().Be("wintun");
        tunInbound["address"]!.AsArray().Select(a => a!.GetValue<string>()).Should()
            .Equal("172.19.0.1/30", "fdfe:dcba:9876::1/126");
        tunInbound["auto_route"]!.GetValue<bool>().Should().BeTrue();
        tunInbound["strict_route"]!.GetValue<bool>().Should().BeTrue();
        tunInbound["mtu"]!.GetValue<int>().Should().Be(9000);

        // Outbounds validation
        var outbounds = parsed["outbounds"]?.AsArray();
        outbounds.Should().NotBeNull();
        outbounds.Should().Contain(o => o!["type"]!.GetValue<string>() == "vless");

        // DNS validation
        var dns = parsed["dns"];
        dns.Should().NotBeNull();
        dns!["servers"]?.AsArray().Should().NotBeNull();
        dns["servers"]!.AsArray().Should().OnlyContain(s => s!["type"] != null && s["address"] == null);
        var localDns = dns["servers"]!.AsArray().Single(s => s!["tag"]!.GetValue<string>() == "local-dns");
        localDns!["type"]!.GetValue<string>().Should().Be("udp");
        localDns["detour"].Should().BeNull("sing-box rejects a DNS detour to its empty direct outbound");
        parsed["route"]!["rules"]![0]!["action"]!.GetValue<string>().Should().Be("hijack-dns");
    }
}
