using System.Text.Json.Nodes;
using GXBRIEL.VPN.Application.Routing;
using GXBRIEL.VPN.CoreAdapters.Routing;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class CustomRoutingPriorityTests
{
    [Fact]
    public void ExistingPersonalRuleOverridesCuratedRuleInExplanationAndBothCompilers()
    {
        var profile = new RoutingProfile { Rules = [
            new() { Id = "builtin", Priority = 700, MatchValue = "example.com", Target = RoutingTarget.Direct },
            new() { Id = "custom", Priority = 600, IsUserCustom = true, MatchValue = "example.com", Target = RoutingTarget.Proxy }
        ] };
        var engine = new RoutingDecisionEngine();
        Assert.Equal("custom", engine.Evaluate(new() { DestinationHost = "example.com" }, profile).MatchedRuleId);
        Assert.Equal("custom", engine.ExplainRoute("example.com", null, profile).Decision.MatchedRuleId);
        var xray = JsonNode.Parse(XrayRoutingCompiler.Compile(profile, ConnectionMode.SystemProxy).ConfigJson)!;
        var sing = JsonNode.Parse(SingBoxRoutingCompiler.Compile(profile, ConnectionMode.SystemProxy).ConfigJson)!;
        Assert.Equal("proxy", xray["rules"]![0]!["outboundTag"]!.GetValue<string>());
        Assert.Equal("proxy", sing["rules"]![0]!["outbound"]!.GetValue<string>());
        profile.Rules.Add(new() { Id = "safety", Priority = 990, MatchValue = "example.com", Target = RoutingTarget.Direct });
        Assert.Equal("safety", engine.Evaluate(new() { DestinationHost = "example.com" }, profile).MatchedRuleId);
    }
}
