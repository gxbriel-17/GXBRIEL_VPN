using GXBRIEL.VPN.Domain.Enums;

namespace GXBRIEL.VPN.Domain.Models;

public sealed class RoutingProfile
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public RoutingPresetType PresetType { get; set; } = RoutingPresetType.SmartRussia;
    public string Description { get; set; } = string.Empty;
    public RoutingTarget FallbackTarget { get; set; } = RoutingTarget.Proxy;
    public bool IsDefault { get; set; }
    public bool IsBuiltIn { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public List<RoutingRule> Rules { get; set; } = new();
    public List<RoutingApplication> Applications { get; set; } = new();
    public List<RoutingServiceOverride> ServiceOverrides { get; set; } = new();
    public DnsRoutingSettings DnsSettings { get; set; } = new();
}

public sealed class RoutingRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string ProfileId { get; set; } = string.Empty;
    public int Priority { get; set; } = 500; // Higher = evaluated first
    public RoutingMatchType MatchType { get; set; } = RoutingMatchType.DomainSuffix;
    public string MatchValue { get; set; } = string.Empty;
    public RoutingTarget Target { get; set; } = RoutingTarget.Direct;
    public string? Port { get; set; }
    public string? Protocol { get; set; }
    public string? Description { get; set; }
    public string? ServiceGroupId { get; set; }
    public bool IsEnabled { get; set; } = true;
    public bool IsUserCustom { get; set; } = false;
}

public sealed class RoutingApplication
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string ProfileId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string ExecutableName { get; set; } = string.Empty;
    public string? ExecutablePath { get; set; }
    public RoutingTarget Target { get; set; } = RoutingTarget.Proxy;
    public bool IsEnabled { get; set; } = true;
}

public sealed class RoutingServiceOverride
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string ProfileId { get; set; } = string.Empty;
    public string ServiceGroupId { get; set; } = string.Empty;
    public RoutingTarget Target { get; set; } = RoutingTarget.Direct;
    public bool IsEnabled { get; set; } = true;
}

public sealed class DnsRoutingSettings
{
    public string ProfileId { get; set; } = string.Empty;
    public string DirectDnsServer { get; set; } = "77.88.8.8"; // Yandex DNS (fast regional CDN resolution)
    public string ProxyDnsServer { get; set; } = "https://1.1.1.1/dns-query"; // Encrypted DoH through proxy
    public string BootstrapDnsServer { get; set; } = "8.8.8.8"; // Resolves DoH domains without loops
    public bool EnableDnsHijack { get; set; } = true;
    public bool EnableDnsLeakProtection { get; set; } = true;
}

public sealed class RoutingInput
{
    public string? DestinationHost { get; set; }
    public string? DestinationIp { get; set; }
    public string? ProcessName { get; set; }
    public string? ProcessPath { get; set; }
    public int? DestinationPort { get; set; }
    public string? Protocol { get; set; } = "tcp";
}

public sealed class RoutingDecision
{
    public RoutingTarget Target { get; set; } = RoutingTarget.Direct;
    public string? MatchedRuleId { get; set; }
    public int MatchedRulePriority { get; set; }
    public string Reason { get; set; } = string.Empty;
    public double Confidence { get; set; } = 1.0;
}

public sealed class RoutingExplainResult
{
    public string Query { get; set; } = string.Empty;
    public string? ProcessName { get; set; }
    public RoutingDecision Decision { get; set; } = new();
    public RoutingRule? MatchedRule { get; set; }
    public RoutingApplication? MatchedApplication { get; set; }
    public List<string> EvaluationSteps { get; set; } = new();
}

public sealed class RoutingCompilationResult
{
    public string ConfigJson { get; set; } = string.Empty;
    public int AppliedRuleCount { get; set; }
    public List<string> AppliedRules { get; set; } = new();
    public List<string> UnsupportedRules { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public CoreCapabilities RequiredCapabilities { get; set; } = CoreCapabilities.None;
}

public sealed class DiscoveredApplication
{
    public string DisplayName { get; set; } = string.Empty;
    public string ExecutableName { get; set; } = string.Empty;
    public string? ExecutablePath { get; set; }
    public string? Category { get; set; }
    public bool IsRunning { get; set; }
}

public sealed class CuratedServiceGroup
{
    public string Id { get; set; } = string.Empty;
    public string ListId => Id;
    public string Version { get; set; } = "1.0.0";
    public string Provenance { get; set; } = "GXBRIEL Curated Russia Ruleset";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public RoutingTarget DefaultTarget { get; set; } = RoutingTarget.Direct;
    public List<string> Domains { get; set; } = new();
    public List<string> GeoSiteTags { get; set; } = new();
    public List<string> GeoIpTags { get; set; } = new();
    public List<string> Cidrs { get; set; } = new();
}
