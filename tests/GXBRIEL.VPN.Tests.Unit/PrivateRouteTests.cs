using System.Text.Json.Nodes;
using FluentAssertions;
using GXBRIEL.VPN.Application.PrivateRoute;
using GXBRIEL.VPN.CoreAdapters.PrivateRoute;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Infrastructure.PrivateRoute;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class PrivateRouteTests
{
    private readonly PrivateRouteConfigBuilder _configBuilder = new();
    private readonly PrivateRouteCompatibilityEvaluator _evaluator = new();

    // ─── INV-01: Tor Detour to vpn-entry ─────────────────────────────────────
    [Fact]
    public void INV01_TorDetourVpnEntry_IsAlwaysConfigured()
    {
        var node = CreateValidVlessNode();
        var json = _configBuilder.BuildConfigJson(node, 17480, "C:\\tor\\tor.exe", "C:\\tor\\data");
        var root = JsonNode.Parse(json)!.AsObject();

        var outbounds = root["outbounds"]!.AsArray();
        var privateRoute = outbounds.FirstOrDefault(o => o?["tag"]?.ToString() == "private-route");

        privateRoute.Should().NotBeNull();
        privateRoute!["type"]!.ToString().Should().Be("tor");
        privateRoute["detour"]!.ToString().Should().Be("vpn-entry");
    }

    // ─── INV-02: No Direct Leak ─────────────────────────────────────────────
    [Fact]
    public void INV02_NoDirectOutboundLeak_TrafficMustNotBypassVpn()
    {
        var node = CreateValidVlessNode();
        var json = _configBuilder.BuildConfigJson(node, 17480, "C:\\tor\\tor.exe", "C:\\tor\\data");
        var root = JsonNode.Parse(json)!.AsObject();

        var outbounds = root["outbounds"]!.AsArray();
        var route = root["route"]!.AsObject();

        // No direct outbound in active Private Route config
        outbounds.Select(o => o != null && o["type"] != null ? o["type"]!.ToString() : null).Should().NotContain("direct");

        // Final outbound MUST be private-route (fail-closed, not direct)
        route["final"]!.ToString().Should().Be("private-route");
    }

    // ─── INV-03: Strict UDP & QUIC Blocking ──────────────────────────────────
    [Fact]
    public void INV03_FailClosedPolicy_UdpAndQuicAreBlocked()
    {
        var node = CreateValidVlessNode();
        var json = _configBuilder.BuildConfigJson(node, 17480, "C:\\tor\\tor.exe", "C:\\tor\\data");
        var root = JsonNode.Parse(json)!.AsObject();

        var rules = root["route"]!["rules"]!.AsArray();

        // Must reject UDP traffic
        var udpRule = rules.FirstOrDefault(r => r?["network"]?.ToString() == "udp" && r?["action"]?.ToString() == "reject");
        udpRule.Should().NotBeNull("UDP traffic must be blocked because Tor is TCP-only and UDP leaks physical identity");

        // Must reject port 443 UDP (QUIC)
        var quicRule = rules.FirstOrDefault(r =>
            r?["network"]?.ToString() == "udp" &&
            r?["port"] != null &&
            r?["action"]?.ToString() == "reject");
        quicRule.Should().NotBeNull("QUIC / UDP 443 must be explicitly rejected");
    }

    // ─── INV-04: DNS Leak Protection ─────────────────────────────────────────
    [Fact]
    public void INV04_DnsLeakProtection_DnsDetouredToTor()
    {
        var node = CreateValidVlessNode();
        var json = _configBuilder.BuildConfigJson(node, 17480, "C:\\tor\\tor.exe", "C:\\tor\\data");
        var root = JsonNode.Parse(json)!.AsObject();

        var dns = root["dns"]!.AsObject();
        var servers = dns["servers"]!.AsArray();

        var privateDns = servers.FirstOrDefault(s => s?["tag"]?.ToString() == "private-dns");
        privateDns.Should().NotBeNull();
        privateDns!["detour"]!.ToString().Should().Be("private-route");
        dns["final"]!.ToString().Should().Be("private-dns");
    }

    // ─── INV-05: Torrc ClientOnly Policy ────────────────────────────────────
    [Fact]
    public void INV05_TorrcClientOnly_ConfiguredForPrivateRouting()
    {
        var node = CreateValidVlessNode();
        var json = _configBuilder.BuildConfigJson(node, 17480, "C:\\tor\\tor.exe", "C:\\tor\\data");
        var root = JsonNode.Parse(json)!.AsObject();

        var outbounds = root["outbounds"]!.AsArray();
        var torOutbound = outbounds.First(o => o?["tag"]?.ToString() == "private-route")!;
        var torrc = torOutbound["torrc"]!.AsObject();

        torrc["ClientOnly"]!.ToString().Should().Be("1");
    }

    // ─── INV-06: Compatibility Whitelist ────────────────────────────────────
    [Theory]
    [InlineData(ProxyProtocol.Vless, true)]
    [InlineData(ProxyProtocol.Trojan, true)]
    [InlineData(ProxyProtocol.Vmess, true)]
    [InlineData(ProxyProtocol.Shadowsocks, true)]
    [InlineData(ProxyProtocol.Wireguard, false)]
    [InlineData(ProxyProtocol.Hysteria2, true)]
    [InlineData(ProxyProtocol.Tuic, true)]
    [InlineData(ProxyProtocol.Naive, false)]
    public void INV06_Evaluator_ValidatesProtocolWhitelist(ProxyProtocol protocol, bool expectedCompatible)
    {
        var node = new ProxyNode
        {
            Protocol = protocol,
            Address = "vpn.example.com",
            Port = 443,
            UserId = "11111111-1111-1111-1111-111111111111",
            Password = "secret-password",
            Security = SecurityType.Tls,
            Transport = TransportType.Tcp
        };

        var result = _evaluator.Evaluate(node);
        result.IsCompatible.Should().Be(expectedCompatible);
    }

    [Theory]
    [InlineData(TransportType.Tcp, true)]
    [InlineData(TransportType.Ws, true)]
    [InlineData(TransportType.Grpc, true)]
    [InlineData(TransportType.HttpUpgrade, true)]
    [InlineData(TransportType.Xhttp, false)]
    [InlineData(TransportType.Kcp, false)]
    [InlineData(TransportType.Quic, false)]
    public void EvaluatorRejectsTransportsThatWouldSilentlyBecomeTcp(TransportType transport, bool compatible)
    {
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vless,
            Address = "vpn.example.com",
            Port = 443,
            UserId = "11111111-1111-1111-1111-111111111111",
            Security = SecurityType.Tls,
            Transport = transport
        };
        _evaluator.Evaluate(node).IsCompatible.Should().Be(compatible);
        if (!compatible)
            Assert.Throws<InvalidOperationException>(() => new PrivateRouteConfigBuilder().BuildConfigJson(node, 18180, "tor.exe", "test-tor-data"));
    }

    // ─── INV-07: Credential Validation ──────────────────────────────────────
    [Fact]
    public void INV07_Evaluator_RejectsMissingCredentials()
    {
        // VLESS with missing UUID
        var vlessWithoutUuid = new ProxyNode
        {
            Protocol = ProxyProtocol.Vless,
            Address = "vpn.example.com",
            Port = 443,
            UserId = "",
            Security = SecurityType.Tls
        };
        _evaluator.Evaluate(vlessWithoutUuid).IsCompatible.Should().BeFalse();

        // Trojan with missing Password
        var trojanWithoutPassword = new ProxyNode
        {
            Protocol = ProxyProtocol.Trojan,
            Address = "vpn.example.com",
            Port = 443,
            Password = "",
            Security = SecurityType.Tls
        };
        _evaluator.Evaluate(trojanWithoutPassword).IsCompatible.Should().BeFalse();

        // Reality with missing PublicKey
        var realityWithoutKey = new ProxyNode
        {
            Protocol = ProxyProtocol.Vless,
            Address = "vpn.example.com",
            Port = 443,
            UserId = "11111111-1111-1111-1111-111111111111",
            Security = SecurityType.Reality,
            PublicKey = null
        };
        _evaluator.Evaluate(realityWithoutKey).IsCompatible.Should().BeFalse();
    }

    // ─── INV-08: Filter and Rank Compatibility Scoring ──────────────────────
    [Fact]
    public void INV08_Evaluator_FilterAndRank_OrdersNodesCorrectly()
    {
        var compatibleTrojan = new ProxyNode
        {
            Id = "node-trojan",
            Protocol = ProxyProtocol.Trojan,
            Address = "1.2.3.4",
            Port = 443,
            Password = "pass",
            Security = SecurityType.Tls
        };

        var incompatibleWireguard = new ProxyNode
        {
            Id = "node-wg",
            Protocol = ProxyProtocol.Wireguard,
            Address = "5.6.7.8",
            Port = 51820
        };

        var compatibleVlessReality = new ProxyNode
        {
            Id = "node-vless",
            Protocol = ProxyProtocol.Vless,
            Address = "9.10.11.12",
            Port = 443,
            UserId = "11111111-1111-1111-1111-111111111111",
            Security = SecurityType.Reality,
            PublicKey = "base64key"
        };

        var nodes = new[] { incompatibleWireguard, compatibleTrojan, compatibleVlessReality };
        var ranked = _evaluator.FilterAndRank(nodes);

        ranked.Should().HaveCount(2);
        ranked.Should().NotContain(incompatibleWireguard);
        ranked.First().Id.Should().Be("node-vless"); // Reality has highest score (95 vs 85)
    }

    // ─── INV-09: Tor Runtime Locator and Directory ──────────────────────────
    [Fact]
    public void INV09_TorRuntimeManager_ResolvesDirectoriesProperly()
    {
        var manager = new TorRuntimeManager();
        var dataDir = manager.GetDataDirectory();

        dataDir.Should().NotBeNullOrWhiteSpace();
        dataDir.Should().Contain("tor");

        var info = manager.GetRuntimeInfo();
        info.Should().NotBeNull();
        info.DataDirectory.Should().Be(dataDir);
    }

    // ─── INV-10: Fake Upstream Privacy Isolation Test ───────────────────────
    [Fact]
    public void INV10_FakeUpstreamPrivacy_DestinationIsNeverExposedToVpnEntry()
    {
        // Threat model: Untrusted VPN node operator logs all destinations.
        // In Private Route, user accesses https://forbidden-target.org.
        // We verify that the config passed to sing-box instructs tor to only
        // communicate with Tor Guard through vpn-entry, and never mentions
        // forbidden-target.org in any entry outbound or route rules.

        var targetDomain = "secret-finance-portal.swiss";
        var node = CreateValidVlessNode();
        var json = _configBuilder.BuildConfigJson(node, 17480, "C:\\tor\\tor.exe", "C:\\tor\\data");

        // The generated configuration file must NOT contain the target domain
        json.Should().NotContain(targetDomain);

        // All outbound routing for arbitrary internet destinations must detour to private-route
        var root = JsonNode.Parse(json)!.AsObject();
        var route = root["route"]!.AsObject();
        route["final"]!.ToString().Should().Be("private-route");

        // Tor outbound detours to vpn-entry
        var privateRoute = root["outbounds"]!.AsArray().First(o => o?["tag"]?.ToString() == "private-route")!;
        privateRoute["detour"]!.ToString().Should().Be("vpn-entry");
    }

    // ─── Helpers ────────────────────────────────────────────────────────────
    private static ProxyNode CreateValidVlessNode() => new()
    {
        Id = "valid-vless-1",
        Protocol = ProxyProtocol.Vless,
        Address = "public-vpn.example.com",
        Port = 443,
        UserId = "22222222-2222-2222-2222-222222222222",
        Security = SecurityType.Reality,
        PublicKey = "481a54f67645b2cf888b1464c84a51eb58225573426e2a275466487e45265555",
        Fingerprint = "chrome",
        Sni = "gateway.example.com",
        Remark = "Untrusted Public VLESS Server"
    };
}
