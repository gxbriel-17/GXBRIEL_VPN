using System.Text.Json;
using System.Text.Json.Nodes;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.CoreAdapters.Routing;

public static class XrayRoutingCompiler
{
    public static RoutingCompilationResult Compile(RoutingProfile profile, ConnectionMode mode)
    {
        var appliedRules = new List<string>();
        var unsupportedRules = new List<string>();
        var warnings = new List<string>();
        var reqCapabilities = CoreCapabilities.Routing;

        var routingObj = new JsonObject
        {
            ["domainStrategy"] = "IPIfNonMatch",
            ["domainMatcher"] = "hybrid"
        };

        var rulesArray = new JsonArray();

        // 1. Process active rules ordered by Priority DESC
        var activeRules = profile.Rules
            .Where(r => r.IsEnabled)
            .OrderByDescending(r => RoutingRuleOrder.Priority(r))
            .ToList();

        // Group consecutive rules with same target and priority band where appropriate
        foreach (var rule in activeRules)
        {
            var ruleNode = new JsonObject
            {
                ["type"] = "field",
                ["outboundTag"] = MapTargetToOutboundTag(rule.Target)
            };

            if (!string.IsNullOrWhiteSpace(rule.Port))
            {
                ruleNode["port"] = rule.Port;
            }

            if (!string.IsNullOrWhiteSpace(rule.Protocol))
            {
                ruleNode["network"] = rule.Protocol.ToLowerInvariant();
            }

            bool isApplied = false;

            switch (rule.MatchType)
            {
                case RoutingMatchType.DomainExact:
                    ruleNode["domain"] = new JsonArray { $"full:{rule.MatchValue.Trim()}" };
                    isApplied = true;
                    break;

                case RoutingMatchType.DomainSuffix:
                    var suffix = rule.MatchValue.Trim().TrimStart('.');
                    ruleNode["domain"] = new JsonArray { $"domain:{suffix}" };
                    isApplied = true;
                    break;

                case RoutingMatchType.DomainKeyword:
                    ruleNode["domain"] = new JsonArray { $"keyword:{rule.MatchValue.Trim()}" };
                    isApplied = true;
                    break;

                case RoutingMatchType.DomainRegex:
                    ruleNode["domain"] = new JsonArray { $"regexp:{rule.MatchValue.Trim()}" };
                    isApplied = true;
                    break;

                case RoutingMatchType.GeoSite:
                    var geositeTag = rule.MatchValue.StartsWith("geosite:", StringComparison.OrdinalIgnoreCase)
                        ? rule.MatchValue
                        : $"geosite:{rule.MatchValue}";
                    ruleNode["domain"] = new JsonArray { geositeTag };
                    reqCapabilities |= CoreCapabilities.GeoSiteRouting;
                    isApplied = true;
                    break;

                case RoutingMatchType.GeoIP:
                    var geoipTag = rule.MatchValue.StartsWith("geoip:", StringComparison.OrdinalIgnoreCase)
                        ? rule.MatchValue
                        : $"geoip:{rule.MatchValue}";
                    ruleNode["ip"] = new JsonArray { geoipTag };
                    reqCapabilities |= CoreCapabilities.GeoIpRouting;
                    isApplied = true;
                    break;

                case RoutingMatchType.CIDR:
                case RoutingMatchType.IPExact:
                    ruleNode["ip"] = new JsonArray { rule.MatchValue.Trim() };
                    isApplied = true;
                    break;

                case RoutingMatchType.Process:
                    // Process routing in Xray is supported via inbound tag or core feature in TUN
                    if (mode == ConnectionMode.Tun)
                    {
                        ruleNode["inboundTag"] = new JsonArray { "tun-in" };
                        ruleNode["process"] = new JsonArray { rule.MatchValue.Trim() };
                        reqCapabilities |= CoreCapabilities.ProcessRouting;
                        isApplied = true;
                    }
                    else
                    {
                        unsupportedRules.Add($"Process rule '{rule.MatchValue}' ignored in SystemProxy mode (requires TUN).");
                    }
                    break;

                default:
                    unsupportedRules.Add($"Unsupported match type: {rule.MatchType}");
                    break;
            }

            if (isApplied)
            {
                rulesArray.Add(ruleNode);
                appliedRules.Add($"[P{rule.Priority}] {rule.MatchType}: {rule.MatchValue} -> {rule.Target}");
            }
        }

        // 2. Add Process Applications if in TUN mode
        if (mode == ConnectionMode.Tun && profile.Applications.Count > 0)
        {
            reqCapabilities |= CoreCapabilities.ProcessRouting;
            foreach (var app in profile.Applications.Where(a => a.IsEnabled))
            {
                var appNode = new JsonObject
                {
                    ["type"] = "field",
                    ["outboundTag"] = MapTargetToOutboundTag(app.Target),
                    ["process"] = new JsonArray { app.ExecutableName }
                };
                rulesArray.Insert(0, appNode); // Process rules get high priority
                appliedRules.Add($"[APP] {app.DisplayName} ({app.ExecutableName}) -> {app.Target}");
            }
        }
        else if (mode != ConnectionMode.Tun && profile.Applications.Count > 0)
        {
            warnings.Add($"Profile has {profile.Applications.Count} application rules that require TUN mode to take effect.");
        }

        // 3. Fallback Catch-all Rule
        var fallbackTag = MapTargetToOutboundTag(profile.FallbackTarget);
        rulesArray.Add(new JsonObject
        {
            ["type"] = "field",
            ["network"] = "tcp,udp",
            ["outboundTag"] = fallbackTag
        });
        appliedRules.Add($"[FALLBACK] All other traffic -> {profile.FallbackTarget}");

        routingObj["rules"] = rulesArray;

        var json = routingObj.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

        return new RoutingCompilationResult
        {
            ConfigJson = json,
            AppliedRuleCount = appliedRules.Count,
            AppliedRules = appliedRules,
            UnsupportedRules = unsupportedRules,
            Warnings = warnings,
            RequiredCapabilities = reqCapabilities
        };
    }

    private static string MapTargetToOutboundTag(RoutingTarget target) =>
        target switch
        {
            RoutingTarget.Direct => "direct",
            RoutingTarget.Block => "block",
            RoutingTarget.Proxy => "proxy",
            _ => "proxy"
        };
}
