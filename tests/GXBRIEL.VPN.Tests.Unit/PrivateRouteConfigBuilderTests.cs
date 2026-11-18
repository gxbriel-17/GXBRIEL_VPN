using System.Text.Json.Nodes;
using GXBRIEL.VPN.CoreAdapters.PrivateRoute;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class PrivateRouteConfigBuilderTests
{
    [Fact]
    public void Build_RoutesTrafficThroughTorDetouredToVpnEntry()
    {
        var config = BuildConfig();
        var outbounds = config["outbounds"]!.AsArray();
        var privateRoute = outbounds.Single(o => (string?)o?["tag"] == "private-route")!.AsObject();
        var dns = config["dns"]!.AsObject();
        var route = config["route"]!.AsObject();

        Assert.DoesNotContain(outbounds, outbound => (string?)outbound?["type"] == "direct");
        Assert.Equal("tor", (string?)privateRoute["type"]);
        Assert.Equal("vpn-entry", (string?)privateRoute["detour"]);
        Assert.Equal("private-route", (string?)route["final"]);
        Assert.Equal("private-route", (string?)dns["servers"]!.AsArray()[0]!["detour"]);
    }

    [Fact]
    public void Build_BlocksUdpByDefault()
    {
        var config = BuildConfig();
        var rules = config["route"]!["rules"]!.AsArray();

        Assert.Contains(rules, rule =>
            (string?)rule?["network"] == "udp" &&
            (string?)rule?["action"] == "reject");
    }

    [Fact]
    public void Build_RejectsRealityNodeWithoutPublicKey()
    {
        var node = CreateNode();
        node.Security = SecurityType.Reality;
        node.PublicKey = null;

        var builder = new PrivateRouteConfigBuilder();

        var options = CreateOptions();
        var ex = Assert.Throws<InvalidOperationException>(() => builder.BuildConfigJson(
            node,
            options.MixedListenPort,
            options.TorRuntime.ExecutablePath,
            options.TorRuntime.DataDirectory));
        Assert.Contains("public key", ex.Message);
    }

    private static JsonObject BuildConfig()
    {
        var builder = new PrivateRouteConfigBuilder();
        var options = CreateOptions();
        return JsonNode.Parse(builder.BuildConfigJson(
            CreateNode(),
            options.MixedListenPort,
            options.TorRuntime.ExecutablePath,
            options.TorRuntime.DataDirectory))!.AsObject();
    }

    private static ProxyNode CreateNode() => new()
    {
        Protocol = ProxyProtocol.Vless,
        Address = "example.com",
        Port = 443,
        UserId = "11111111-1111-1111-1111-111111111111",
        Security = SecurityType.Tls,
        Transport = TransportType.Tcp,
        Sni = "example.com",
        Remark = "private-route-test"
    };

    private static PrivateRouteConfigOptions CreateOptions() => new(
        18080,
        new PrivateRouteTorRuntime(
            Path.Combine("runtime", "private-route", "tor", "tor.exe"),
            Path.Combine("runtime", "private-route", "tor-data")));
}
