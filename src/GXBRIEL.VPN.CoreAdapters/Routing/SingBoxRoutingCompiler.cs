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

        var serviceOverrides = profile.ServiceOverrides
            .Where(o => o.IsEnabled && !string.IsNullOrWhiteSpace(o.ServiceGroupId))
            .GroupBy(o => o.ServiceGroupId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last().Target, StringComparer.OrdinalIgnoreCase);

        foreach (var rule in activeRules)
        {
            var effectiveTarget = ResolveEffectiveTarget(rule, serviceOverrides);
            var ruleNode = new JsonObject
            {
                ["outbound"] = MapTargetToOutbound(effectiveTarget)
            };

            if (!string.IsNullOrWhiteSpace(rule.Port))
            {
                var exactPorts = new JsonArray();
                var portRanges = new JsonArray();
                foreach (var segment in rule.Port.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (int.TryParse(segment, out var p))
                    {
                        exactPorts.Add(p);
                    }
                    else if (segment.Contains('-') || segment.Contains(':'))
                    {
                        portRanges.Add(segment.Replace('-', ':'));
                    }
                }
                if (exactPorts.Count > 0) ruleNode["port"] = exactPorts;
                if (portRanges.Count > 0) ruleNode["port_range"] = portRanges;
            }

            if (!string.IsNullOrWhiteSpace(rule.Protocol))
            {
                var protos = new JsonArray();
                foreach (var proto in rule.Protocol.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    protos.Add(proto.ToLowerInvariant());
                }
                if (protos.Count > 0) ruleNode["network"] = protos;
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
                    var atIdx = srsTag.IndexOf('@');
                    if (atIdx > 0) srsTag = srsTag[..atIdx];
                    var fullGeoSiteTag = $"geosite-{srsTag}";
                    ruleNode["rule_set"] = new JsonArray { fullGeoSiteTag };
                    reqCapabilities |= CoreCapabilities.GeoSiteRouting | CoreCapabilities.RuleSetSrs;
                    if (declaredRuleSets.Add(fullGeoSiteTag))
                    {
                        var localSrs = FindLocalSrsPath(fullGeoSiteTag);
                        ruleSetsArray.Add(localSrs != null
                            ? new JsonObject
                            {
                                ["tag"] = fullGeoSiteTag,
                                ["type"] = "local",
                                ["format"] = "binary",
                                ["path"] = localSrs
                            }
                            : new JsonObject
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
                            var localSrs = FindLocalSrsPath(fullGeoIpTag);
                            ruleSetsArray.Add(localSrs != null
                                ? new JsonObject
                                {
                                    ["tag"] = fullGeoIpTag,
                                    ["type"] = "local",
                                    ["format"] = "binary",
                                    ["path"] = localSrs
                                }
                                : new JsonObject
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
                appliedRules.Add($"[P{RoutingRuleOrder.Priority(rule)}] {rule.MatchType}: {rule.MatchValue} -> {effectiveTarget}");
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

    private static RoutingTarget ResolveEffectiveTarget(RoutingRule rule, IReadOnlyDictionary<string, RoutingTarget> serviceOverrides)
    {
        if (!rule.IsUserCustom && !string.IsNullOrWhiteSpace(rule.ServiceGroupId) &&
            serviceOverrides.TryGetValue(rule.ServiceGroupId, out var overridden))
        {
            return overridden;
        }
        return rule.Target;
    }

    private static string? FindLocalSrsPath(string tag)
    {
        var baseDir = AppContext.BaseDirectory;
        string[] candidates =
        {
            Path.Combine(baseDir, "runtime", "resources", "srss", $"{tag}.srs"),
            Path.Combine(baseDir, "runtime", "assets", "srss", $"{tag}.srs"),
            Path.Combine(baseDir, "runtime", "srss", $"{tag}.srs")
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string MapTargetToOutbound(RoutingTarget target) =>
        target switch
        {
            RoutingTarget.Direct => "direct",
            RoutingTarget.Block => "block",
            RoutingTarget.Proxy => "proxy",
            RoutingTarget.Private => "proxy",
            _ => "proxy"
        };
}
