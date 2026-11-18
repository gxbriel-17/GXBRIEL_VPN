using GXBRIEL.VPN.Domain.Enums;

namespace GXBRIEL.VPN.Domain.Models;

/// <summary>
/// Manifest and metadata definition for a proxy/VPN core engine.
/// Provides a single declarative source of truth for repository, naming,
/// compatibility, execution arguments, capabilities, and update strategies.
/// </summary>
public sealed class CoreDefinition
{
    public string Id { get; set; } = string.Empty;
    public string CoreId => Id;
    public string DisplayName { get; set; } = string.Empty;
    public CoreCategory Category { get; set; } = CoreCategory.Universal;

    // ── Repository & Release ──────────────────────────────────────────────────
    public string RepositoryOwner { get; set; } = string.Empty;
    public string RepositoryName { get; set; } = string.Empty;
    public string OfficialRepository => string.IsNullOrWhiteSpace(WebUrl)
        ? $"https://github.com/{RepositoryOwner}/{RepositoryName}"
        : WebUrl;
    public string License { get; set; } = string.Empty;
    public ReleaseProviderType ReleaseProvider { get; set; } = ReleaseProviderType.GitHub;
    public ReleaseChannel ReleaseChannel { get; set; } = ReleaseChannel.Stable;
    public string? ReleaseApiUrl { get; set; }
    public string? WebUrl { get; set; }

    // ── Executable & Platforms ────────────────────────────────────────────────
    public List<string> ExecutableNames { get; set; } = [];
    public List<TargetOsPlatform> SupportedPlatforms { get; set; } = [TargetOsPlatform.Windows];
    public List<TargetCpuArchitecture> SupportedArchitectures { get; set; } = [TargetCpuArchitecture.X64, TargetCpuArchitecture.Arm64];

    // ── Capabilities & Protocols ──────────────────────────────────────────────
    public CoreCapabilities Capabilities { get; set; } = CoreCapabilities.None;
    public HashSet<ProxyProtocol> SupportedProtocols { get; set; } = [];
    public HashSet<TransportType> SupportedTransports { get; set; } = [];
    public HashSet<SecurityType> SupportedSecurities { get; set; } = [];

    // ── Configuration & Execution ─────────────────────────────────────────────
    public ConfigFormat ConfigFormat { get; set; } = ConfigFormat.Json;
    public string VersionCommand { get; set; } = "version";
    public string AssetResolver { get; set; } = "explicit-pattern";
    public string ExtractionStrategy { get; set; } = "safe-zip";
    public string? VersionRegex { get; set; }
    public string LaunchArgumentsTemplate { get; set; } = "run -c {0}";
    public string? TestConfigArgumentsTemplate { get; set; }
    public Dictionary<string, string> EnvironmentVariables { get; set; } = [];

    // ── Feature Flags ─────────────────────────────────────────────────────────
    public bool SupportsTun => Capabilities.HasFlag(CoreCapabilities.Tun);
    public bool SupportsSystemProxy => Capabilities.HasFlag(CoreCapabilities.SystemProxy);
    public bool SupportsRouting => Capabilities.HasFlag(CoreCapabilities.Routing);
    public bool SupportsNativeUrlTest => Capabilities.HasFlag(CoreCapabilities.NativeUrlTest);
    public bool SupportsTrafficStatsApi => Capabilities.HasFlag(CoreCapabilities.TrafficStatsApi);

    // ── Strategies ────────────────────────────────────────────────────────────
    public ExtractionType DefaultExtractionType { get; set; } = ExtractionType.Zip;
    public string? AssetPatternWindowsX64 { get; set; }
    public string? AssetPatternWindowsArm64 { get; set; }
    public bool AllowPrerelease { get; set; }
    public PackageInstallMode InstallMode { get; set; } = PackageInstallMode.OnDemand;
    public string? BundledVersion { get; set; }
    public string? InstalledVersion { get; set; }
    public string? KnownGoodVersion { get; set; }
    public string? CandidateVersion { get; set; }

    // ── Status & State ────────────────────────────────────────────────────────
    public bool Enabled { get; set; } = true;
    public bool IsPrimary { get; set; }
    public int PriorityOrder { get; set; } = 100;

    /// <summary>
    /// Checks if this core supports the given combination of protocol, transport, and security.
    /// </summary>
    public bool Supports(ProxyProtocol protocol, TransportType transport, SecurityType security)
    {
        if (!SupportedProtocols.Contains(protocol))
            return false;

        if (SupportedTransports.Count > 0 && !SupportedTransports.Contains(transport))
            return false;

        if (SupportedSecurities.Count > 0 && !SupportedSecurities.Contains(security))
            return false;

        return true;
    }

    /// <summary>
    /// Checks if this core has the specified capability flag.
    /// </summary>
    public bool Supports(CoreCapabilities capability)
    {
        return (Capabilities & capability) == capability;
    }
}
