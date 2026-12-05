using GXBRIEL.VPN.Domain.Enums;

namespace GXBRIEL.VPN.Domain.Models;

/// <summary>
/// Live status snapshot of the Private Route subsystem.
/// UI binds to this; it is updated on every state transition.
/// </summary>
public sealed class PrivateRouteStatus
{
    public PrivateRouteState State { get; set; } = PrivateRouteState.Disabled;

    // ── Entry (Public VPN node) ──────────────────────────────────────────────
    public string? EntryNodeId { get; set; }
    public string? EntryNodeAddress { get; set; }
    public string? EntryNodeDisplayName { get; set; }
    public string? EntryNodeCountry { get; set; }
    public ProxyProtocol? EntryProtocol { get; set; }
    public bool EntryConnected { get; set; }

    // ── Tor ─────────────────────────────────────────────────────────────────
    public int TorBootstrapPercent { get; set; }
    public bool TorVerified { get; set; }
    public string? TorExitIp { get; set; }
    public string? TorExitCountry { get; set; }
    public DateTime? LastTorVerificationAt { get; set; }

    // ── DNS ──────────────────────────────────────────────────────────────────
    public bool DnsProtected { get; set; }

    // ── Privacy Lock ─────────────────────────────────────────────────────────
    public bool PrivacyLockActive { get; set; }

    // ── Health ───────────────────────────────────────────────────────────────
    public string? StatusMessage { get; set; }
    public PrivateRouteErrorCategory? LastError { get; set; }
    public int RecoveryAttempt { get; set; }

    public bool IsTrafficAllowed =>
        State == PrivateRouteState.Connected ||
        State == PrivateRouteState.Degraded;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Error categories for structured recovery logic.
/// </summary>
public enum PrivateRouteErrorCategory
{
    None,
    EntryNodeFailed,
    TorStartFailed,
    TorBootstrapTimeout,
    TorRouteVerifyFailed,
    DnsProtectionFailed,
    PrivacyLockFailed,
    ConfigInvalid,
    UnsupportedNode,
    NetworkUnavailable,
    TorRuntimeMissing,
    TorRuntimeInvalid,
    SingBoxMissing,
    Unknown
}

/// <summary>
/// Options for Private Route behavior.
/// </summary>
public sealed class PrivateRouteOptions
{
    /// <summary>Allow LAN access while Private Route is active (192.168.x, 10.x, 172.16.x).</summary>
    public bool AllowLan { get; set; } = true;

    /// <summary>
    /// Maximum time (seconds) to wait for Tor bootstrap to complete.
    /// Tor bootstrapping can take 30–120 seconds on first run.
    /// </summary>
    public int TorBootstrapTimeoutSeconds { get; set; } = 120;

    /// <summary>Maximum recovery attempts before transitioning to Failed.</summary>
    public int MaxRecoveryAttempts { get; set; } = 3;

    /// <summary>Delay between recovery attempts.</summary>
    public TimeSpan RecoveryDelay { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Hysteresis: node switch only on hard failure (multiple consecutive failures).
    /// NOT on minor latency changes.
    /// </summary>
    public int NodeSwitchFailureThreshold { get; set; } = 3;
}

/// <summary>
/// Result of end-to-end Tor verification.
/// Stored after Connected state is reached.
/// </summary>
public sealed class TorVerificationResult
{
    public bool IsVerified { get; set; }
    public string? ExitIp { get; set; }
    public string? ExitCountry { get; set; }
    public bool TorProjectConfirmed { get; set; }
    public string? FailureReason { get; set; }
    public DateTime VerifiedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Three-level health report for Private Route.
/// All three must be OK for Connected state.
/// </summary>
public sealed class PrivateRouteHealthReport
{
    public bool EntryHealthOk { get; set; }
    public string? EntryFailureReason { get; set; }

    public bool TorHealthOk { get; set; }
    public int TorBootstrapPercent { get; set; }
    public string? TorFailureReason { get; set; }

    public bool InternetHealthOk { get; set; }
    public int InternetLatencyMs { get; set; } = -1;
    public string? InternetFailureReason { get; set; }

    public TorVerificationResult? Verification { get; set; }

    public bool AllHealthy => EntryHealthOk && TorHealthOk && InternetHealthOk;

    public DateTime MeasuredAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Compatibility evaluation result for a node in Private Route context.
/// </summary>
public sealed class PrivateRouteCompatibilityResult
{
    public bool IsCompatible { get; set; }
    public string NodeId { get; set; } = string.Empty;
    public string? IncompatibilityReason { get; set; }

    /// <summary>
    /// Compatibility score (0–100) for entry node selection.
    /// Higher = better for Private Route use.
    /// </summary>
    public int CompatibilityScore { get; set; }

    public static PrivateRouteCompatibilityResult Compatible(string nodeId, int score = 80) =>
        new() { IsCompatible = true, NodeId = nodeId, CompatibilityScore = score };

    public static PrivateRouteCompatibilityResult Incompatible(string nodeId, string reason) =>
        new() { IsCompatible = false, NodeId = nodeId, IncompatibilityReason = reason };
}

/// <summary>
/// Metadata about the Tor runtime installation.
/// </summary>
public sealed class TorRuntimeInfo
{
    public bool IsAvailable { get; set; }
    public string? ExecutablePath { get; set; }
    public string? DataDirectory { get; set; }
    public string? Version { get; set; }
    public string? UnavailableReason { get; set; }
}
