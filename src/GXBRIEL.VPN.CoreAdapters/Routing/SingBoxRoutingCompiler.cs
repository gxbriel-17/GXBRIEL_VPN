using System.Text.Json;
using System.Text.Json.Nodes;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.CoreAdapters.Routing;

public static class SingBoxRoutingCompiler
{
    public static RoutingCompilationResult Compile(RoutingProfile profile, ConnectionMode mode)
    {
        var appliedRules = new List<string>();
        var unsupportedRules = new List<string>();
        var warnings = new List<string>();
        var reqCapabilities = CoreCapabilities.Routing;

        var routeObj = new JsonObject
        {
            ["auto_detect_interface"] = true,
            ["final"] = MapTargetToOutbound(profile.FallbackTarget)
        };

        var rulesArray = new JsonArray();

        // 1. Process Applications if in TUN mode
        if (mode == ConnectionMode.Tun && profile.Applications.Count > 0)
        {
            reqCapabilities |= CoreCapabilities.ProcessRouting;
            foreach (var app in profile.Applications.Where(a => a.IsEnabled))
            {
                var appNode = new JsonObject
                {
                    ["process_name"] = new JsonArray { app.ExecutableName },
                    ["outbound"] = MapTargetToOutbound(app.Target)
                };
                rulesArray.Add(appNode);
                appliedRules.Add($"[APP] {app.DisplayName} ({app.ExecutableName}) -> {app.Target}");
            }
        }
        else if (mode != ConnectionMode.Tun && profile.Applications.Count > 0)
        {
            warnings.Add($"Profile has {profile.Applications.Count} application rules that require TUN mode to take effect in sing-box.");
        }

        // 2. Active rules ordered by Priority DESC
        var activeRules = profile.Rules
            .Where(r => r.IsEnabled)
            .OrderByDescending(r => RoutingRuleOrder.Priority(r))
            .ToList();

        var ruleSetsArray = new JsonArray();
        var declaredRuleSets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rule in activeRules)
        {
            var ruleNode = new JsonObject
            {
                ["outbound"] = MapTargetToOutbound(rule.Target)
            };

            if (!string.IsNullOrWhiteSpace(rule.Port))
            {
                if (int.TryParse(rule.Port, out var p))
                {
                    ruleNode["port"] = new JsonArray { p };
                }
                else
                {
                    ruleNode["port_range"] = new JsonArray { rule.Port };
                }
            }

            if (!string.IsNullOrWhiteSpace(rule.Protocol))
            {
                ruleNode["network"] = new JsonArray { rule.Protocol.ToLowerInvariant() };
            }

            bool isApplied = false;

            switch (rule.MatchType)
            {
                case RoutingMatchType.DomainExact:
                    ruleNode["domain"] = new JsonArray { rule.MatchValue.Trim() };
                    isApplied = true;
                    break;

                case RoutingMatchType.DomainSuffix:
                    var suffix = rule.MatchValue.Trim().TrimStart('.');
                    ruleNode["domain_suffix"] = new JsonArray { suffix };
                    isApplied = true;
                    break;

                case RoutingMatchType.DomainKeyword:
                    ruleNode["domain_keyword"] = new JsonArray { rule.MatchValue.Trim() };
                    isApplied = true;
                    break;

                case RoutingMatchType.DomainRegex:
                    ruleNode["domain_regex"] = new JsonArray { rule.MatchValue.Trim() };
                    isApplied = true;
                    break;

                case RoutingMatchType.GeoSite:
                    var srsTag = rule.MatchValue.Replace("geosite:", "", StringComparison.OrdinalIgnoreCase).Trim();
                    var fullGeoSiteTag = $"geosite-{srsTag}";
                    ruleNode["rule_set"] = new JsonArray { fullGeoSiteTag };
                    reqCapabilities |= CoreCapabilities.GeoSiteRouting | CoreCapabilities.RuleSetSrs;
                    if (declaredRuleSets.Add(fullGeoSiteTag))
                    {
                        ruleSetsArray.Add(new JsonObject
                        {
                            ["tag"] = fullGeoSiteTag,
                            ["type"] = "remote",
                            ["format"] = "binary",
                            ["url"] = $"https://raw.githubusercontent.com/SagerNet/sing-geosite/rule-set/{fullGeoSiteTag}.srs",
                            ["download_detour"] = "direct"
                        });
                    }
                    isApplied = true;
                    break;

                case RoutingMatchType.GeoIP:
                    var geoTag = rule.MatchValue.Replace("geoip:", "", StringComparison.OrdinalIgnoreCase).Trim();
                    if (geoTag.Equals("private", StringComparison.OrdinalIgnoreCase) || geoTag.Equals("lan", StringComparison.OrdinalIgnoreCase))
                    {
                        ruleNode["ip_is_private"] = true;
                    }
                    else
                    {
                        var fullGeoIpTag = $"geoip-{geoTag}";
                        ruleNode["rule_set"] = new JsonArray { fullGeoIpTag };
                        reqCapabilities |= CoreCapabilities.GeoIpRouting | CoreCapabilities.RuleSetSrs;
                        if (declaredRuleSets.Add(fullGeoIpTag))
                        {
                            ruleSetsArray.Add(new JsonObject
                            {
                                ["tag"] = fullGeoIpTag,
                                ["type"] = "remote",
                                ["format"] = "binary",
                                ["url"] = $"https://raw.githubusercontent.com/SagerNet/sing-geoip/rule-set/{fullGeoIpTag}.srs",
                                ["download_detour"] = "direct"
                            });
                        }
                    }
                    isApplied = true;
                    break;

                case RoutingMatchType.CIDR:
                case RoutingMatchType.IPExact:
                    ruleNode["ip_cidr"] = new JsonArray { rule.MatchValue.Trim() };
                    isApplied = true;
                    break;

                case RoutingMatchType.Process:
                    if (mode == ConnectionMode.Tun)
                    {
                        ruleNode["process_name"] = new JsonArray { rule.MatchValue.Trim() };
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

        if (ruleSetsArray.Count > 0)
        {
            routeObj["rule_set"] = ruleSetsArray;
        }

        routeObj["rules"] = rulesArray;

        var json = routeObj.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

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

    private static string MapTargetToOutbound(RoutingTarget target) =>
        target switch
        {
            RoutingTarget.Direct => "direct",
            RoutingTarget.Block => "block",
            RoutingTarget.Proxy => "proxy",
            RoutingTarget.Private => "private-route",
            _ => "proxy"
        };
}
