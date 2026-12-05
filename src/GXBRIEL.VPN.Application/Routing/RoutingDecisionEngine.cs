using System.Net;
using System.Text.RegularExpressions;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Routing;

public class RoutingDecisionEngine : IRoutingDecisionEngine
{
    public RoutingDecision Evaluate(RoutingInput input, RoutingProfile profile)
    {
        // 1. Check Applications if processName is provided
        if (!string.IsNullOrWhiteSpace(input.ProcessName) && profile.Applications.Count > 0)
        {
            var cleanProcess = NormalizeProcessName(input.ProcessName);
            var appMatch = profile.Applications
                .Where(a => a.IsEnabled)
                .FirstOrDefault(a =>
                {
                    var appName = NormalizeProcessName(a.ExecutableName);
                    return string.Equals(appName, cleanProcess, StringComparison.OrdinalIgnoreCase);
                });

            if (appMatch != null)
            {
                return new RoutingDecision
                {
                    Target = appMatch.Target,
                    Reason = $"Matched application rule: {appMatch.DisplayName} ({appMatch.ExecutableName})",
                    MatchedRuleId = appMatch.Id,
                    Confidence = 1.0,
                    MatchedRulePriority = 850
                };
            }
        }

        // 2. Sort active rules by Priority DESC
        var activeRules = profile.Rules
            .Where(r => r.IsEnabled)
            .OrderByDescending(r => RoutingRuleOrder.Priority(r))
            .ToList();

        IPAddress? inputIp = null;
        if (!string.IsNullOrWhiteSpace(input.DestinationIp))
        {
            IPAddress.TryParse(input.DestinationIp, out inputIp);
        }
        else if (!string.IsNullOrWhiteSpace(input.DestinationHost) && IPAddress.TryParse(input.DestinationHost, out var parsedHostIp))
        {
            inputIp = parsedHostIp;
        }

        string? inputDomain = null;
        if (!string.IsNullOrWhiteSpace(input.DestinationHost) && inputIp == null)
        {
            inputDomain = input.DestinationHost.Trim().ToLowerInvariant();
        }

        // Build enabled ServiceOverrides lookup so group overrides apply consistently
        var serviceOverrides = profile.ServiceOverrides
            .Where(o => o.IsEnabled && !string.IsNullOrWhiteSpace(o.ServiceGroupId))
            .GroupBy(o => o.ServiceGroupId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last().Target, StringComparer.OrdinalIgnoreCase);

        foreach (var rule in activeRules)
        {
            if (MatchesRule(rule, inputDomain, inputIp, input.DestinationPort, input.Protocol, input.ProcessName))
            {
                var effectiveTarget = ResolveEffectiveTarget(rule, serviceOverrides);
                var effectivePriority = RoutingRuleOrder.Priority(rule);
                return new RoutingDecision
                {
                    Target = effectiveTarget,
                    Reason = $"Matched rule: {rule.Description ?? rule.MatchValue} ({rule.MatchType} '{rule.MatchValue}', priority {effectivePriority})",
                    MatchedRuleId = rule.Id,
                    Confidence = 1.0,
                    MatchedRulePriority = effectivePriority
                };
            }
        }

        // 3. Fallback target
        return new RoutingDecision
        {
            Target = profile.FallbackTarget,
            Reason = $"Fallback target for profile '{profile.Name}'",
            MatchedRuleId = null,
            Confidence = 0.5,
            MatchedRulePriority = 0
        };
    }

    public RoutingExplainResult ExplainRoute(string query, string? processName, RoutingProfile profile)
    {
        var steps = new List<string>();
        steps.Add($"Analyzing routing decision for query: '{query}', process: '{processName ?? "<none>"}', profile: '{profile.Name}' ({profile.PresetType})");

        var input = new RoutingInput
        {
            ProcessName = processName
        };

        var trimmedQuery = query?.Trim() ?? string.Empty;
        if (Uri.TryCreate(trimmedQuery, UriKind.Absolute, out var fullUri) && !string.IsNullOrEmpty(fullUri.Host) &&
            (fullUri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) || fullUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
        {
            trimmedQuery = fullUri.IsDefaultPort ? fullUri.Host : $"{fullUri.Host}:{fullUri.Port}";
            steps.Add($"Extracted target from URL: '{trimmedQuery}'");
        }

        if (IPAddress.TryParse(trimmedQuery, out var parsedIp))
        {
            input.DestinationIp = parsedIp.ToString();
            steps.Add($"Target identified as IP Address: {parsedIp}");
        }
        else if (trimmedQuery.StartsWith('[') && trimmedQuery.Contains("]:"))
        {
            var closeBracket = trimmedQuery.IndexOf(']');
            var hostPart = trimmedQuery[1..closeBracket];
            var portPart = trimmedQuery[(closeBracket + 2)..];
            input.DestinationIp = IPAddress.TryParse(hostPart, out var bracketIp) ? bracketIp.ToString() : null;
            if (input.DestinationIp == null) input.DestinationHost = hostPart;
            if (int.TryParse(portPart, out var port))
            {
                input.DestinationPort = port;
                steps.Add($"Target identified as IPv6/Host: '{hostPart}', Port: {port}");
            }
        }
        else
        {
            // Check if host contains port
            if (trimmedQuery.Count(c => c == ':') == 1)
            {
                var parts = trimmedQuery.Split(':');
                input.DestinationHost = parts[0];
                if (int.TryParse(parts[1], out var port))
                {
                    input.DestinationPort = port;
                    steps.Add($"Target identified as Host: '{input.DestinationHost}', Port: {port}");
                }
            }
            else
            {
                input.DestinationHost = trimmedQuery;
                steps.Add($"Target identified as Domain Name: '{input.DestinationHost}'");
            }
        }

        // Check Application matching
        if (!string.IsNullOrWhiteSpace(input.ProcessName))
        {
            var cleanProcess = NormalizeProcessName(input.ProcessName);
            var appMatch = profile.Applications
                .Where(a => a.IsEnabled)
                .FirstOrDefault(a => string.Equals(NormalizeProcessName(a.ExecutableName), cleanProcess, StringComparison.OrdinalIgnoreCase));

            if (appMatch != null)
            {
                steps.Add($"[MATCH] Process '{cleanProcess}' matched application rule '{appMatch.DisplayName}' -> Target: {appMatch.Target}");
                var decision = new RoutingDecision
                {
                    Target = appMatch.Target,
                    Reason = $"Matched application rule: {appMatch.DisplayName}",
                    MatchedRuleId = appMatch.Id,
                    Confidence = 1.0,
                    MatchedRulePriority = 850
                };

                return new RoutingExplainResult
                {
                    Query = query,
                    ProcessName = processName,
                    Decision = decision,
                    MatchedApplication = appMatch,
                    EvaluationSteps = steps
                };
            }
            else
            {
                steps.Add($"Process '{cleanProcess}' evaluated against {profile.Applications.Count} application rules: No match.");
            }
        }

        // Check Rules
        var activeRules = profile.Rules
            .Where(r => r.IsEnabled)
            .OrderByDescending(r => RoutingRuleOrder.Priority(r))
            .ToList();

        steps.Add($"Evaluating {activeRules.Count} enabled rules in priority order...");

        IPAddress? inputIp = null;
        if (!string.IsNullOrWhiteSpace(input.DestinationIp))
        {
            IPAddress.TryParse(input.DestinationIp, out inputIp);
        }
        else if (!string.IsNullOrWhiteSpace(input.DestinationHost) && IPAddress.TryParse(input.DestinationHost, out var parsedHostIp))
        {
            inputIp = parsedHostIp;
        }

        string? inputDomain = null;
        if (!string.IsNullOrWhiteSpace(input.DestinationHost) && inputIp == null)
        {
            inputDomain = input.DestinationHost.Trim().ToLowerInvariant();
        }

        var serviceOverrides = profile.ServiceOverrides
            .Where(o => o.IsEnabled && !string.IsNullOrWhiteSpace(o.ServiceGroupId))
            .GroupBy(o => o.ServiceGroupId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last().Target, StringComparer.OrdinalIgnoreCase);

        RoutingRule? matchedRule = null;
        RoutingTarget matchedTarget = profile.FallbackTarget;
        foreach (var rule in activeRules)
        {
            var matches = MatchesRule(rule, inputDomain, inputIp, input.DestinationPort, input.Protocol, input.ProcessName);
            if (matches)
            {
                matchedTarget = ResolveEffectiveTarget(rule, serviceOverrides);
                steps.Add($"[MATCH] Priority {RoutingRuleOrder.Priority(rule)}: {rule.MatchType}='{rule.MatchValue}' ({rule.Description}) -> Target: {matchedTarget}");
                matchedRule = rule;
                break;
            }
            else
            {
                // Detailed debug step for high priority rules or partial matches
                if (rule.Priority >= 900)
                {
                    steps.Add($"[SKIP] Priority {RoutingRuleOrder.Priority(rule)} ({rule.MatchType} '{rule.MatchValue}'): No match");
                }
            }
        }

        RoutingDecision finalDecision;
        if (matchedRule != null)
        {
            var effectivePriority = RoutingRuleOrder.Priority(matchedRule);
            finalDecision = new RoutingDecision
            {
                Target = matchedTarget,
                Reason = $"Matched rule: {matchedRule.Description ?? matchedRule.MatchValue} ({matchedRule.MatchType} '{matchedRule.MatchValue}', priority {effectivePriority})",
                MatchedRuleId = matchedRule.Id,
                Confidence = 1.0,
                MatchedRulePriority = effectivePriority
            };
        }
        else
        {
            var hasRuntimeGeoRules = activeRules.Any(r => r.MatchType is RoutingMatchType.GeoIP or RoutingMatchType.GeoSite);
            var geoNote = hasRuntimeGeoRules ? " (GeoIP/GeoSite rules are evaluated inside the VPN core at runtime)" : string.Empty;
            steps.Add($"[FALLBACK] No explicit domain/IP rule matched. Applying profile fallback -> Target: {profile.FallbackTarget}{geoNote}");
            finalDecision = new RoutingDecision
            {
                Target = profile.FallbackTarget,
                Reason = $"Fallback target for profile '{profile.Name}'{geoNote}",
                MatchedRuleId = null,
                Confidence = 0.5,
                MatchedRulePriority = 0
            };
        }

        return new RoutingExplainResult
        {
            Query = query,
            ProcessName = processName,
            Decision = finalDecision,
            MatchedRule = matchedRule,
            EvaluationSteps = steps
        };
    }

    private static RoutingTarget ResolveEffectiveTarget(RoutingRule rule, IReadOnlyDictionary<string, RoutingTarget> serviceOverrides)
    {
        if (!rule.IsUserCustom && !string.IsNullOrWhiteSpace(rule.ServiceGroupId) &&
            serviceOverrides.TryGetValue(rule.ServiceGroupId, out var overriddenTarget))
        {
            return overriddenTarget;
        }
        return rule.Target;
    }

    private static bool MatchesRule(RoutingRule rule, string? domain, IPAddress? ip, int? port, string? protocol, string? processName)
    {
        // 1. Port filter
        if (!string.IsNullOrWhiteSpace(rule.Port))
        {
            if (!port.HasValue || !MatchesPort(rule.Port, port.Value)) return false;
        }

        // 2. Protocol filter
        if (!string.IsNullOrWhiteSpace(rule.Protocol) && !string.IsNullOrWhiteSpace(protocol))
        {
            var protos = rule.Protocol.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (!protos.Any(p => string.Equals(p, protocol, StringComparison.OrdinalIgnoreCase))) return false;
        }

        // 3. Process filter
        if (rule.MatchType == RoutingMatchType.Process)
        {
            if (string.IsNullOrWhiteSpace(processName)) return false;
            var cleanProcess = NormalizeProcessName(processName);
            var cleanMatch = NormalizeProcessName(rule.MatchValue);
            return string.Equals(cleanProcess, cleanMatch, StringComparison.OrdinalIgnoreCase);
        }

        // 4. IP / CIDR Matching
        if (ip != null)
        {
            if (rule.MatchType == RoutingMatchType.IPExact)
            {
                if (IPAddress.TryParse(rule.MatchValue, out var ruleIp))
                {
                    return ip.Equals(ruleIp);
                }
            }
            else if (rule.MatchType == RoutingMatchType.CIDR)
            {
                return MatchesCidr(ip, rule.MatchValue);
            }
            else if (rule.MatchType == RoutingMatchType.GeoIP)
            {
                // GeoIP in engine evaluator for known special codes like 'private'
                if (rule.MatchValue.Equals("private", StringComparison.OrdinalIgnoreCase) ||
                    rule.MatchValue.Equals("lan", StringComparison.OrdinalIgnoreCase))
                {
                    return IsPrivateIp(ip);
                }
            }
        }

        // 5. Domain Matching
        if (!string.IsNullOrWhiteSpace(domain))
        {
            switch (rule.MatchType)
            {
                case RoutingMatchType.DomainExact:
                    return string.Equals(domain, rule.MatchValue.Trim(), StringComparison.OrdinalIgnoreCase);

                case RoutingMatchType.DomainSuffix:
                    var suffix = rule.MatchValue.Trim().TrimStart('.').ToLowerInvariant();
                    if (string.Equals(domain, suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                    if (domain.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                    return false;

                case RoutingMatchType.DomainKeyword:
                    var keyword = rule.MatchValue.Trim().ToLowerInvariant();
                    return domain.Contains(keyword, StringComparison.OrdinalIgnoreCase);

                case RoutingMatchType.DomainRegex:
                    try
                    {
                        return Regex.IsMatch(domain, rule.MatchValue, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
                    }
                    catch
                    {
                        return false;
                    }

                case RoutingMatchType.GeoSite:
                    // GeoSite tag matching (e.g. "geosite:google" or "google")
                    var tag = rule.MatchValue.Replace("geosite:", "", StringComparison.OrdinalIgnoreCase).ToLowerInvariant();
                    if (tag == "private" || tag == "lan")
                    {
                        return domain.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
                               domain.EndsWith(".lan", StringComparison.OrdinalIgnoreCase) ||
                               domain.EndsWith(".home", StringComparison.OrdinalIgnoreCase) ||
                               domain == "localhost";
                    }
                    break;
            }
        }

        return false;
    }

    private static bool MatchesPort(string portRule, int targetPort)
    {
        var parts = portRule.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            if (part.Contains('-'))
            {
                var range = part.Split('-');
                if (range.Length == 2 && int.TryParse(range[0], out var start) && int.TryParse(range[1], out var end))
                {
                    if (targetPort >= start && targetPort <= end) return true;
                }
            }
            else if (int.TryParse(part, out var singlePort))
            {
                if (targetPort == singlePort) return true;
            }
        }
        return false;
    }

    private static bool MatchesCidr(IPAddress ip, string cidr)
    {
        if (string.IsNullOrWhiteSpace(cidr)) return false;

        // Handle single IP without mask
        if (!cidr.Contains('/'))
        {
            if (IPAddress.TryParse(cidr, out var singleIp))
            {
                return ip.Equals(singleIp);
            }
            return false;
        }

        var parts = cidr.Split('/');
        if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var baseIp) || !int.TryParse(parts[1], out var prefixLength))
        {
            return false;
        }

        if (ip.AddressFamily != baseIp.AddressFamily) return false;

        var ipBytes = ip.GetAddressBytes();
        var baseBytes = baseIp.GetAddressBytes();
        var totalBits = ipBytes.Length * 8;

        if (prefixLength < 0 || prefixLength > totalBits) return false;

        var fullBytes = prefixLength / 8;
        for (int i = 0; i < fullBytes; i++)
        {
            if (ipBytes[i] != baseBytes[i]) return false;
        }

        var remainingBits = prefixLength % 8;
        if (remainingBits > 0)
        {
            byte mask = (byte)(0xFF << (8 - remainingBits));
            if ((ipBytes[fullBytes] & mask) != (baseBytes[fullBytes] & mask)) return false;
        }

        return true;
    }

    private static bool IsPrivateIp(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;

        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            // 10.0.0.0/8
            if (bytes[0] == 10) return true;
            // 172.16.0.0/12
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true;
            // 192.168.0.0/16
            if (bytes[0] == 192 && bytes[1] == 168) return true;
            // 127.0.0.0/8
            if (bytes[0] == 127) return true;
            // 169.254.0.0/16
            if (bytes[0] == 169 && bytes[1] == 254) return true;
        }
        else if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal) return true;
            // Unique local address fc00::/7
            if ((bytes[0] & 0xFE) == 0xFC) return true;
        }

        return false;
    }

    private static string NormalizeProcessName(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return string.Empty;
        var fileName = Path.GetFileName(processName).Trim();
        if (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return fileName;
        }
        return $"{fileName}.exe";
    }
}
