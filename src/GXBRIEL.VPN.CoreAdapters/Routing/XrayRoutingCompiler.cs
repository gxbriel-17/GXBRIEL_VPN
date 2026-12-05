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

        var serviceOverrides = profile.ServiceOverrides
            .Where(o => o.IsEnabled && !string.IsNullOrWhiteSpace(o.ServiceGroupId))
            .GroupBy(o => o.ServiceGroupId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last().Target, StringComparer.OrdinalIgnoreCase);

        // Group consecutive rules with same target and priority band where appropriate
        foreach (var rule in activeRules)
        {
            var effectiveTarget = (!rule.IsUserCustom && !string.IsNullOrWhiteSpace(rule.ServiceGroupId) &&
                serviceOverrides.TryGetValue(rule.ServiceGroupId, out var overridden))
                ? overridden
                : rule.Target;

            var ruleNode = new JsonObject
            {
                ["type"] = "field",
                ["outboundTag"] = MapTargetToOutboundTag(effectiveTarget)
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
                    unsupportedRules.Add($"Process rule '{rule.MatchValue}' is not supported natively in Xray-core on Windows (use sing-box TUN mode).");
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

        // 2. Add Process Applications warning (Xray-core on Windows does not handle process routing natively)
        if (profile.Applications.Count > 0)
        {
            warnings.Add($"Profile has {profile.Applications.Count} application rules that require sing-box TUN mode to take effect.");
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
            RoutingTarget.Private => "proxy",
            _ => "proxy"
        };
}
