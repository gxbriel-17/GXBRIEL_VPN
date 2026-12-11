using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Contracts;

public sealed class FailoverOptions
{
    public bool EnableAutoFailover { get; set; } = true;
    public int HealthMonitorIntervalSeconds { get; set; } = 30;
    public int FailureConfirmationThreshold { get; set; } = 2;
    public double MinimumRelativeImprovement { get; set; } = 0.20; // 20% score improvement required to switch
    public int MinimumAbsoluteImprovementMs { get; set; } = 35; // 35ms lower latency required to switch
    public int MinimumCandidateConfidence { get; set; } = 40;
    public TimeSpan PerformanceSwitchHoldDown { get; set; } = TimeSpan.FromMinutes(3);
    public int MaxCandidatesPerAttempt { get; set; } = 3;
    public int CandidateVerificationTimeoutSeconds { get; set; } = 8;
    public int OverallConnectionTimeoutSeconds { get; set; } = 60;
    public TimeSpan CooldownAuthenticationFailure { get; set; } = TimeSpan.FromMinutes(30);
    public TimeSpan CooldownTimeoutFailure { get; set; } = TimeSpan.FromMinutes(5);
    public TimeSpan CooldownGenericFailure { get; set; } = TimeSpan.FromMinutes(5);
}

public sealed class ActiveConnectionEvent
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public ActiveConnectionEventType EventType { get; set; }
    public string? FromNodeId { get; set; }
    public string? ToNodeId { get; set; }
    public string? CoreId { get; set; }
    public string? Reason { get; set; }
    public ProbeFailureType FailureType { get; set; } = ProbeFailureType.None;
    public int DurationMs { get; set; }
}

public sealed class ActiveConnectionStatus
{
    public ConnectionState State { get; set; } = ConnectionState.Disconnected;
    public ProxyNode? ActiveNode { get; set; }
    public string? ActiveCoreId { get; set; }
    public int LocalHttpPort { get; set; }
    public int LocalSocksPort { get; set; }
    public DateTime? ConnectedAt { get; set; }
    public TimeSpan SessionDuration => ConnectedAt.HasValue ? DateTime.UtcNow - ConnectedAt.Value : TimeSpan.Zero;
    public int CurrentLatencyMs { get; set; } = -1;
    public int CurrentScore { get; set; }
    public int CurrentConfidence { get; set; }
    public string? ActiveBinaryPath { get; set; }
    public string? StatusDetails { get; set; }
    public bool KillSwitchActive { get; set; }
}

public interface IActiveConnectionEventRepository
{
    Task AddEventAsync(ActiveConnectionEvent ev, CancellationToken ct = default);
    Task<IReadOnlyList<ActiveConnectionEvent>> GetRecentEventsAsync(int limit = 50, CancellationToken ct = default);
}

public interface IJobObject : IDisposable
{
    bool AssignProcess(System.Diagnostics.Process process);
}

public interface IJobObjectFactory
{
    IJobObject? CreateJobObject();
}

public interface IConnectionModeController
{
    ConnectionMode Mode { get; }
    Task ApplyRoutingAsync(int localHttpPort, int localSocksPort, CancellationToken ct = default);
    Task RestoreRoutingAsync(CancellationToken ct = default);
}

public interface IActiveConnectionMonitor : IAsyncDisposable, IDisposable
{
    event Action<int>? LatencySampled;
    event Action<ProbeFailureType, string>? FailureDetected;

    bool IsMonitoring { get; }
    void StartMonitoring(int localHttpPort, FailoverOptions options);
    void StopMonitoring();
    Task<bool> ProbeCurrentConnectionAsync(int localHttpPort, int timeoutSeconds, bool raiseEvents = true, CancellationToken ct = default);
    async Task<ConnectionProbeResult> ProbeCurrentConnectionDetailedAsync(int localHttpPort, int timeoutSeconds, CancellationToken ct = default)
    {
        var connected = await ProbeCurrentConnectionAsync(localHttpPort, timeoutSeconds, raiseEvents: false, ct);
        return connected ? ConnectionProbeResult.Connected : ConnectionProbeResult.Failed("HTTPS verification through the proxy failed.");
    }
}

public sealed record ConnectionProbeResult(bool IsConnected, string? FailureReason = null, int LatencyMs = 0)
{
    public static ConnectionProbeResult Connected { get; } = new(true);
    public static ConnectionProbeResult ConnectedIn(int latencyMs) => new(true, null, latencyMs);
    public static ConnectionProbeResult Failed(string reason) => new(false, reason);
}

public interface IConnectionCoordinator : IAsyncDisposable, IDisposable
{
    event Action<NodeHealth>? ActiveNodeHealthChanged;
    event Action<ActiveConnectionStatus>? StateChanged;
    event Action<ActiveConnectionEvent>? EventRecorded;
    event Action<string, string>? NodeDeadDetected;

    ActiveConnectionStatus CurrentStatus { get; }
    string? ActiveRoutingProfileId { get; }
    bool IsAutoMode { get; }
    bool KillSwitchEnabled { get; set; }

    void SetCountryFilter(string? country);
    void SetAutoFailoverEnabled(bool enabled);
    void SetKillSwitchEnabled(bool enabled);
    void ConfigureAutomationPolicy(AutomationPolicy policy, bool excludeDeadFromAuto = true) { }
    void SetConnectionModeController(IConnectionModeController modeController);
    Task<bool> ConnectAutoAsync(AutoSelectionOptions? autoOptions = null, CancellationToken ct = default);
    Task<bool> ConnectNodeAsync(string nodeId, CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);
    Task<bool> TriggerFailoverAsync(string reason, CancellationToken ct = default);
    Task<IReadOnlyList<ActiveConnectionEvent>> GetRecentEventsAsync(int limit = 50, CancellationToken ct = default);
    Task SetRoutingProfileAsync(string profileId, CancellationToken ct = default);
}

public interface ISystemProxyManager
{
    Task<SystemProxySnapshot> CaptureSnapshotAsync(CancellationToken ct = default);
    Task ApplyProxyAsync(int httpPort, int socksPort, string? bypassList = null, CancellationToken ct = default);
    Task RestoreSnapshotAsync(SystemProxySnapshot? snapshot = null, CancellationToken ct = default);
    Task<bool> DetectAndRecoverStaleProxyAsync(CancellationToken ct = default);
    Task NotifyWinINetAsync(CancellationToken ct = default);
}

public interface IDesiredStateService
{
    Task<DesiredState> GetDesiredStateAsync(CancellationToken ct = default);
    Task SaveDesiredStateAsync(DesiredState state, CancellationToken ct = default);
}

public interface IStartupManager
{
    bool IsStartupEnabled();
    void EnableStartup(bool silent = true);
    void DisableStartup();
}

public interface IAppLifecycleCoordinator : IAsyncDisposable, IDisposable
{
    Task InitializeOnStartupAsync(bool isSilentLaunch, CancellationToken ct = default);
    Task ShutdownAsync(CancellationToken ct = default);
}

public interface ITunModeController : IConnectionModeController
{
    Task<bool> IsWintunInstalledAsync(CancellationToken ct = default);
    Task<bool> HasAdministratorPrivilegesAsync(CancellationToken ct = default);
    Task CleanupStaleTunAdaptersAsync(CancellationToken ct = default);
}


