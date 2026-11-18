using GXBRIEL.VPN.Domain.Enums;

namespace GXBRIEL.VPN.Domain.Models;

public sealed class AutomationSettings
{
    public string Id { get; set; } = "singleton";
    public bool AutoSelectEnabled { get; set; } = true;
    public bool AutoFailoverEnabled { get; set; } = true;
    public bool BackgroundHealthEnabled { get; set; } = true;
    public bool SubscriptionAutoUpdateEnabled { get; set; } = true;
    public int SubscriptionUpdateIntervalMinutes { get; set; } = 60;
    public bool TestNewNodesAfterUpdate { get; set; } = true;
    public bool ExcludeDeadFromAuto { get; set; } = true;
    public int DeadNodeRetentionDays { get; set; } = 7; // 0=Never, 1, 7, 30
    public int HealthCheckIntervalMinutes { get; set; } = 30;
    public int FailureConfirmationCount { get; set; } = 3;
    public AutomationPreset Preset { get; set; } = AutomationPreset.Balanced;
    public List<string> PreferredCountries { get; set; } = new();
    public List<string> ExcludedCountries { get; set; } = new();
    public bool CleanupEnabled { get; set; } = true;
    public int CleanupIntervalHours { get; set; } = 24;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public void Normalize()
    {
        if (SubscriptionUpdateIntervalMinutes < 15) SubscriptionUpdateIntervalMinutes = 15;
        if (HealthCheckIntervalMinutes < 5) HealthCheckIntervalMinutes = 5;
        if (FailureConfirmationCount < 1) FailureConfirmationCount = 1;
        if (DeadNodeRetentionDays < 0) DeadNodeRetentionDays = 0;
        if (CleanupIntervalHours < 1) CleanupIntervalHours = 1;
    }
}

public sealed class AutomationPolicy
{
    public AutomationPreset Preset { get; set; } = AutomationPreset.Balanced;
    public string Name { get; set; } = "Balanced";
    public string Description { get; set; } = string.Empty;

    // Weights for candidate scoring
    public double LatencyWeight { get; set; } = 0.50;
    public double StabilityWeight { get; set; } = 0.50;
    public double ConfidenceWeight { get; set; } = 0.30;
    public double StreakPenaltyMultiplier { get; set; } = 1.0;

    // Selection criteria
    public double MinConfidenceRequirement { get; set; } = 20.0;
    public double MinScoreRequirement { get; set; } = 25.0;
    public bool AllowUnknownFallback { get; set; } = true;

    // Failover thresholds
    public double FailoverScoreHysteresisPercent { get; set; } = 20.0;
    public int FailoverLatencyReductionMs { get; set; } = 35;
    public int FailoverHoldDownSeconds { get; set; } = 180;
    public int MaxConsecutiveFailuresBeforeFailover { get; set; } = 3;

    // Quarantine & Cooldown (in seconds)
    public Dictionary<ProbeFailureType, int> BaseCooldownSeconds { get; set; } = new()
    {
        { ProbeFailureType.EndpointTimeout, 60 },
        { ProbeFailureType.HttpTimeout, 60 },
        { ProbeFailureType.ProxyConnectTimeout, 60 },
        { ProbeFailureType.EndpointRefused, 120 },
        { ProbeFailureType.EndpointUnreachable, 180 },
        { ProbeFailureType.TlsFailure, 300 },
        { ProbeFailureType.RealityHandshakeFailure, 300 },
        { ProbeFailureType.ProtocolHandshakeFailure, 300 },
        { ProbeFailureType.AuthenticationFailure, 7200 }, // 2 hours
        { ProbeFailureType.CoreConfigRejected, 86400 },   // 24 hours (until reimport)
        { ProbeFailureType.UnsupportedProtocol, 86400 },
        { ProbeFailureType.NoCompatibleCore, 86400 }
    };
}

public sealed class NodeQuarantine
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string NodeId { get; set; } = string.Empty;
    public ProbeFailureType FailureType { get; set; } = ProbeFailureType.Unknown;
    public string Reason { get; set; } = string.Empty;
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; } = DateTime.UtcNow.AddMinutes(5);
    public int FailureCount { get; set; } = 1;
    public bool IsActive { get; set; } = true;

    public bool IsExpired(DateTime? now = null) => (now ?? DateTime.UtcNow) >= ExpiresAt;
}

public sealed class HousekeepingPreview
{
    public int OrphanNodesCount { get; set; }
    public List<string> OrphanNodeIds { get; set; } = new();
    public int ExpiredHealthSamplesCount { get; set; }
    public int ExpiredEventsCount { get; set; }
    public int OldLogsCount { get; set; }
    public int TempDirectoriesCount { get; set; }
    public long EstimatedBytesReclaimable { get; set; }
    public List<string> ItemsSummary { get; set; } = new();
}

public sealed class HousekeepingExecutionResult
{
    public bool IsSuccess { get; set; } = true;
    public int DeletedNodesCount { get; set; }
    public int DeletedSamplesCount { get; set; }
    public int DeletedEventsCount { get; set; }
    public int DeletedLogsCount { get; set; }
    public int DeletedTempDirsCount { get; set; }
    public TimeSpan Duration { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class SubscriptionDiffResult
{
    public string SubscriptionId { get; set; } = string.Empty;
    public List<ProxyNode> AddedNodes { get; set; } = new();
    public List<string> RemovedNodeIds { get; set; } = new();
    public List<ProxyNode> ChangedNodes { get; set; } = new();
    public int UnchangedCount { get; set; }
}

public sealed class AutomationEvent
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public AutomationEventType EventType { get; set; } = AutomationEventType.PolicyChanged;
    public string? NodeId { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? Detail { get; set; }
}
