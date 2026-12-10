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

namespace GXBRIEL.VPN.Tests.Integration;

public sealed class ConnectionCoordinatorIntegrationTests : IAsyncDisposable
{
    private readonly string _tempDbFile;
    private readonly DatabaseBootstrap _bootstrap;
    private readonly SqliteSubscriptionRepository _subRepo;
    private readonly SqliteHealthRepository _healthRepo;
    private readonly SqliteActiveConnectionEventRepository _eventRepo;
    private readonly AutoNodeSelector _selector;
    private readonly FakeConnectionModeController _modeController;
    private readonly FakeActiveConnectionMonitor _monitor;
    private readonly FakeCoreRegistry _coreRegistry;
    private readonly FakeCorePackageManager _packageManager;
    private readonly FakePortAllocator _portAllocator;
    private readonly FakeBaselineChecker _baselineChecker;
    private readonly FakeHealthEngine _healthEngine;

    public ConnectionCoordinatorIntegrationTests()
    {
        _tempDbFile = Path.Combine(Path.GetTempPath(), $"gxbriel_coord_test_{Guid.NewGuid():N}.db");
        _bootstrap = new DatabaseBootstrap(_tempDbFile);
        _bootstrap.InitializeAsync().GetAwaiter().GetResult();
        _subRepo = new SqliteSubscriptionRepository(_bootstrap);
        _healthRepo = new SqliteHealthRepository(_bootstrap);
        _eventRepo = new SqliteActiveConnectionEventRepository(_bootstrap);

        _selector = new AutoNodeSelector(
            new TestProtocolCoreCompatibilityService(),
            new TestCoreSelectionEngine());

        _modeController = new FakeConnectionModeController();
        _monitor = new FakeActiveConnectionMonitor();
        _coreRegistry = new FakeCoreRegistry();
        _packageManager = new FakeCorePackageManager();
        _portAllocator = new FakePortAllocator();
        _baselineChecker = new FakeBaselineChecker(true);
        _healthEngine = new FakeHealthEngine();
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

    [Fact]
    public async Task EventPersistence_StoresAndRetrieves_ConnectionEvents()
    {
        var ev1 = new ActiveConnectionEvent
        {
            Timestamp = DateTime.UtcNow.AddMinutes(-5),
            EventType = ActiveConnectionEventType.Connected,
            ToNodeId = "node_1",
            CoreId = "xray",
            Reason = "Initial connection",
            DurationMs = 150
        };

        var ev2 = new ActiveConnectionEvent
        {
            Timestamp = DateTime.UtcNow,
            EventType = ActiveConnectionEventType.FailoverStarted,
            FromNodeId = "node_1",
            ToNodeId = "node_2",
            Reason = "Latency degradation",
            FailureType = ProbeFailureType.HttpTimeout
        };

        await _eventRepo.AddEventAsync(ev1);
        await _eventRepo.AddEventAsync(ev2);

        var events = await _eventRepo.GetRecentEventsAsync(10);
        events.Should().HaveCount(2);
        events[0].EventType.Should().Be(ActiveConnectionEventType.FailoverStarted);
        events[1].EventType.Should().Be(ActiveConnectionEventType.Connected);
        events[1].DurationMs.Should().Be(150);
    }

    [Fact]
    public async Task Coordinator_Disconnect_RestoresRouting_AndTransitionsState()
    {
        var coordinator = new ConnectionCoordinator(
            _subRepo,
            _healthRepo,
            _selector,
            _coreRegistry,
            _packageManager,
            _portAllocator,
            _baselineChecker,
            _modeController,
            _monitor,
            _eventRepo,
            _healthEngine);

        await coordinator.DisconnectAsync();

        coordinator.CurrentStatus.State.Should().Be(ConnectionState.Disconnected);
        _modeController.RoutingRestored.Should().BeTrue();
    }

    [Fact]
    public async Task Coordinator_AutoSelection_WhenNoCandidates_TransitionsToError()
    {
        var coordinator = new ConnectionCoordinator(
            _subRepo,
            _healthRepo,
            _selector,
            _coreRegistry,
            _packageManager,
            _portAllocator,
            _baselineChecker,
            _modeController,
            _monitor,
            _eventRepo,
            _healthEngine);

        var success = await coordinator.ConnectAutoAsync();
        success.Should().BeFalse();
        coordinator.CurrentStatus.State.Should().Be(ConnectionState.Error);
    }

    [Fact]
    public async Task Coordinator_ConnectNodeAsync_NonExistentNode_ReturnsFalse()
    {
        var coordinator = new ConnectionCoordinator(
            _subRepo,
            _healthRepo,
            _selector,
            _coreRegistry,
            _packageManager,
            _portAllocator,
            _baselineChecker,
            _modeController,
            _monitor,
            _eventRepo,
            _healthEngine);

        var success = await coordinator.ConnectNodeAsync("non-existent-id");
        success.Should().BeFalse();
        coordinator.CurrentStatus.State.Should().Be(ConnectionState.Error);
    }

    [Fact]
    public async Task Coordinator_ConnectAutoAsync_WhenNetworkOffline_TransitionsToWaitingForNetwork()
    {
        var offlineChecker = new FakeBaselineChecker(false);
        var coordinator = new ConnectionCoordinator(
            _subRepo,
            _healthRepo,
            _selector,
            _coreRegistry,
            _packageManager,
            _portAllocator,
            offlineChecker,
            _modeController,
            _monitor,
            _eventRepo,
            _healthEngine);

        var success = await coordinator.ConnectAutoAsync();
        success.Should().BeFalse();
        coordinator.CurrentStatus.State.Should().Be(ConnectionState.WaitingForNetwork);
    }

    [Fact]
    public async Task DisconnectCancelsAnInProgressAutoAttemptBeforeItCanChangeRouting()
    {
        var blockingChecker = new BlockingBaselineChecker();
        await using var coordinator = CreateCoordinator(baselineChecker: blockingChecker);

        var connectTask = coordinator.ConnectAutoAsync();
        await blockingChecker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        await coordinator.DisconnectAsync();
        Assert.False(await connectTask.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.True(blockingChecker.CancellationObserved);
        Assert.Equal(ConnectionState.Disconnected, coordinator.CurrentStatus.State);
        Assert.True(_modeController.RoutingRestored);
    }

    [Fact]
    public async Task ConcurrentFailoverRequestsAreCoalesced()
    {
        var blockingChecker = new BlockingBaselineChecker();
        await using var coordinator = CreateCoordinator(baselineChecker: blockingChecker);
        var status = (ActiveConnectionStatus)typeof(ConnectionCoordinator)
            .GetField("_status", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(coordinator)!;
        status.State = ConnectionState.Connected;
        status.ActiveNode = new ProxyNode { Id = "active" };

        var first = coordinator.TriggerFailoverAsync("test");
        await blockingChecker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var second = await coordinator.TriggerFailoverAsync("duplicate");

        Assert.False(second);
        Assert.Equal(1, blockingChecker.CheckCount);
        await coordinator.DisconnectAsync();
        Assert.False(await first.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal(ConnectionState.Disconnected, coordinator.CurrentStatus.State);
    }

    [Fact]
    public async Task AutomationPolicyKeepsDeadFilteringSeparateFromUnknownFallback()
    {
        await using var coordinator = CreateCoordinator();
        coordinator.ConfigureAutomationPolicy(new AutomationPolicy { AllowUnknownFallback = false }, excludeDeadFromAuto: false);

        var options = (AutoSelectionOptions)typeof(ConnectionCoordinator)
            .GetField("_autoOptions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(coordinator)!;
        Assert.False(options.ExcludeDeadFromAuto);
        Assert.False(options.AllowUnknownFallback);

        coordinator.ConfigureAutomationPolicy(new AutomationPolicy { AllowUnknownFallback = true }, excludeDeadFromAuto: true);
        Assert.True(options.ExcludeDeadFromAuto);
        Assert.True(options.AllowUnknownFallback);
    }

    [Fact]
    public async Task CoreCrashFailoverDoesNotMarkTheRemoteNodeDead()
    {
        var node = await AddHealthyNodeAsync("core-crash");
        await using var coordinator = CreateCoordinator();
        var status = (ActiveConnectionStatus)typeof(ConnectionCoordinator)
            .GetField("_status", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(coordinator)!;
        status.State = ConnectionState.Connected;
        status.ActiveNode = node;

        Assert.False(await coordinator.TriggerFailoverAsync("Active core process crashed unexpectedly."));

        Assert.Equal(NodeHealthStatus.Healthy, (await _healthRepo.GetNodeHealthAsync(node.Id))!.Status);
    }

    [Fact]
    public async Task AutoContinuesToOtherCandidatesWhenLastKnownCoreCannotStart()
    {
        var last = await AddHealthyNodeAsync("last");
        var next = await AddHealthyNodeAsync("next");
        await using var coordinator = CreateCoordinator(new FakeDesiredStateService(last.Id));
        var attempted = new List<string>();
        coordinator.EventRecorded += e =>
        {
            if (e.EventType == ActiveConnectionEventType.CandidateRejected) attempted.Add(e.ToNodeId!);
        };

        Assert.False(await coordinator.ConnectAutoAsync());

        Assert.Equal(new[] { last.Id, next.Id }, attempted);
        Assert.Equal(NodeHealthStatus.Healthy, (await _healthRepo.GetNodeHealthAsync(last.Id))!.Status);
    }

    [Theory]
    [InlineData("excluded")]
    [InlineData("disabled")]
    [InlineData("dead")]
    public async Task LastKnownNodeMustPassNormalAutoEligibility(string reason)
    {
        var last = await AddHealthyNodeAsync("last", reason == "excluded", reason == "disabled");
        var next = await AddHealthyNodeAsync("next");
        if (reason == "dead")
            await _healthRepo.SaveNodeHealthAsync(new NodeHealth { NodeId = last.Id, Status = NodeHealthStatus.Dead });
        await using var coordinator = CreateCoordinator(new FakeDesiredStateService(last.Id));
        var attempted = new List<string>();
        coordinator.EventRecorded += e =>
        {
            if (e.EventType == ActiveConnectionEventType.CandidateRejected) attempted.Add(e.ToNodeId!);
        };

        await coordinator.ConnectAutoAsync();

        Assert.Equal(next.Id, Assert.Single(attempted));
    }

    [SkippableFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task DisconnectCancelsPendingWakeRecovery()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        await using var coordinator = CreateCoordinator();
        var recovery = SimulateSleepAndResume(coordinator);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await coordinator.DisconnectAsync(cancelled.Token);
        await recovery.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ConnectionState.Disconnected, coordinator.CurrentStatus.State);
        Assert.Null(coordinator.CurrentStatus.ActiveNode);
        Assert.Null(coordinator.CurrentStatus.ConnectedAt);
        Assert.Equal(0, coordinator.CurrentStatus.LocalHttpPort);
        Assert.True(_modeController.RoutingRestored);
        Assert.Equal(0, _baselineChecker.CheckCount);
    }

    [SkippableFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task ManualConnectionSupersedesPendingWakeRecovery()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        await using var coordinator = CreateCoordinator();
        var recovery = SimulateSleepAndResume(coordinator);

        Assert.False(await coordinator.ConnectNodeAsync("manual-missing-node"));
        await recovery.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ConnectionState.Error, coordinator.CurrentStatus.State);
        Assert.Contains("manual-missing-node", coordinator.CurrentStatus.StatusDetails);
        Assert.Equal(1, _baselineChecker.CheckCount);
    }

    [SkippableFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task DisposingCoordinatorCancelsWakeRecovery()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        var coordinator = CreateCoordinator();
        var recovery = SimulateSleepAndResume(coordinator);
        await coordinator.DisposeAsync();
        await recovery.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, _baselineChecker.CheckCount);
    }

    [Fact]
    public async Task CancelledConfigGenerationReleasesJobAndPorts()
    {
        var node = await AddHealthyNodeAsync("cancelled");
        using var cts = new CancellationTokenSource();
        _packageManager.BinaryPath = Environment.ProcessPath!;
        _coreRegistry.Adapter = new TestConfigAdapter
        {
            Generate = (_, token) => { cts.Cancel(); token.ThrowIfCancellationRequested(); return "{}"; }
        };
        var jobs = new RecordingJobFactory();
        await using var coordinator = CreateCoordinator(jobs: jobs);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.ConnectNodeAsync(node.Id, cts.Token));

        Assert.True(jobs.Job.Disposed);
        Assert.Equal(1, _portAllocator.ReleasedPairs);
        Assert.Equal(NodeHealthStatus.Healthy, (await _healthRepo.GetNodeHealthAsync(node.Id))!.Status);
        Assert.Equal(ConnectionState.Disconnected, coordinator.CurrentStatus.State);
    }

    [Fact]
    public async Task RejectedConfigReleasesJobAndPorts()
    {
        var node = await AddHealthyNodeAsync("invalid-config");
        _packageManager.BinaryPath = Environment.ProcessPath!;
        _coreRegistry.Adapter = new TestConfigAdapter();
        var jobs = new RecordingJobFactory();
        await using var coordinator = CreateCoordinator(jobs: jobs);
        var method = typeof(ConnectionCoordinator).GetMethod("TryConnectCandidatesSequenceAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

        var task = (Task<bool>)method.Invoke(coordinator,
            [new[] { node }, "xray", false, true, CancellationToken.None, null])!;
        Assert.False(await task);

        Assert.True(jobs.Job.Disposed);
        Assert.Equal(1, _portAllocator.ReleasedPairs);
    }

    [SkippableFact]
    public async Task RoutingFailureRollsBackAndStopsUncommittedProcess()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        var node = await AddHealthyNodeAsync("routing-failure");
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        _portAllocator.HttpPort = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        _packageManager.BinaryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        _coreRegistry.Adapter = new TestConfigAdapter();
        _coreRegistry.Core.LaunchArgumentsTemplate = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 60\"";
        _modeController.ThrowOnApply = true;
        var jobs = new RecordingJobFactory();
        await using var coordinator = CreateCoordinator(jobs: jobs);

        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.ConnectNodeAsync(node.Id));

        Assert.True(_modeController.RoutingRestored);
        Assert.True(jobs.Job.Disposed);
        Assert.Equal(1, _portAllocator.ReleasedPairs);
        Assert.NotNull(jobs.Job.ProcessId);
        Assert.False(IsProcessRunning(jobs.Job.ProcessId.Value));
        Assert.Equal(ConnectionState.Error, coordinator.CurrentStatus.State);
    }

    [SkippableFact]
    public async Task FastConnectDoesNotClaimConnectedOrRememberWorkingNodeUntilHttpProof()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        var node = await AddHealthyNodeAsync("awaiting-proof");
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        _portAllocator.HttpPort = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        _packageManager.BinaryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        _coreRegistry.Adapter = new TestConfigAdapter();
        _coreRegistry.Core.LaunchArgumentsTemplate = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 60\"";
        var desired = new FakeDesiredStateService("previous-working");
        await using var coordinator = CreateCoordinator(desired, new RecordingJobFactory());
        var proof = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.EventRecorded += e => { if (e.EventType == ActiveConnectionEventType.Connected) proof.TrySetResult(); };

        Assert.True(await coordinator.ConnectNodeAsync(node.Id));
        Assert.Equal(ConnectionState.Verifying, coordinator.CurrentStatus.State);
        Assert.Equal("previous-working", (await desired.GetDesiredStateAsync()).LastKnownWorkingNodeId);
        Assert.DoesNotContain(await _eventRepo.GetRecentEventsAsync(20), e => e.EventType == ActiveConnectionEventType.Connected);

        _monitor.ReportSuccess(45);
        await proof.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(ConnectionState.Connected, coordinator.CurrentStatus.State);
        Assert.Equal(node.Id, (await desired.GetDesiredStateAsync()).LastKnownWorkingNodeId);
        Assert.Equal(45, coordinator.CurrentStatus.CurrentLatencyMs);
    }

    [SkippableFact]
    public async Task UnverifiedConnectionFailureRestoresRoutingWhenFailoverIsDisabled()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        var node = await AddHealthyNodeAsync("no-internet");
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        _portAllocator.HttpPort = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        _packageManager.BinaryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        _coreRegistry.Adapter = new TestConfigAdapter();
        _coreRegistry.Core.LaunchArgumentsTemplate = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 60\"";
        await using var coordinator = CreateCoordinator(jobs: new RecordingJobFactory());
        coordinator.SetAutoFailoverEnabled(false);
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.StateChanged += s => { if (s.State == ConnectionState.Error) failed.TrySetResult(); };

        Assert.True(await coordinator.ConnectNodeAsync(node.Id));
        _monitor.ReportFailure();
        Assert.Equal(ConnectionState.Verifying, coordinator.CurrentStatus.State);
        _monitor.ReportFailure();
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(_modeController.RoutingRestored);
        Assert.Null(coordinator.CurrentStatus.ActiveNode);
        Assert.False(_monitor.IsMonitoring);
    }

    [SkippableFact]
    public async Task DisconnectDuringRoutingApplyCancelsCandidateAndLeavesVpnDisconnected()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        var node = await AddHealthyNodeAsync("disconnect-during-switch");
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        _portAllocator.HttpPort = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        _packageManager.BinaryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        _coreRegistry.Adapter = new TestConfigAdapter();
        _coreRegistry.Core.LaunchArgumentsTemplate = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 60\"";
        var applyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _modeController.ApplyStarted = applyStarted;
        _modeController.ApplyGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobs = new RecordingJobFactory();
        await using var coordinator = CreateCoordinator(jobs: jobs);

        var connectTask = coordinator.ConnectNodeAsync(node.Id);
        await applyStarted.Task.WaitAsync(TimeSpan.FromSeconds(8));
        await coordinator.DisconnectAsync();

        Assert.False(await connectTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(ConnectionState.Disconnected, coordinator.CurrentStatus.State);
        Assert.Null(coordinator.CurrentStatus.ActiveNode);
        Assert.True(_modeController.RoutingRestored);
        Assert.False(_monitor.IsMonitoring);
        Assert.True(jobs.Job.Disposed);
        Assert.NotNull(jobs.Job.ProcessId);
        Assert.False(IsProcessRunning(jobs.Job.ProcessId!.Value));
    }

    [SkippableFact]
    public async Task CoreCrashDoesNotStartFailoverWhenAutoFailoverIsDisabled()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        var node = await AddHealthyNodeAsync("core-crash-auto-off");
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        _portAllocator.HttpPort = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        _packageManager.BinaryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        _coreRegistry.Adapter = new TestConfigAdapter();
        _coreRegistry.Core.LaunchArgumentsTemplate = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 60\"";
        var jobs = new RecordingJobFactory();
        await using var coordinator = CreateCoordinator(jobs: jobs);
        coordinator.SetAutoFailoverEnabled(false);
        var error = new TaskCompletionSource<ActiveConnectionStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.StateChanged += status =>
        {
            if (status.State == ConnectionState.Error) error.TrySetResult(status);
        };

        Assert.True(await coordinator.ConnectNodeAsync(node.Id));
        Assert.Equal(ConnectionState.Verifying, coordinator.CurrentStatus.State);
        Assert.NotNull(jobs.Job.ProcessId);
        using (var core = System.Diagnostics.Process.GetProcessById(jobs.Job.ProcessId!.Value))
            core.Kill(entireProcessTree: true);

        var failed = await error.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("Автопереключение отключено", failed.StatusDetails, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(await _eventRepo.GetRecentEventsAsync(20), e => e.EventType == ActiveConnectionEventType.FailoverStarted);
        Assert.True(_modeController.RoutingRestored);
        Assert.False(_monitor.IsMonitoring);
        Assert.True(jobs.Job.Disposed);
    }

    [SkippableFact]
    public async Task FailedProactiveAlternativeRetainsVerifiedActiveTunnel()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        var activeNode = await AddHealthyNodeAsync("active-verified-node");
        await AddHealthyNodeAsync("unhealthy-switch-alternative");
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        _portAllocator.HttpPort = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        _packageManager.BinaryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        _coreRegistry.Adapter = new TestConfigAdapter { IsValid = true };
        _coreRegistry.Core.LaunchArgumentsTemplate = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 60\"";
        var jobs = new RecordingJobFactory();
        await using var coordinator = CreateCoordinator(jobs: jobs);
        var verified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.StateChanged += status =>
        {
            if (status.State == ConnectionState.Connected) verified.TrySetResult();
        };

        Assert.True(await coordinator.ConnectNodeAsync(activeNode.Id));
        var activeProcessId = jobs.Job.ProcessId!.Value;
        _monitor.ReportSuccess(35);
        await verified.Task.WaitAsync(TimeSpan.FromSeconds(3));
        _monitor.ProbeResults.Enqueue(false);

        var failover = typeof(ConnectionCoordinator).GetMethod("TriggerFailoverCoreAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var failoverTask = (Task<bool>)failover.Invoke(coordinator, [
            "Simulated proactive latency switch", true, CancellationToken.None])!;

        Assert.False(await failoverTask.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(ConnectionState.Connected, coordinator.CurrentStatus.State);
        Assert.Equal(activeNode.Id, coordinator.CurrentStatus.ActiveNode?.Id);
        Assert.True(_modeController.RoutingApplied);
        Assert.False(_modeController.RoutingRestored);
        Assert.True(IsProcessRunning(activeProcessId));
    }

    private static bool IsProcessRunning(int id)
    {
        try { using var process = System.Diagnostics.Process.GetProcessById(id); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }

    [SkippableFact]
    public async Task AutoRejectsUnverifiedCandidateAndTriesNextBeforeApplyingRouting()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        var first = await AddHealthyNodeAsync("first-fails-http");
        var second = await AddHealthyNodeAsync("second-passes-http");
        var firstHealth = (await _healthRepo.GetNodeHealthAsync(first.Id))!;
        firstHealth.Score = 100;
        await _healthRepo.SaveNodeHealthAsync(firstHealth);
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        _portAllocator.HttpPort = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        _packageManager.BinaryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        _coreRegistry.Adapter = new TestConfigAdapter { IsValid = true };
        _coreRegistry.Core.LaunchArgumentsTemplate = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 60\"";
        _monitor.ProbeResults.Enqueue(false);
        _monitor.ProbeResults.Enqueue(true);
        await using var coordinator = CreateCoordinator(jobs: new RecordingJobFactory());
        Assert.True(await coordinator.ConnectAutoAsync());
        Assert.Equal(2, _monitor.ProbeCalls);
        Assert.Equal(second.Id, coordinator.CurrentStatus.ActiveNode?.Id);
        Assert.Equal(ConnectionState.Connected, coordinator.CurrentStatus.State);
    }

    [Fact]
    public async Task AutoConnectDoesNotRunSeparateHealthBatchBeforeTunnelVerification()
    {
        var node = await AddHealthyNodeAsync("cached-health-stale");
        var health = (await _healthRepo.GetNodeHealthAsync(node.Id))!;
        health.LastTestedAt = DateTime.UtcNow.AddDays(-1);
        await _healthRepo.SaveNodeHealthAsync(health);
        _packageManager.BinaryPath = Environment.ProcessPath!;
        _coreRegistry.Adapter = new TestConfigAdapter { IsValid = true };
        _coreRegistry.Core.LaunchArgumentsTemplate = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 60\"";
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        _portAllocator.HttpPort = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        _monitor.ProbeResults.Enqueue(false);
        await using var coordinator = CreateCoordinator();

        Assert.False(await coordinator.ConnectAutoAsync());

        Assert.Equal(0, _healthEngine.RunTestCalls);
        Assert.Equal(1, _monitor.ProbeCalls);
    }

    [SkippableFact]
    public async Task AutoConnectStopsAStalledTunnelProbeAtTheOverallDeadline()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        var node = await AddHealthyNodeAsync("stalled-probe");
        _packageManager.BinaryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        _coreRegistry.Adapter = new TestConfigAdapter { IsValid = true };
        _coreRegistry.Core.LaunchArgumentsTemplate = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 60\"";
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        _portAllocator.HttpPort = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        _monitor.ProbeOverride = async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return false;
        };
        await using var coordinator = CreateCoordinator();
        typeof(ConnectionCoordinator)
            .GetField("_failoverOptions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(coordinator, new FailoverOptions { OverallConnectionTimeoutSeconds = 1 });
        using var safetyCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var timer = System.Diagnostics.Stopwatch.StartNew();

        var connected = await coordinator.ConnectAutoAsync(ct: safetyCts.Token);

        Assert.False(connected);
        Assert.InRange(timer.Elapsed.TotalSeconds, 0.8, 4.5);
        Assert.Equal(ConnectionState.Error, coordinator.CurrentStatus.State);
        Assert.Contains("превышено время подключения", coordinator.CurrentStatus.StatusDetails, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, _monitor.ProbeCalls);
    }

    [SkippableFact]
    public async Task AutoConnectUsesEachCandidatesCompatibleCoreDuringTunnelVerification()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        var xrayNode = await AddHealthyNodeAsync("a-xray", protocol: ProxyProtocol.Vless);
        var singBoxNode = await AddHealthyNodeAsync("b-sing-box", protocol: ProxyProtocol.Hysteria2);
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        _portAllocator.HttpPort = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        _packageManager.BinaryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        _coreRegistry.Adapter = new TestConfigAdapter
        {
            IsValid = true,
            SupportedProtocols = new HashSet<ProxyProtocol> { ProxyProtocol.Vless }
        };
        _coreRegistry.SingBoxAdapter = new TestConfigAdapter
        {
            CoreId = "sing-box",
            IsValid = true,
            SupportedProtocols = new HashSet<ProxyProtocol> { ProxyProtocol.Hysteria2 }
        };
        _coreRegistry.Core.LaunchArgumentsTemplate = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 60\"";
        _coreRegistry.SingBoxCore.LaunchArgumentsTemplate = _coreRegistry.Core.LaunchArgumentsTemplate;
        _monitor.ProbeResults.Enqueue(false);
        _monitor.ProbeResults.Enqueue(true);
        var selector = new AutoNodeSelector(
            new TestProtocolCoreCompatibilityService(),
            new ProtocolTestCoreSelectionEngine());
        await using var coordinator = CreateCoordinator(selector: selector);
        var attemptDetails = new List<string>();
        coordinator.EventRecorded += e => attemptDetails.Add($"{e.EventType}:{e.ToNodeId}:{e.CoreId}:{e.Reason}");

        var options = new AutoSelectionOptions { FavoriteNodeIds = new HashSet<string> { xrayNode.Id } };
        var connected = await coordinator.ConnectAutoAsync(options);
        Assert.True(connected, $"{coordinator.CurrentStatus.StatusDetails}; {string.Join(" | ", attemptDetails)}");

        Assert.Equal(singBoxNode.Id, coordinator.CurrentStatus.ActiveNode?.Id);
        Assert.Equal("sing-box", coordinator.CurrentStatus.ActiveCoreId);
        Assert.Equal(2, _monitor.ProbeCalls);
    }

    private ConnectionCoordinator CreateCoordinator(IDesiredStateService? desired = null, IJobObjectFactory? jobs = null,
        IAutoNodeSelector? selector = null, IBaselineNetworkChecker? baselineChecker = null) =>
        new(_subRepo, _healthRepo, selector ?? _selector, _coreRegistry, _packageManager, _portAllocator,
            baselineChecker ?? _baselineChecker, _modeController, _monitor, _eventRepo, _healthEngine, desiredStateService: desired,
            jobObjectFactory: jobs);

    private async Task<ProxyNode> AddHealthyNodeAsync(string id, bool excluded = false, bool disabledSubscription = false,
        ProxyProtocol protocol = ProxyProtocol.Vless)
    {
        var node = new ProxyNode
        {
            Id = id,
            Remark = id,
            Address = "192.0.2.1",
            Port = 443,
            Protocol = protocol,
            UserId = Guid.NewGuid().ToString(),
            IsExcluded = excluded
        };
        if (disabledSubscription)
        {
            var sub = new Subscription { Id = "disabled-sub", Name = "Disabled", Url = "https://example.invalid/sub", Enabled = false };
            await _subRepo.AddSubscriptionAsync(sub);
            node.SubscriptionId = sub.Id;
        }
        await _subRepo.AddNodeAsync(node, node.SubscriptionId);
        await _healthRepo.SaveNodeHealthAsync(new NodeHealth
        {
            NodeId = node.Id,
            Status = NodeHealthStatus.Healthy,
            Score = 90,
            Confidence = 90,
            LastRttMs = 50,
            MedianRttMs = 50,
            LastTestedAt = DateTime.UtcNow
        });
        return node;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static Task SimulateSleepAndResume(ConnectionCoordinator coordinator)
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var status = (ActiveConnectionStatus)typeof(ConnectionCoordinator).GetField("_status", flags)!.GetValue(coordinator)!;
        status.State = ConnectionState.Connected;
        status.ActiveNode = new ProxyNode { Id = "sleep-node" };
        var handler = typeof(ConnectionCoordinator).GetMethod("OnPowerModeChanged", flags)!;
        handler.Invoke(coordinator, [null, new Microsoft.Win32.PowerModeChangedEventArgs(Microsoft.Win32.PowerModes.Suspend)]);
        handler.Invoke(coordinator, [null, new Microsoft.Win32.PowerModeChangedEventArgs(Microsoft.Win32.PowerModes.Resume)]);
        return (Task)typeof(ConnectionCoordinator).GetField("_resumeTask", flags)!.GetValue(coordinator)!;
    }

    private sealed class FakeDesiredStateService(string lastNodeId) : IDesiredStateService
    {
        private DesiredState _state = new() { LastKnownWorkingNodeId = lastNodeId };
        public Task<DesiredState> GetDesiredStateAsync(CancellationToken ct = default) => Task.FromResult(_state);
        public Task SaveDesiredStateAsync(DesiredState state, CancellationToken ct = default)
        {
            _state = state;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeConnectionModeController : IConnectionModeController
    {
        public ConnectionMode Mode => ConnectionMode.SystemProxy;
        public bool RoutingApplied { get; private set; }
        public bool RoutingRestored { get; private set; }
        public bool ThrowOnApply { get; set; }
        public TaskCompletionSource? ApplyStarted { get; set; }
        public TaskCompletionSource? ApplyGate { get; set; }

        public async Task ApplyRoutingAsync(int localHttpPort, int localSocksPort, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (ThrowOnApply) throw new InvalidOperationException("Simulated proxy write failure");
            RoutingApplied = true;
            RoutingRestored = false;
            ApplyStarted?.TrySetResult();
            if (ApplyGate != null) await ApplyGate.Task.WaitAsync(ct);
        }

        public Task RestoreRoutingAsync(CancellationToken ct = default)
        {
            RoutingRestored = true;
            RoutingApplied = false;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeActiveConnectionMonitor : IActiveConnectionMonitor
    {
#pragma warning disable CS0067
        public event Action<int>? LatencySampled;
        public event Action<ProbeFailureType, string>? FailureDetected;
#pragma warning restore CS0067

        public bool IsMonitoring { get; private set; }
        public void ReportSuccess(int latency) => LatencySampled?.Invoke(latency);
        public void ReportFailure() => FailureDetected?.Invoke(ProbeFailureType.HttpTimeout, "Simulated timeout");

        public void StartMonitoring(int localHttpPort, FailoverOptions options) => IsMonitoring = true;
        public void StopMonitoring() => IsMonitoring = false;
        public Queue<bool> ProbeResults { get; } = new();
        public int ProbeCalls { get; private set; }
        public Func<CancellationToken, Task<bool>>? ProbeOverride { get; set; }
        public Task<bool> ProbeCurrentConnectionAsync(int localHttpPort, int timeoutSeconds, bool raiseEvents = true, CancellationToken ct = default)
        {
            ProbeCalls++;
            if (ProbeOverride != null) return ProbeOverride(ct);
            return Task.FromResult(ProbeResults.Count == 0 || ProbeResults.Dequeue());
        }

        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeCoreRegistry : ICoreRegistry
    {
        public ICoreAdapter? Adapter { get; set; }
        public ICoreAdapter? SingBoxAdapter { get; set; }
        public CoreDefinition Core { get; } = new() { Id = "xray", DisplayName = "Test core", SupportedProtocols = [ProxyProtocol.Vless] };
        public CoreDefinition SingBoxCore { get; } = new() { Id = "sing-box", DisplayName = "Test sing-box core", SupportedProtocols = [ProxyProtocol.Hysteria2] };
        public void RegisterDefinition(CoreDefinition definition) { }
        public void RegisterAdapter(ICoreAdapter adapter) { }
        public IReadOnlyList<CoreDefinition> GetAllDefinitions() => Array.Empty<CoreDefinition>();
        public CoreDefinition? GetDefinition(string coreId) => coreId switch { "xray" => Core, "sing-box" => SingBoxCore, _ => null };
        public IReadOnlyList<ICoreAdapter> GetAllAdapters() => Array.Empty<ICoreAdapter>();
        public IReadOnlyList<CoreDefinition> GetUniversalCores() => [Core, SingBoxCore];
        public IReadOnlyList<CoreDefinition> GetDedicatedCores() => Array.Empty<CoreDefinition>();
        public ICoreAdapter? GetAdapter(string coreId) => coreId == "sing-box" ? SingBoxAdapter : Adapter;
    }

    private sealed class FakeCorePackageManager : ICorePackageManager
    {
        public string BinaryPath { get; set; } = "dummy/path/xray.exe";
        public string RuntimeCoresDirectory => "dummy/cores";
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
        public string? GetCoreExecutablePath(string coreId) => BinaryPath;
        public bool IsCoreInstalled(string coreId) => true;
    }

    private sealed class FakePortAllocator : IPortAllocator
    {
        public int HttpPort { get; set; } = 10809;
        public int ReleasedPairs { get; private set; }
        public Task<(int SocksPort, int HttpPort)> AllocatePortPairAsync(CancellationToken ct = default) => Task.FromResult((10808, HttpPort));
        public void ReleasePortPair(int socksPort, int httpPort) => ReleasedPairs++;
        public Task<IReadOnlyList<int>> AllocatePortsAsync(int count, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<int>>(Enumerable.Range(10808, count).ToList());
        public void ReleasePorts(IEnumerable<int> ports) { }
    }

    private sealed class RecordingJobFactory : IJobObjectFactory
    {
        public RecordingJob Job { get; } = new();
        public IJobObject CreateJobObject() => Job;
    }

    private sealed class RecordingJob : IJobObject
    {
        public int? ProcessId { get; private set; }
        public bool Disposed { get; private set; }
        public bool AssignProcess(System.Diagnostics.Process process) { ProcessId = process.Id; return true; }
        public void Dispose() => Disposed = true;
    }

    private sealed class TestConfigAdapter : ICoreAdapter
    {
        public string CoreId { get; init; } = "xray";
        public IReadOnlySet<ProxyProtocol>? SupportedProtocols { get; init; }
        public bool IsValid { get; init; }
        public Func<int, CancellationToken, string> Generate { get; init; } = (_, _) => "{}";
        public string DisplayName => "Test";
        public CoreCapabilities Capabilities => CoreCapabilities.SystemProxy;
        public CoreDefinition Definition => new() { Id = CoreId };
        public bool Supports(ProxyProtocol protocol, TransportType transport, SecurityType security) =>
            SupportedProtocols == null || SupportedProtocols.Contains(protocol);
        public Task<string> GetVersionAsync(string binaryPath, CancellationToken ct = default) => Task.FromResult("test");
        public Task<(bool IsValid, string Output)> ValidateConfigAsync(string binaryPath, string configPath, CancellationToken ct = default) =>
            Task.FromResult((IsValid, "Simulated config rejection"));
        public Task<string> GenerateClientConfigJsonAsync(ProxyNode node, int localSocksPort, int localHttpPort, CancellationToken ct = default)
        {
            if (!Supports(node.Protocol, node.Transport, node.Security))
                throw new InvalidOperationException($"{CoreId} does not support {node.Protocol}.");
            return Task.FromResult(Generate(localHttpPort, ct));
        }
        public Task<string> GenerateClientConfigJsonAsync(ProxyNode node, int localSocksPort, int localHttpPort, RoutingProfile? profile, CancellationToken ct = default) =>
            GenerateClientConfigJsonAsync(node, localSocksPort, localHttpPort, ct);
        public Task<string> GenerateBatchClientConfigJsonAsync(IReadOnlyList<(ProxyNode Node, int Port)> nodePorts, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<string> GenerateTunConfigJsonAsync(ProxyNode node, TunOptions tunOptions, RoutingProfile? profile = null, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeBaselineChecker : IBaselineNetworkChecker
    {
        private readonly bool _available;
        public int CheckCount { get; private set; }
        public FakeBaselineChecker(bool available) => _available = available;
        public Task<bool> IsNetworkAvailableAsync(CancellationToken ct = default)
        {
            CheckCount++;
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(_available);
        }
        public Task<(bool IsOk, int LatencyMs, string? Error)> ProbeBaselineAsync(CancellationToken ct = default) => Task.FromResult((_available, 20, (string?)null));
    }

    private sealed class BlockingBaselineChecker : IBaselineNetworkChecker
    {
        private int _checkCount;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool CancellationObserved { get; private set; }
        public int CheckCount => Volatile.Read(ref _checkCount);

        public async Task<bool> IsNetworkAvailableAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref _checkCount);
            Entered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                CancellationObserved = true;
                throw;
            }
        }

        public Task<(bool IsOk, int LatencyMs, string? Error)> ProbeBaselineAsync(CancellationToken ct = default) =>
            Task.FromResult((true, 20, (string?)null));
    }

    private sealed class FakeHealthEngine : INodeHealthEngine
    {
#pragma warning disable CS0067
        public event Action<HealthProgress>? ProgressChanged;
        public event Action<NodeProbeResult>? NodeTested;
#pragma warning restore CS0067
        public bool IsTesting => false;
        public int RunTestCalls { get; private set; }

        public Task<HealthTestSession> RunTestAsync(IReadOnlyList<ProxyNode> nodes, HealthTestOptions options, CancellationToken ct = default)
        {
            RunTestCalls++;
            return Task.FromResult(new HealthTestSession { TotalNodes = nodes.Count, CompletedNodes = nodes.Count });
        }

        public Task CancelAsync() => Task.CompletedTask;
    }

    private sealed class TestProtocolCoreCompatibilityService : IProtocolCoreCompatibilityService
    {
        public IReadOnlyList<CoreDefinition> GetCompatibleDefinitions(ProxyNode node) => new[] { new CoreDefinition { Id = "xray", DisplayName = "Xray Core" } };
        public IReadOnlyList<CoreDefinition> GetCompatibleDefinitions(ProxyProtocol protocol, TransportType transport, SecurityType security) => new[] { new CoreDefinition { Id = "xray", DisplayName = "Xray Core" } };
        public bool IsCompatible(string coreId, ProxyNode node) => true;
        public bool IsCompatible(string coreId, ProxyProtocol protocol, TransportType transport, SecurityType security) => true;
    }

    private sealed class TestCoreSelectionEngine : ICoreSelectionEngine
    {
        public CoreSelectionResult SelectCore(ProxyNode node, ConnectionMode mode, CorePreferences? preferences = null)
        {
            return new CoreSelectionResult
            {
                PreferredCore = new CoreDefinition
                {
                    Id = "xray",
                    DisplayName = "Xray Core",
                    Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.Tun
                }
            };
        }
    }

    private sealed class ProtocolTestCoreSelectionEngine : ICoreSelectionEngine
    {
        public CoreSelectionResult SelectCore(ProxyNode node, ConnectionMode mode, CorePreferences? preferences = null)
        {
            var coreId = node.Protocol == ProxyProtocol.Hysteria2 ? "sing-box" : "xray";
            return new CoreSelectionResult
            {
                PreferredCore = new CoreDefinition
                {
                    Id = coreId,
                    DisplayName = coreId,
                    SupportedProtocols = [node.Protocol],
                    Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.Tun
                }
            };
        }
    }
}
