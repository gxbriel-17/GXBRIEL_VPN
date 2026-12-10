namespace GXBRIEL.VPN.Domain.Enums;

public enum ProxyProtocol
{
    Unknown,
    Vless,
    Vmess,
    Trojan,
    Shadowsocks,
    Hysteria2,
    Hysteria,
    Tuic,
    Wireguard,
    Naive,
    Juicity,
    Brook,
    Mieru,
    OverTls,
    ShadowQuic,
    Socks,
    Http
}

public enum TransportType
{
    Tcp,
    Kcp,
    Ws,
    Grpc,
    HttpUpgrade,
    Xhttp,
    Quic
}

public enum SecurityType
{
    None,
    Tls,
    Reality
}

public enum ConnectionMode
{
    SystemProxy,
    Tun
}

public enum CoreCategory
{
    Universal,
    Dedicated
}

public enum ConfigFormat
{
    Json,
    Yaml,
    CustomCli,
    Toml
}

public enum RoutingPresetType
{
    SmartRussia,
    FullVpn,
    SelectedApps,
    Advanced
}

public enum RoutingMatchType
{
    ExactDomain,
    DomainExact = ExactDomain,
    DomainSuffix,
    DomainKeyword,
    DomainRegex,
    GeoSite,
    IP,
    IPExact = IP,
    CIDR,
    GeoIP,
    ProcessName,
    Process = ProcessName,
    ProcessPath,
    Port,
    NetworkProtocol
}

public enum RoutingTarget
{
    Direct,
    Proxy,
    Block,
    /// <summary>Routes through Tor after the VPN entry node. Fail-closed: if route breaks, traffic is BLOCKED.</summary>
    Private
}

/// <summary>
/// Private Route state machine states.
/// IMPORTANT: Connected is the ONLY state where private traffic is allowed through.
/// All other non-Disabled states are fail-closed: traffic is BLOCKED.
/// </summary>
public enum PrivateRouteState
{
    /// <summary>Private Route is off. Normal Standard/Direct routing applies.</summary>
    Disabled,
    /// <summary>Initiating Private Route setup. Privacy Lock NOT yet active.</summary>
    Preparing,
    /// <summary>AutoNodeSelector evaluating compatible entry nodes.</summary>
    SelectingEntryNode,
    /// <summary>Starting the VPN entry outbound (sing-box running).</summary>
    StartingVpn,
    /// <summary>VPN entry up. Launching tor.exe.</summary>
    StartingTor,
    /// <summary>tor.exe running. Waiting for Tor circuit bootstrap (0→100%).</summary>
    TorBootstrapping,
    /// <summary>Performing end-to-end verification: DNS, IP, Tor check.</summary>
    VerifyingRoute,
    /// <summary>ONLY state where private traffic is allowed. All checks passed.</summary>
    Connected,
    /// <summary>Transient failure detected. Privacy Lock ACTIVE. Attempting recovery.</summary>
    Reconnecting,
    /// <summary>Partially operational. Traffic allowed with reduced reliability warning.</summary>
    Degraded,
    /// <summary>Unrecoverable failure. Requires user intervention.</summary>
    Failed,
    /// <summary>Traffic intentionally BLOCKED to prevent privacy leak. Auto-recovery in progress.</summary>
    Blocked,
    /// <summary>Graceful shutdown in progress.</summary>
    Stopping
}

public enum ReleaseProviderType
{
    GitHub,
    CustomManifest,
    LocalPackage
}

public enum ReleaseChannel
{
    Stable,
    Beta,
    Prerelease,
    Pinned
}

public enum ExtractionType
{
    Zip,
    TarGz,
    Gz,
    DirectExecutable
}

public enum TargetOsPlatform
{
    Windows,
    Linux,
    MacOS
}

public enum TargetCpuArchitecture
{
    X64,
    Arm64,
    X86
}

public enum CoreInstallState
{
    NotInstalled,
    Downloading,
    Downloaded,
    Staged,
    Validating,
    Candidate,
    Installed,
    CandidateInvalid,
    Current,
    KnownGood,
    Broken,
    RollbackRequired,
    Pinned,
    Removed
}

public enum CorePackageEventType
{
    CoreUpdateFound,
    CoreDownloadStarted,
    CoreDownloadCompleted,
    Validated,
    CandidateValidated,
    CandidateInvalid,
    CoreActivated,
    CoreRollback,
    CoreRepair,
    CoreRemoved,
    CorePinned
}

public enum PackageInstallMode
{
    Bundled,
    Optional,
    OnDemand
}

public enum CoreDownloadMode
{
    Direct,
    ThroughCurrentProxy,
    Auto
}

[Flags]
public enum CoreCapabilities : ulong
{
    None = 0,
    SystemProxy = 1UL << 0,
    Tun = 1UL << 1,
    Routing = 1UL << 2,
    DnsServer = 1UL << 3,
    ProcessRouting = 1UL << 4,
    TrafficStatsApi = 1UL << 5,
    NativeUrlTest = 1UL << 6,
    HotReload = 1UL << 7,
    GeoIpRouting = 1UL << 8,
    GeoSiteRouting = 1UL << 9,
    UdpFullCone = 1UL << 10,
    IPv6 = 1UL << 11,
    VlessReality = 1UL << 12,
    Hysteria2 = 1UL << 13,
    Tuic = 1UL << 14,
    Wireguard = 1UL << 15,
    Observatory = 1UL << 16,
    ClashApi = 1UL << 17,
    Multiprotocol = 1UL << 18,
    RuleSetSrs = 1UL << 19,
    InsecureTls = 1UL << 20
}

public enum ConnectionState
{
    Disconnected,
    WaitingForNetwork,
    SelectingCandidate,
    Connecting,
    Connected,
    Degraded,
    FailingOver,
    Stopping,
    Error,
    Verifying
}

public enum CandidateEligibility
{
    Eligible,
    EligibleUnknownFallback,
    ExcludedDisabledSubscription,
    ExcludedDead,
    ExcludedUnsupported,
    ExcludedCooldown,
    ExcludedUserExcluded,
    ExcludedIncompatibleCore,
    ExcludedStaleFailure,
    ExcludedCountryFilter
}

public enum ActiveConnectionEventType
{
    StateChanged,
    Connected,
    HealthDegraded,
    FailoverStarted,
    CandidateRejected,
    FailoverSucceeded,
    FailoverRolledBack,
    CoreCrashRecovered,
    Disconnected,
    WaitingForNetwork
}

public enum NodeHealthStatus
{
    Unknown,
    Testing,
    Reachable,
    Healthy,
    Degraded,
    Unhealthy,
    Dead,
    Unsupported,
    Cooldown
}

public enum ProbeLevel
{
    None = 0,
    Baseline = 1,
    StaticValidation = 2,
    DnsResolution = 3,
    TcpPrecheck = 4,
    CoreLaunchAndLocalInbound = 5,
    HttpThroughProxy = 6,
    StabilitySamples = 7,
    EgressInfo = 8,
    Throughput = 9
}

public enum ProbeFailureType
{
    None,
    BaselineUnavailable,
    LocalDnsUnavailable,
    EndpointDnsFailure,
    EndpointTimeout,
    EndpointRefused,
    EndpointUnreachable,
    TlsFailure,
    RealityHandshakeFailure,
    AuthenticationFailure,
    ProtocolHandshakeFailure,
    CoreConfigRejected,
    CoreLaunchFailure,
    CoreCrash,
    LocalInboundFailure,
    ProxyConnectTimeout,
    HttpTimeout,
    HttpUnexpectedStatus,
    HealthTargetUnavailable,
    Cancelled,
    UnsupportedProtocol,
    NoCompatibleCore,
    Unknown
}

public enum HealthFreshness
{
    Fresh,
    Aging,
    Stale
}

public enum HealthTestMode
{
    Quick,
    Full,
    Background
}

public enum SubscriptionFetchMode
{
    Auto,
    Direct,
    Proxy,
    ThroughCurrentProxy = Proxy
}

public enum SessionEndReason
{
    UserDisconnect,
    Failover,
    Crash,
    NetworkChange,
    AppExit,
    Unknown
}

public enum SubscriptionErrorType
{
    None = 0,
    DnsFailure = 1,
    ConnectTimeout = 2,
    ConnectionReset = 3,
    TlsHandshakeFailure = 4,
    CertificateFailure = 5,
    ProxyUnavailable = 6,
    ProxyConnectionFailure = 7,
    HttpStatusFailure = 8,
    BodyTooLarge = 9,
    InvalidContent = 10,
    Cancelled = 11,
    UnknownNetworkError = 12,

    // Specific HTTP & Content Errors
    HttpNotFound = 13,
    HttpUnauthorized = 14,
    HttpForbidden = 15,
    HttpRateLimited = 16,
    HttpServerError = 17,
    EmptySubscription = 18,
    SanityCheckRejected = 19,

    // Aliases
    Timeout = ConnectTimeout,
    TlsFailure = TlsHandshakeFailure,
    NetworkUnavailable = UnknownNetworkError,
    ResponseTooLarge = BodyTooLarge,
    UnsupportedContent = InvalidContent,
    InvalidBase64 = InvalidContent,
    ParseFailure = InvalidContent,
    Unknown = UnknownNetworkError
}

public enum AutomationPreset
{
    Balanced,
    LowestLatency,
    MaximumStability,
    Manual
}

public enum AutomationEventType
{
    SubscriptionUpdated,
    NewNodesScheduled,
    NodeQuarantined,
    NodeRehabilitated,
    CleanupExecuted,
    FailoverTriggered,
    PolicyChanged
}

public enum SubscriptionFormat
{
    Unknown,
    V2RayUriList,
    V2RayBase64,
    ClashYaml,
    ClashProviderYaml,
    SingBoxJson
}

public enum DistributionMode
{
    Development,
    Installed,
    Portable
}

public enum BuildChannel
{
    Stable,
    Beta,
    Dev
}

public enum ApplicationUpdateStatus
{
    NoUpdate,
    Available,
    Downloading,
    Verifying,
    ReadyToInstall,
    Installing,
    RestartRequired,
    Succeeded,
    Failed,
    RolledBack
}

public enum UninstallOption
{
    KeepUserData,
    RemoveAllData
}

public enum IpcCommandType
{
    ShowWindow,
    Connect,
    Disconnect,
    OpenSettings,
    CheckUpdate,
    StatusQuery
}

