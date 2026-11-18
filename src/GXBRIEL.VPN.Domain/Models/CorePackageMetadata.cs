using GXBRIEL.VPN.Domain.Enums;

namespace GXBRIEL.VPN.Domain.Models;

/// <summary>
/// Persisted pointer and version metadata for an installed core package.
/// Serialized into <c>runtime/cores/{coreId}/current.json</c>.
/// </summary>
public sealed class CorePackageMetadata
{
    public string CoreId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public CoreInstallState State { get; set; } = CoreInstallState.NotInstalled;
    public ReleaseChannel ReleaseChannel { get; set; } = ReleaseChannel.Stable;
    public string? CurrentVersion { get; set; }
    public string? CurrentExecutablePath { get; set; }
    public string? CurrentExecutableSha256 { get; set; }
    public string? KnownGoodVersion { get; set; }
    public string? KnownGoodExecutablePath { get; set; }
    public string? KnownGoodExecutableSha256 { get; set; }
    public string? CandidateVersion { get; set; }
    public string? CandidateExecutablePath { get; set; }
    public string? CandidateExecutableSha256 { get; set; }
    public List<string> InstalledVersions { get; set; } = [];
    public bool IsPinned { get; set; }
    public string? PinnedVersion { get; set; }
    public bool SmokeTestPassed { get; set; }
    public DateTime? LastVerifiedAt { get; set; }
    public DateTime? LastUpdateCheckAt { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public List<CorePackageEvent> Events { get; set; } = [];
}

public sealed class CoreReleaseInfo
{
    public string TagName { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public bool IsPrerelease { get; set; }
    public bool IsDraft { get; set; }
    public DateTime PublishedAt { get; set; }
    public string ReleaseUrl { get; set; } = string.Empty;
    public string? ETag { get; set; }
    public DateTimeOffset? LastModified { get; set; }
    public List<CoreReleaseAsset> Assets { get; set; } = [];
    public Dictionary<string, string> Checksums { get; set; } = [];
}

public sealed class CoreReleaseAsset
{
    public string Name { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public long Size { get; set; }
    public string? ContentType { get; set; }
    public string? Sha256 { get; set; }
    public bool IsChecksumAsset { get; set; }
}

public sealed class CorePackageEvent
{
    public CorePackageEventType EventType { get; set; }
    public string CoreId { get; set; } = string.Empty;
    public string? Version { get; set; }
    public string Message { get; set; } = string.Empty;
    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
}

public sealed class CoreCompatibilityRecord
{
    public string CoreId { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public ProxyProtocol Protocol { get; set; }
    public TransportType Transport { get; set; }
    public SecurityType Security { get; set; }
    public ConnectionMode Mode { get; set; }
    public bool ConfigValidationPassed { get; set; }
    public bool RealConnectivityPassed { get; set; }
    public bool TunPassed { get; set; }
    public DateTime VerifiedAt { get; set; } = DateTime.UtcNow;
}

public sealed class ResourcePackage
{
    public string Id { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Provenance { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string? Hash { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public CoreInstallState State { get; set; } = CoreInstallState.NotInstalled;
}
