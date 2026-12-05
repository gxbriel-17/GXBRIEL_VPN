using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.PrivateRoute;

/// <summary>
/// Manages the Tor runtime executable: locate, verify, start, stop.
/// Does NOT manage Tor configuration — that's PrivateRouteConfigBuilder's job.
/// </summary>
public interface ITorRuntimeManager
{
    /// <summary>Get info about the currently available Tor runtime.</summary>
    TorRuntimeInfo GetRuntimeInfo();

    /// <summary>
    /// Verify the Tor executable exists and is valid.
    /// Does NOT run it — just checks presence.
    /// </summary>
    Task<bool> IsRuntimeAvailableAsync(CancellationToken ct = default);

    /// <summary>Return the absolute path to tor.exe, or null if not found.</summary>
    string? LocateExecutable();

    /// <summary>Return the absolute path to the persistent Tor data directory.</summary>
    string GetDataDirectory();

    /// <summary>Return Tor version string (e.g. "0.4.8.13").</summary>
    Task<string?> GetVersionAsync(CancellationToken ct = default);

    /// <summary>Terminate orphaned tor processes and clean stale lock files.</summary>
    void CleanStaleState();

    /// <summary>Locate bundled Tor geoip and geoip6 files.</summary>
    (string? GeoIpPath, string? GeoIpv6Path) LocateGeoIpFiles();
}

/// <summary>
/// Evaluates whether a ProxyNode is compatible with Private Route as an entry node.
/// Only TCP-based protocols that sing-box can route through as a detour are compatible.
/// </summary>
public interface IPrivateRouteCompatibilityEvaluator
{
    /// <summary>
    /// Evaluate a single node.
    /// Returns Incompatible for UDP-based protocols (Hysteria2, TUIC, WireGuard)
    /// since Tor detour requires TCP transport to the VPN entry.
    /// </summary>
    PrivateRouteCompatibilityResult Evaluate(ProxyNode node);

    /// <summary>
    /// Filter and rank a list of nodes by Private Route compatibility score.
    /// Returns only compatible nodes, sorted best-first.
    /// </summary>
    IReadOnlyList<ProxyNode> FilterAndRank(IEnumerable<ProxyNode> nodes);
}

/// <summary>
/// Builds the sing-box JSON configuration for Private Route mode.
/// Architecture: socks-inbound → tor-outbound (detour=vpn-entry) → vpn-entry-outbound
///
/// Security requirements:
/// - UDP blocked at route level (Tor is TCP-only)
/// - DNS goes through Tor
/// - No direct outbound in routing rules
/// </summary>
public interface IPrivateRouteConfigBuilder
{
    /// <summary>
    /// Generate a validated sing-box config for Private Route.
    /// Throws if the node is incompatible.
    /// </summary>
    /// <param name="entryNode">The public VPN node to use as Tor's upstream transport.</param>
    /// <param name="socksPort">Local SOCKS port for private traffic (e.g. 17480).</param>
    /// <param name="torExePath">Absolute path to tor.exe.</param>
    /// <param name="torDataDir">Absolute path to persistent Tor data directory.</param>
    /// <param name="allowLan">Whether to allow LAN traffic bypass.</param>
    Task<string> BuildConfigJsonAsync(
        ProxyNode entryNode,
        int socksPort,
        string torExePath,
        string torDataDir,
        bool allowLan = true,
        string? geoIpPath = null,
        string? geoIpv6Path = null,
        CancellationToken ct = default);

    /// <summary>
    /// Validate a generated config using `sing-box check`.
    /// Returns (IsValid, output).
    /// </summary>
    Task<(bool IsValid, string Output)> ValidateConfigAsync(
        string configPath,
        CancellationToken ct = default);
}

/// <summary>
/// Provides three-level health checking for Private Route:
/// 1. EntryHealth — VPN entry node reachable
/// 2. TorHealth — Tor circuit built
/// 3. PrivateInternetHealth — real HTTP request through private route succeeds
/// </summary>
public interface IPrivateRouteHealthService
{
    /// <summary>
    /// Run all three health checks.
    /// Returns AllHealthy only if all pass.
    /// </summary>
    Task<PrivateRouteHealthReport> CheckAsync(
        int privateSocksPort,
        CancellationToken ct = default);

    /// <summary>
    /// Perform Tor verification: make HTTP request through private SOCKS,
    /// check if exit IP is a Tor exit relay.
    /// </summary>
    Task<TorVerificationResult> VerifyTorAsync(
        int privateSocksPort,
        CancellationToken ct = default);
}

/// <summary>Optional interface allowing the orchestrator to supply current entry/physical IPs for leak detection.</summary>
public interface IPrivateRouteTargetAwareHealthService
{
    void UpdateKnownIps(string? entryIp, string? physicalIp);
}

/// <summary>
/// Guards against DNS leaks in Private Route mode.
/// Ensures no user DNS queries reach system DNS or physical NIC DNS.
/// </summary>
public interface IDnsLeakGuard
{
    /// <summary>Activate DNS protection: all DNS must go through the private route.</summary>
    Task ActivateAsync(CancellationToken ct = default);

    /// <summary>Deactivate DNS protection (when Private Route stops).</summary>
    Task DeactivateAsync(CancellationToken ct = default);

    /// <summary>Returns true if DNS protection is currently active.</summary>
    bool IsActive { get; }
}

/// <summary>
/// WFP-based Privacy Lock (kill switch) for Private Route.
///
/// When ACTIVE: only GX process connections to the VPN entry IP are permitted
/// on the physical NIC. All other Internet traffic is BLOCKED.
///
/// Allows:
/// - GX sing-box → selected VPN entry server IP (TCP)
/// - Loopback (127.0.0.0/8)
/// - LAN (192.168.x, 10.x, 172.16.x) if allowLan=true
///
/// Blocks:
/// - All other outbound Internet traffic
///
/// IMPORTANT: Must not use fragile PowerShell/netsh commands as the primary mechanism.
/// Uses Windows Filtering Platform (WFP) directly.
/// </summary>
public interface IPrivacyLockService : IAsyncDisposable
{
    bool IsActive { get; }

    /// <summary>
    /// Engage Privacy Lock.
    /// Call BEFORE establishing the VPN entry connection.
    /// </summary>
    /// <param name="entryServerIp">The VPN entry server IP to allow through.</param>
    /// <param name="allowLan">Whether to allow LAN subnet access.</param>
    Task EngageAsync(string entryServerIp, bool allowLan = true, CancellationToken ct = default);

    /// <summary>
    /// Update the allowed VPN entry IP (e.g., when switching nodes).
    /// Does NOT temporarily disengage lock during update.
    /// </summary>
    Task UpdateEntryServerAsync(string newEntryServerIp, CancellationToken ct = default);

    /// <summary>
    /// Disengage Privacy Lock (user explicitly stopped Private Route).
    /// </summary>
    Task DisengageAsync(CancellationToken ct = default);
}

/// <summary>
/// The main orchestrator for Private Route.
/// Owns the state machine, recovery logic, and coordinates all sub-services.
///
/// UI subscribes to StateChanged. UI does NOT start processes directly.
/// </summary>
public interface IPrivateRouteOrchestrator : IAsyncDisposable
{
    /// <summary>Fired on every state transition with the new status snapshot.</summary>
    event Action<PrivateRouteStatus>? StateChanged;

    /// <summary>Current snapshot of Private Route status.</summary>
    PrivateRouteStatus CurrentStatus { get; }

    /// <summary>
    /// Attempt to start Private Route with the given entry node.
    /// If entryNodeId is null, AutoNodeSelector will choose the best compatible node.
    /// </summary>
    Task StartAsync(string? entryNodeId = null, CancellationToken ct = default);

    /// <summary>
    /// Stop Private Route gracefully.
    /// Disengages Privacy Lock after traffic is safely stopped.
    /// </summary>
    Task StopAsync(CancellationToken ct = default);

    /// <summary>
    /// Triggered when the underlying entry node fails.
    /// Orchestrator handles recovery: BLOCK → select new node → verify → UNBLOCK.
    /// </summary>
    Task TriggerRecoveryAsync(string reason, CancellationToken ct = default);

    /// <summary>Run diagnostics and return a structured report.</summary>
    Task<PrivateRouteDiagnosticReport> RunDiagnosticsAsync(CancellationToken ct = default);

    /// <summary>Optional country filter for automatic entry node selection.</summary>
    void SetCountryFilter(string? countryCode) { }

    /// <summary>Optional LAN access preference for Private Route.</summary>
    void SetAllowLan(bool allowLan) { }
}

/// <summary>Structured diagnostic report for the diagnostics panel.</summary>
public sealed class PrivateRouteDiagnosticReport
{
    public bool TorRuntimeAvailable { get; set; }
    public bool SingBoxAvailable { get; set; }
    public bool EntryCompatible { get; set; }
    public bool EntryConnected { get; set; }
    public bool TorBootstrapped { get; set; }
    public bool DnsProtected { get; set; }
    public bool TorVerified { get; set; }
    public bool ExitIpObtained { get; set; }
    public bool PrivacyLockActive { get; set; }
    public bool RouteIntegrityOk { get; set; }

    public string? TorVersion { get; set; }
    public string? ExitIp { get; set; }
    public string? ExitCountry { get; set; }
    public bool TorProjectConfirmed { get; set; }
    public string? EntryNodeSummary { get; set; }

    public List<string> Warnings { get; set; } = new();
    public List<string> Failures { get; set; } = new();

    public int PassedChecks => new[]
    {
        TorRuntimeAvailable, SingBoxAvailable, EntryCompatible, EntryConnected,
        TorBootstrapped, DnsProtected, TorVerified, ExitIpObtained, PrivacyLockActive, RouteIntegrityOk
    }.Count(x => x);

    public int TotalChecks => 10;

    public string Summary => $"{PassedChecks}/{TotalChecks} checks passed";
}
