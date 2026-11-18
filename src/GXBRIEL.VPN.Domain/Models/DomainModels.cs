using GXBRIEL.VPN.Domain.Enums;

namespace GXBRIEL.VPN.Domain.Models;

public sealed class Subscription
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public int UpdateIntervalMinutes { get; set; } = 0; // 0 = disabled (manual only), > 0 = interval in minutes
    public SubscriptionFetchMode FetchMode { get; set; } = SubscriptionFetchMode.Auto;
    public DateTime? LastAttemptAt { get; set; }
    public DateTime? LastSuccessAt { get; set; }
    public DateTime? NextUpdateAt { get; set; }
    public int? LastHttpStatus { get; set; }
    public SubscriptionErrorType LastErrorType { get; set; } = SubscriptionErrorType.None;
    public string? LastErrorMessage { get; set; }
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public string? LastContentHash { get; set; }
    public int LastImportedNodeCount { get; set; }
    public int LastHealthySnapshotNodeCount { get; set; }
    public int SortOrder { get; set; }
    public bool AllowUntrustedCertificate { get; set; } = false;
    public string? CustomUserAgent { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class SubscriptionNodeSource
{
    public string SubscriptionId { get; set; } = string.Empty;
    public string NodeId { get; set; } = string.Empty;
    public string? SourceRemark { get; set; }
    public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;
}

public sealed class SubscriptionFetchResult
{
    public bool IsSuccess => ErrorType == SubscriptionErrorType.None && (StatusCode.HasValue && ((StatusCode.Value >= 200 && StatusCode.Value < 300) || StatusCode.Value == 304));
    public bool IsNotModified => StatusCode == 304;
    public int? StatusCode { get; set; }
    public string? Content { get; set; }
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public string? ContentHash { get; set; }
    public SubscriptionErrorType ErrorType { get; set; } = SubscriptionErrorType.None;
    public string? ErrorMessage { get; set; }
    public long ByteCount { get; set; }
    public string? AttemptDetails { get; set; }
}

public sealed class SubscriptionParseResult
{
    public List<ProxyNode> Nodes { get; set; } = [];
    public SubscriptionFormat Format { get; set; } = SubscriptionFormat.Unknown;
    public int TotalEntries { get; set; }
    public int TotalLines { get; set; }
    public int ParsedCount => Nodes.Count;
    public int SkippedCount { get; set; }
    public int DuplicateCount { get; set; }
    public int InvalidCount { get; set; }
    public int FailedCount { get; set; }
    public Dictionary<ProxyProtocol, int> ProtocolBreakdown { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
    public List<string> UnsupportedEntries { get; set; } = [];
    public Dictionary<string, string> Metadata { get; set; } = [];
}

public sealed class SubscriptionSyncResult
{
    public bool IsSuccess { get; set; }
    public string SubscriptionId { get; set; } = string.Empty;
    public int PreviousNodeCount { get; set; }
    public int ImportedNodeCount { get; set; }
    public int AddedNodeCount { get; set; }
    public int UpdatedNodeCount { get; set; }
    public int RemovedNodeCount { get; set; }
    public int PreservedActiveNodeCount { get; set; }
    public SubscriptionErrorType ErrorType { get; set; } = SubscriptionErrorType.None;
    public string? ErrorMessage { get; set; }
    public TimeSpan Duration { get; set; }
}

public sealed class NodeHealth
{
    public string NodeId { get; set; } = string.Empty;
    public NodeHealthStatus Status { get; set; } = NodeHealthStatus.Unknown;
    public DateTime? LastTestedAt { get; set; }
    public DateTime? LastSuccessAt { get; set; }
    public DateTime? LastFailureAt { get; set; }
    public string? LastFailureReason { get; set; }
    public ProbeFailureType LastFailureType { get; set; } = ProbeFailureType.None;
    public ProbeLevel LastLevelReached { get; set; } = ProbeLevel.None;
    public int SuccessCount { get; set; }
    public int FailureCount { get; set; }
    public int ConsecutiveSuccesses { get; set; }
    public int ConsecutiveFailures { get; set; }
    public int LastRttMs { get; set; } = -1;
    public int MedianRttMs { get; set; } = -1;
    public int P95RttMs { get; set; } = -1;
    public int JitterMs { get; set; } = -1;
    public double Availability1h { get; set; } = 1.0;
    public double Availability24h { get; set; } = 1.0;
    public double Availability7d { get; set; } = 1.0;
    public int Score { get; set; } = 0;
    public int Confidence { get; set; } = 0;
    public int SampleCount { get; set; }
    public string? PublicEgressIp { get; set; }
    public double SpeedMbps { get; set; } = 0;
}

public sealed class NodeHealthSample
{
    public long Id { get; set; }
    public string NodeId { get; set; } = string.Empty;
    public DateTime SampledAt { get; set; } = DateTime.UtcNow;
    public ProbeLevel LevelReached { get; set; } = ProbeLevel.None;
    public bool IsSuccess { get; set; }
    public ProbeFailureType FailureType { get; set; } = ProbeFailureType.None;
    public string? ErrorMessage { get; set; }
    public int EndpointLatencyMs { get; set; } = -1;
    public int ProxyLatencyMs { get; set; } = -1;
    public int HttpLatencyMs { get; set; } = -1;
    public int TotalLatencyMs { get; set; } = -1;
    public string? CoreId { get; set; }
    public string? CoreVersion { get; set; }
    public string? HealthTargetId { get; set; }
    public string? SessionId { get; set; }
}

public sealed class NodeProbeResult
{
    public string NodeId { get; set; } = string.Empty;
    public bool IsSuccess { get; set; }
    public NodeHealthStatus ResultStatus { get; set; } = NodeHealthStatus.Unknown;
    public ProbeLevel LevelReached { get; set; } = ProbeLevel.None;
    public ProbeFailureType FailureType { get; set; } = ProbeFailureType.None;
    public string? ErrorMessage { get; set; }
    public int EndpointLatencyMs { get; set; } = -1;
    public int ProxyHandshakeLatencyMs { get; set; } = -1;
    public int HttpLatencyMs { get; set; } = -1;
    public int TotalLatencyMs { get; set; } = -1;
    public string? CoreId { get; set; }
    public string? CoreVersion { get; set; }
    public string? HealthTarget { get; set; }
    public string? PublicEgressIp { get; set; }
    public double SpeedMbps { get; set; } = -1;
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}

public sealed class NodeScoreBreakdown
{
    public string NodeId { get; set; } = string.Empty;
    public int Score { get; set; }
    public int Confidence { get; set; }
    public double AvailabilityScore { get; set; }
    public double LatencyScore { get; set; }
    public double JitterScore { get; set; }
    public double FailurePenalty { get; set; }
    public double FreshnessHistoryScore { get; set; }
    public string Explanation { get; set; } = string.Empty;
}

public sealed class HealthTestSession
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? FinishedAt { get; set; }
    public HealthTestMode Mode { get; set; } = HealthTestMode.Full;
    public int TotalNodes { get; set; }
    public int CompletedNodes { get; set; }
    public int HealthyNodes { get; set; }
    public int DegradedNodes { get; set; }
    public int FailedNodes { get; set; }
    public int SkippedNodes { get; set; }
    public bool IsCancelled { get; set; }
    public int Concurrency { get; set; }
}

public sealed class HealthProgress
{
    public string SessionId { get; set; } = string.Empty;
    public int Total { get; set; }
    public int Queued { get; set; }
    public int Testing { get; set; }
    public int Passed { get; set; }
    public int Failed { get; set; }
    public int Skipped { get; set; }
    public double NodesPerSecond { get; set; }
    public string? CurrentNodeName { get; set; }
}

public sealed class SystemProxySnapshot
{
    public bool ProxyEnable { get; set; }
    public string? ProxyServer { get; set; }
    public string? ProxyOverride { get; set; }
    public string? AutoConfigURL { get; set; }
    public DateTime CapturedAt { get; set; } = DateTime.UtcNow;
    public bool IsManagedByGxbriel { get; set; }
}

public sealed class DesiredState
{
    public ConnectionState DesiredVpnState { get; set; } = ConnectionState.Disconnected;
    public ConnectionMode DesiredConnectionMode { get; set; } = ConnectionMode.SystemProxy;
    public bool AutoEnabled { get; set; } = true;
    public string? SelectedRoutingPreset { get; set; } = "BypassLanAndChina";
    public string? ActiveNodeId { get; set; }
    public string? LastKnownWorkingNodeId { get; set; }
    public bool StartWithWindows { get; set; } = false;
    public bool StartMinimizedToTray { get; set; } = true;

    // ── Private Route ────────────────────────────────────────────────────────
    /// <summary>
    /// Whether the user has Private Route mode enabled.
    /// INV-09: Persisted across application restarts. Never silently disabled.
    /// </summary>
    public bool PrivateRouteEnabled { get; set; } = false;
    /// <summary>Last successfully used Private Route entry node ID (for startup restore).</summary>
    public string? PrivateRouteEntryNodeId { get; set; }
    /// <summary>Whether to allow LAN access while Private Route is active.</summary>
    public bool PrivateRouteAllowLan { get; set; } = true;
    // ────────────────────────────────────────────────────────────────────────

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class TunOptions
{
    public string InterfaceName { get; set; } = "wintun";
    public string Inet4Address { get; set; } = "172.19.0.1/30";
    public string? Inet6Address { get; set; } = null;
    public bool AutoRoute { get; set; } = true;
    public bool StrictRoute { get; set; } = true;
    public string Stack { get; set; } = "gvisor";
    public int Mtu { get; set; } = 9000;
    public bool Sniff { get; set; } = true;
    public bool DnsLeakProtection { get; set; } = true;
    public List<string> DnsServers { get; set; } = ["1.1.1.1", "8.8.8.8"];
}

