using FluentAssertions;
using GXBRIEL.VPN.Application.Coordination;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

#pragma warning disable CS0067

public sealed class DesiredStateUnitTests
{
    [Fact]
    public void DesiredState_DefaultValues_AreSensible()
    {
        var state = new DesiredState();

        state.DesiredVpnState.Should().Be(ConnectionState.Disconnected);
        state.DesiredConnectionMode.Should().Be(ConnectionMode.SystemProxy);
        state.AutoEnabled.Should().BeTrue();
        state.StartWithWindows.Should().BeFalse();
        state.StartMinimizedToTray.Should().BeTrue();
    }

    [Fact]
    public async Task AppLifecycleCoordinator_StartupWithDesiredDisconnected_DoesNotInitiateConnection()
    {
        var fakeProxy = new FakeSystemProxyManager();
        var fakeDesired = new FakeDesiredStateService(new DesiredState { DesiredVpnState = ConnectionState.Disconnected });
        var fakeCoord = new FakeConnectionCoordinator();
        var fakeBaseline = new FakeBaselineChecker(true);
        var fakeStartup = new FakeStartupManager();

        var lifecycle = new AppLifecycleCoordinator(fakeProxy, fakeDesired, fakeCoord, fakeBaseline, fakeStartup);

        await lifecycle.InitializeOnStartupAsync(isSilentLaunch: true);

        fakeCoord.ConnectAutoCalled.Should().BeFalse();
        fakeProxy.StaleCheckCalled.Should().BeTrue();
    }

    [Fact]
    public async Task AppLifecycleCoordinator_StartupWithDesiredConnected_WhenOnline_RestoresVpn()
    {
        var fakeProxy = new FakeSystemProxyManager();
        var fakeDesired = new FakeDesiredStateService(new DesiredState
        {
            DesiredVpnState = ConnectionState.Connected,
            AutoEnabled = true
        });
        var fakeCoord = new FakeConnectionCoordinator();
        var fakeBaseline = new FakeBaselineChecker(true);
        var fakeStartup = new FakeStartupManager();

        var lifecycle = new AppLifecycleCoordinator(fakeProxy, fakeDesired, fakeCoord, fakeBaseline, fakeStartup);

        await lifecycle.InitializeOnStartupAsync(isSilentLaunch: true);

        fakeCoord.ConnectAutoCalled.Should().BeTrue();
    }

    [Fact]
    public async Task AppLifecycleCoordinator_StartupWithDesiredConnected_WhenOffline_WaitsForNetwork()
    {
        var fakeProxy = new FakeSystemProxyManager();
        var fakeDesired = new FakeDesiredStateService(new DesiredState
        {
            DesiredVpnState = ConnectionState.Connected,
            AutoEnabled = true
        });
        var fakeCoord = new FakeConnectionCoordinator();
        var fakeBaseline = new FakeBaselineChecker(false); // Offline
        var fakeStartup = new FakeStartupManager();

        var lifecycle = new AppLifecycleCoordinator(fakeProxy, fakeDesired, fakeCoord, fakeBaseline, fakeStartup);

        await lifecycle.InitializeOnStartupAsync(isSilentLaunch: true);

        fakeCoord.ConnectAutoCalled.Should().BeFalse();
    }

    private sealed class FakeSystemProxyManager : ISystemProxyManager
    {
        public bool StaleCheckCalled { get; private set; }
        public Task<SystemProxySnapshot> CaptureSnapshotAsync(CancellationToken ct = default) => Task.FromResult(new SystemProxySnapshot());
        public Task ApplyProxyAsync(int httpPort, int socksPort, string? bypassList = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task RestoreSnapshotAsync(SystemProxySnapshot? snapshot = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> DetectAndRecoverStaleProxyAsync(CancellationToken ct = default)
        {
            StaleCheckCalled = true;
            return Task.FromResult(false);
        }
        public Task NotifyWinINetAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeDesiredStateService : IDesiredStateService
    {
        private DesiredState _state;
        public FakeDesiredStateService(DesiredState state) => _state = state;
        public Task<DesiredState> GetDesiredStateAsync(CancellationToken ct = default) => Task.FromResult(_state);
        public Task SaveDesiredStateAsync(DesiredState state, CancellationToken ct = default)
        {
            _state = state;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStartupManager : IStartupManager
    {
        public bool IsStartupEnabled() => false;
        public void EnableStartup(bool silent = true) { }
        public void DisableStartup() { }
    }

    private sealed class FakeBaselineChecker : IBaselineNetworkChecker
    {
        private readonly bool _online;
        public FakeBaselineChecker(bool online) => _online = online;
        public Task<bool> IsNetworkAvailableAsync(CancellationToken ct = default) => Task.FromResult(_online);
        public Task<(bool IsOk, int LatencyMs, string? Error)> ProbeBaselineAsync(CancellationToken ct = default) => Task.FromResult((_online, 20, (string?)null));
    }

    private sealed class FakeConnectionCoordinator : IConnectionCoordinator
    {
        public event Action<NodeHealth>? ActiveNodeHealthChanged;
        public event Action<ActiveConnectionStatus>? StateChanged;
        public event Action<ActiveConnectionEvent>? EventRecorded;
        public event Action<string, string>? NodeDeadDetected;
        public bool IsAutoMode => true;
        public bool KillSwitchEnabled { get; set; }
        public void SetKillSwitchEnabled(bool enabled) => KillSwitchEnabled = enabled;
        public void SetConnectionModeController(IConnectionModeController modeController) { }
        public void SetCountryFilter(string? country) { }
        public void SetAutoFailoverEnabled(bool enabled) { }
        public ActiveConnectionStatus CurrentStatus { get; set; } = new();

        public bool ConnectAutoCalled { get; private set; }

        public Task<bool> ConnectAutoAsync(AutoSelectionOptions? autoOptions = null, CancellationToken ct = default)
        {
            ConnectAutoCalled = true;
            return Task.FromResult(true);
        }

        public string? ActiveRoutingProfileId { get; set; }
        public Task SetRoutingProfileAsync(string profileId, CancellationToken ct = default)
        {
            ActiveRoutingProfileId = profileId;
            return Task.CompletedTask;
        }

        public Task<bool> ConnectNodeAsync(string nodeId, CancellationToken ct = default) => Task.FromResult(true);
        public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> TriggerFailoverAsync(string reason, CancellationToken ct = default) => Task.FromResult(true);
        public Task<IReadOnlyList<ActiveConnectionEvent>> GetRecentEventsAsync(int limit = 50, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ActiveConnectionEvent>>(Array.Empty<ActiveConnectionEvent>());
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

#pragma warning restore CS0067
