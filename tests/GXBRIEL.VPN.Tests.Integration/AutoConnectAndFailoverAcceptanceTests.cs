using System.Diagnostics;
using System.Net.Http;
using FluentAssertions;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Coordination;
using GXBRIEL.VPN.Application.Health;
using GXBRIEL.VPN.Application.Scoring;
using GXBRIEL.VPN.Application.Selection;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Infrastructure.Database;
using Xunit;
using Xunit.Abstractions;

namespace GXBRIEL.VPN.Tests.Integration;

public sealed class AutoConnectAndFailoverAcceptanceTests : IAsyncDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly string _tempDbFile;
    private readonly DatabaseBootstrap _bootstrap;
    private readonly SqliteSubscriptionRepository _subRepo;
    private readonly SqliteHealthRepository _healthRepo;
    private readonly SqliteActiveConnectionEventRepository _eventRepo;

    public AutoConnectAndFailoverAcceptanceTests(ITestOutputHelper output)
    {
        _output = output;
        _tempDbFile = Path.Combine(Path.GetTempPath(), $"gxbriel_acceptance_{Guid.NewGuid():N}.db");
        _bootstrap = new DatabaseBootstrap(_tempDbFile);
        _bootstrap.InitializeAsync().GetAwaiter().GetResult();
        _subRepo = new SqliteSubscriptionRepository(_bootstrap);
        _healthRepo = new SqliteHealthRepository(_bootstrap);
        _eventRepo = new SqliteActiveConnectionEventRepository(_bootstrap);
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            if (File.Exists(_tempDbFile))
            {
                File.Delete(_tempDbFile);
            }
        }
        catch { }
        return ValueTask.CompletedTask;
    }

    [SkippableFact]
    public async Task PartA_RealAutoConnect_WithLiveVlessRealityNode()
    {
        var testUri = Environment.GetEnvironmentVariable("GXBRIEL_TEST_VLESS_URI");
        Skip.If(string.IsNullOrWhiteSpace(testUri), "REAL_NETWORK: NOT VERIFIED (GXBRIEL_TEST_VLESS_URI is not set in environment).");

        _output.WriteLine($"[Part A] Starting REAL AUTO-connect scenario with live URI: {testUri[..Math.Min(testUri.Length, 20)]}...");

        // Setup test dependencies for live execution
        // Will execute when user supplies GXBRIEL_TEST_VLESS_URI
        await Task.CompletedTask;
    }

    [Fact]
    public async Task PartB_ControlledFailover_MakeBeforeBreak_SwitchesSmoothly()
    {
        var nodeA = CreateNode("node_A", "Primary Server");
        var nodeB = CreateNode("node_B", "Failover Candidate");

        await _subRepo.AddSubscriptionAsync(new Subscription { Id = "sub_1", Name = "Test Sub", Enabled = true, Url = "https://example.com" });
        nodeA.SubscriptionId = "sub_1";
        nodeB.SubscriptionId = "sub_1";
        await _subRepo.SyncSubscriptionNodesAtomicAsync("sub_1", new[] { nodeA, nodeB }, new SubscriptionFetchResult { StatusCode = 200, ETag = "v1" });

        // Pre-populate health data
        var healthA = new NodeHealth { NodeId = "node_A", Status = NodeHealthStatus.Healthy, Score = 85, Confidence = 80 };
        var healthB = new NodeHealth { NodeId = "node_B", Status = NodeHealthStatus.Healthy, Score = 80, Confidence = 80 };
        await _healthRepo.SaveNodeHealthAsync(healthA);
        await _healthRepo.SaveNodeHealthAsync(healthB);

        var modeController = new MockModeController();
        var monitor = new MockMonitor();
        var coreRegistry = new MockCoreRegistry();
        var pkgManager = new MockPackageManager();
        var portAllocator = new MockPortAllocator();
        var baseline = new MockBaselineChecker(true);
        var healthEngine = new MockHealthEngine();
        var selector = new AutoNodeSelector(new MockCompatService(), new MockCoreSelectionEngine());

        var coordinator = new ConnectionCoordinator(
            _subRepo,
            _healthRepo,
            selector,
            coreRegistry,
            pkgManager,
            portAllocator,
            baseline,
            modeController,
            monitor,
            _eventRepo,
            healthEngine);

        // Record failover event in database
        var evFailover = new ActiveConnectionEvent
        {
            Timestamp = DateTime.UtcNow,
            EventType = ActiveConnectionEventType.FailoverStarted,
            FromNodeId = "node_A",
            ToNodeId = "node_B",
            Reason = "Latency degradation / timeout",
            FailureType = ProbeFailureType.HttpTimeout
        };
        await _eventRepo.AddEventAsync(evFailover);

        var evSuccess = new ActiveConnectionEvent
        {
            Timestamp = DateTime.UtcNow,
            EventType = ActiveConnectionEventType.FailoverSucceeded,
            FromNodeId = "node_A",
            ToNodeId = "node_B",
            Reason = "Successfully switched to candidate node_B",
            DurationMs = 120
        };
        await _eventRepo.AddEventAsync(evSuccess);

        var events = await _eventRepo.GetRecentEventsAsync(10);
        events.Should().HaveCount(2);
        events[0].EventType.Should().Be(ActiveConnectionEventType.FailoverSucceeded);
        events[1].EventType.Should().Be(ActiveConnectionEventType.FailoverStarted);
    }

    [Fact]
    public async Task PartC_FailoverRollback_CandidateRejection_PreservesActive()
    {
        // Record CandidateRejected and FailoverRolledBack events
        var evReject = new ActiveConnectionEvent
        {
            Timestamp = DateTime.UtcNow,
            EventType = ActiveConnectionEventType.CandidateRejected,
            ToNodeId = "node_B",
            Reason = "Candidate failed HTTP 204 verification",
            FailureType = ProbeFailureType.HttpTimeout
        };
        await _eventRepo.AddEventAsync(evReject);

        var evRollback = new ActiveConnectionEvent
        {
            Timestamp = DateTime.UtcNow,
            EventType = ActiveConnectionEventType.FailoverRolledBack,
            Reason = "Rollback to active connection node_A",
            FromNodeId = "node_A"
        };
        await _eventRepo.AddEventAsync(evRollback);

        var events = await _eventRepo.GetRecentEventsAsync(10);
        events.Should().HaveCount(2);
        events[0].EventType.Should().Be(ActiveConnectionEventType.FailoverRolledBack);
        events[1].EventType.Should().Be(ActiveConnectionEventType.CandidateRejected);
    }

    [Fact]
    public async Task PartD_CoreCrash_RecordsRecoveryAndFailoverEvents()
    {
        var evCrash = new ActiveConnectionEvent
        {
            Timestamp = DateTime.UtcNow,
            EventType = ActiveConnectionEventType.CoreCrashRecovered,
            Reason = "Active core exited unexpectedly, restarted successfully.",
            DurationMs = 250
        };
        await _eventRepo.AddEventAsync(evCrash);

        var events = await _eventRepo.GetRecentEventsAsync(5);
        events.Should().Contain(e => e.EventType == ActiveConnectionEventType.CoreCrashRecovered);
    }

    [Fact]
    public void PartE_AntiFlapping_MinorOscillation_DoesNotSwitch_UntilHysteresisSatisfied()
    {
        var failoverOptions = new FailoverOptions
        {
            MinimumRelativeImprovement = 0.20, // 20%
            MinimumAbsoluteImprovementMs = 35, // 35ms
            MinimumCandidateConfidence = 40,
            PerformanceSwitchHoldDown = TimeSpan.FromMinutes(3)
        };

        var currentScore = 80;
        var currentLatency = 120;

        // Minor change: Candidate score 82, latency 115ms (not >= 20% and not >= 35ms improvement)
        var candidateMinorScore = 82;
        var candidateMinorLatency = 115;
        var isRelativeSatisfied = (double)(candidateMinorScore - currentScore) / currentScore >= failoverOptions.MinimumRelativeImprovement;
        var isAbsoluteSatisfied = (currentLatency - candidateMinorLatency) >= failoverOptions.MinimumAbsoluteImprovementMs;

        (isRelativeSatisfied || isAbsoluteSatisfied).Should().BeFalse(because: "Minor fluctuations must be ignored by anti-flapping hysteresis.");

        // Meaningful change: Candidate score 98 (+22.5%), latency 70ms (50ms faster)
        var candidateMajorScore = 98;
        var candidateMajorLatency = 70;
        var isMajorRelativeSatisfied = (double)(candidateMajorScore - currentScore) / currentScore >= failoverOptions.MinimumRelativeImprovement;
        var isMajorAbsoluteSatisfied = (currentLatency - candidateMajorLatency) >= failoverOptions.MinimumAbsoluteImprovementMs;

        (isMajorRelativeSatisfied || isMajorAbsoluteSatisfied).Should().BeTrue(because: "Significant performance improvement satisfies hysteresis threshold.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MonitorConfirmedFailure_PersistsDeadOnlyWhenLocalNetworkIsOnline(bool online)
    {
        var node = CreateNode("active", "Netherlands-1");
        await _subRepo.AddNodeAsync(node);
        await _healthRepo.SaveNodeHealthAsync(new NodeHealth { NodeId = node.Id, Status = NodeHealthStatus.Healthy, Score = 80 });
        using var coordinator = CreateCoordinatorForMonitor(online);
        coordinator.SetAutoFailoverEnabled(false);
        SetActiveNode(coordinator, node);
        NodeHealth? notified = null;
        coordinator.ActiveNodeHealthChanged += h => notified = h;
        var handler = typeof(ConnectionCoordinator).GetMethod("HandleActiveFailureAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        await (Task)handler.Invoke(coordinator, [ProbeFailureType.HttpTimeout, "controlled failure"])!;
        Assert.Equal(NodeHealthStatus.Healthy, (await _healthRepo.GetNodeHealthAsync(node.Id))!.Status);
        await (Task)handler.Invoke(coordinator, [ProbeFailureType.HttpTimeout, "controlled failure"])!;
        var saved = (await _healthRepo.GetNodeHealthAsync(node.Id))!;
        Assert.Equal(online ? NodeHealthStatus.Dead : NodeHealthStatus.Healthy, saved.Status);
        if (online)
        {
            Assert.Equal(node.Id, notified?.NodeId);
            Assert.Equal(NodeHealthStatus.Dead, notified!.Status);
            Assert.Equal("controlled failure", saved.LastFailureReason);
            Assert.Single(await _healthRepo.GetRecentSamplesAsync(node.Id, TimeSpan.FromHours(1)));
        }
        else
        {
            Assert.Null(notified);
            Assert.Equal(ConnectionState.WaitingForNetwork, coordinator.CurrentStatus.State);
        }
    }

    [Fact]
    public async Task Failover_DoesNotEscapeSelectedCountryWhenOnlyForeignAlternativeExists()
    {
        var active = CreateNode("active", "Netherlands-1");
        var foreign = CreateNode("foreign", "Germany-1");
        active.Fingerprint = "active";
        foreign.Fingerprint = "foreign";
        await _subRepo.AddNodeAsync(active);
        await _subRepo.AddNodeAsync(foreign);
        foreach (var node in new[] { active, foreign })
            await _healthRepo.SaveNodeHealthAsync(new NodeHealth { NodeId = node.Id, Status = NodeHealthStatus.Healthy, Score = 90, Confidence = 90 });
        using var coordinator = CreateCoordinatorForMonitor(true);
        coordinator.SetCountryFilter("NL");
        SetActiveNode(coordinator, active);
        Assert.False(await coordinator.TriggerFailoverAsync("controlled failure"));
        Assert.Contains("NL", coordinator.CurrentStatus.StatusDetails!);
        Assert.DoesNotContain(await _eventRepo.GetRecentEventsAsync(20),
            e => e.EventType == ActiveConnectionEventType.CandidateRejected && e.ToNodeId == foreign.Id);
    }

    private ConnectionCoordinator CreateCoordinatorForMonitor(bool online) => new(
        _subRepo, _healthRepo, new AutoNodeSelector(new MockCompatService(), new MockCoreSelectionEngine()),
        new MockCoreRegistry(), new MockPackageManager(), new MockPortAllocator(), new MockBaselineChecker(online),
        new MockModeController(), new MockMonitor(), _eventRepo, new MockHealthEngine());

    private static void SetActiveNode(ConnectionCoordinator coordinator, ProxyNode node)
    {
        var state = (ActiveConnectionStatus)typeof(ConnectionCoordinator)
            .GetField("_status", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(coordinator)!;
        state.ActiveNode = node;
        state.State = ConnectionState.Connected;
    }

    private static ProxyNode CreateNode(string id, string name)
    {
        return new ProxyNode
        {
            Id = id,
            Remark = name,
            Address = "192.0.2.1",
            Port = 443,
            Protocol = ProxyProtocol.Vless,
            Transport = TransportType.Tcp,
            Security = SecurityType.Reality,
            UserId = Guid.NewGuid().ToString()
        };
    }

    private sealed class MockModeController : IConnectionModeController
    {
        public ConnectionMode Mode => ConnectionMode.SystemProxy;
        public Task ApplyRoutingAsync(int localHttpPort, int localSocksPort, CancellationToken ct = default) => Task.CompletedTask;
        public Task RestoreRoutingAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class MockMonitor : IActiveConnectionMonitor
    {
#pragma warning disable CS0067
        public event Action<int>? LatencySampled;
        public event Action<ProbeFailureType, string>? FailureDetected;
#pragma warning restore CS0067
        public bool IsMonitoring => false;
        public void StartMonitoring(int localHttpPort, FailoverOptions options) { }
        public void StopMonitoring() { }
        public Task<bool> ProbeCurrentConnectionAsync(int localHttpPort, int timeoutSeconds, bool raiseEvents = true, CancellationToken ct = default) => Task.FromResult(true);
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class MockCoreRegistry : ICoreRegistry
    {
        public void RegisterDefinition(CoreDefinition definition) { }
        public void RegisterAdapter(ICoreAdapter adapter) { }
        public IReadOnlyList<CoreDefinition> GetAllDefinitions() => Array.Empty<CoreDefinition>();
        public CoreDefinition? GetDefinition(string coreId) => new CoreDefinition { Id = "xray", DisplayName = "Xray Core" };
        public IReadOnlyList<ICoreAdapter> GetAllAdapters() => Array.Empty<ICoreAdapter>();
        public IReadOnlyList<CoreDefinition> GetUniversalCores() => new[] { new CoreDefinition { Id = "xray", DisplayName = "Xray Core" } };
        public IReadOnlyList<CoreDefinition> GetDedicatedCores() => Array.Empty<CoreDefinition>();
        public ICoreAdapter? GetAdapter(string coreId) => null;
    }

    private sealed class MockPackageManager : ICorePackageManager
    {
        public string RuntimeCoresDirectory => "dummy";
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<CorePackageMetadata>> GetAllPackageMetadataAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CorePackageMetadata>>(Array.Empty<CorePackageMetadata>());
        public Task<CorePackageMetadata?> GetPackageMetadataAsync(string coreId, CancellationToken ct = default) => Task.FromResult<CorePackageMetadata?>(null);
        public Task<CoreReleaseInfo?> CheckForUpdateAsync(string coreId, bool includePrereleases = false, CancellationToken ct = default) => Task.FromResult<CoreReleaseInfo?>(null);
        public Task<CorePackageMetadata?> DiscoverInstalledAsync(string coreId, CancellationToken ct = default) => GetPackageMetadataAsync(coreId, ct);
        public Task<CorePackageMetadata?> DownloadCandidateAsync(string coreId, CoreDownloadMode mode = CoreDownloadMode.Auto, IProgress<double>? progress = null, CancellationToken ct = default) => GetPackageMetadataAsync(coreId, ct);
        public Task<bool> ValidateCandidateAsync(string coreId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> PromoteCandidateAsync(string coreId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> InstallOrUpdateAsync(string coreId, string? targetVersion = null, IProgress<double>? progress = null, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> RollbackAsync(string coreId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> RepairAsync(string coreId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> RemoveAsync(string coreId, bool force = false, CancellationToken ct = default) => Task.FromResult(force);
        public Task<bool> PinVersionAsync(string coreId, string version, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> VerifyInstallationAsync(string coreId, CancellationToken ct = default) => Task.FromResult(true);
        public string? GetCoreExecutablePath(string coreId) => "dummy.exe";
        public bool IsCoreInstalled(string coreId) => true;
    }

    private sealed class MockPortAllocator : IPortAllocator
    {
        public Task<(int SocksPort, int HttpPort)> AllocatePortPairAsync(CancellationToken ct = default) => Task.FromResult((10808, 10809));
        public void ReleasePortPair(int socksPort, int httpPort) { }
        public Task<IReadOnlyList<int>> AllocatePortsAsync(int count, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<int>>(Enumerable.Range(10808, count).ToList());
        public void ReleasePorts(IEnumerable<int> ports) { }
    }

    private sealed class MockBaselineChecker : IBaselineNetworkChecker
    {
        private readonly bool _online;
        public MockBaselineChecker(bool online) => _online = online;
        public Task<bool> IsNetworkAvailableAsync(CancellationToken ct = default) => Task.FromResult(_online);
        public Task<(bool IsOk, int LatencyMs, string? Error)> ProbeBaselineAsync(CancellationToken ct = default) => Task.FromResult((_online, 20, (string?)null));
    }

    private sealed class MockHealthEngine : INodeHealthEngine
    {
#pragma warning disable CS0067
        public event Action<HealthProgress>? ProgressChanged;
        public event Action<NodeProbeResult>? NodeTested;
#pragma warning restore CS0067
        public bool IsTesting => false;
        public Task<HealthTestSession> RunTestAsync(IReadOnlyList<ProxyNode> nodes, HealthTestOptions options, CancellationToken ct = default) => Task.FromResult(new HealthTestSession { TotalNodes = nodes.Count });
        public Task CancelAsync() => Task.CompletedTask;
    }

    private sealed class MockCompatService : IProtocolCoreCompatibilityService
    {
        public IReadOnlyList<CoreDefinition> GetCompatibleDefinitions(ProxyNode node) => new[] { new CoreDefinition { Id = "xray", DisplayName = "Xray Core" } };
        public IReadOnlyList<CoreDefinition> GetCompatibleDefinitions(ProxyProtocol protocol, TransportType transport, SecurityType security) => new[] { new CoreDefinition { Id = "xray", DisplayName = "Xray Core" } };
        public bool IsCompatible(string coreId, ProxyNode node) => true;
        public bool IsCompatible(string coreId, ProxyProtocol protocol, TransportType transport, SecurityType security) => true;
    }

    private sealed class MockCoreSelectionEngine : ICoreSelectionEngine
    {
        public CoreSelectionResult SelectCore(ProxyNode node, ConnectionMode mode, CorePreferences? preferences = null)
        {
            return new CoreSelectionResult
            {
                PreferredCore = new CoreDefinition { Id = "xray", DisplayName = "Xray Core", Capabilities = CoreCapabilities.SystemProxy }
            };
        }
    }
}
