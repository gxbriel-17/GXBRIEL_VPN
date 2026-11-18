using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.Application.Coordination;

public sealed class AppLifecycleCoordinator : IAppLifecycleCoordinator
{
    private readonly ISystemProxyManager _proxyManager;
    private readonly IDesiredStateService _desiredStateService;
    private readonly IConnectionCoordinator _connectionCoordinator;
    private readonly IBaselineNetworkChecker _baselineChecker;
    private readonly IStartupManager _startupManager;
    private readonly ILogger<AppLifecycleCoordinator>? _logger;

    private bool _disposed;

    public AppLifecycleCoordinator(
        ISystemProxyManager proxyManager,
        IDesiredStateService desiredStateService,
        IConnectionCoordinator connectionCoordinator,
        IBaselineNetworkChecker baselineChecker,
        IStartupManager startupManager,
        ILogger<AppLifecycleCoordinator>? logger = null)
    {
        _proxyManager = proxyManager;
        _desiredStateService = desiredStateService;
        _connectionCoordinator = connectionCoordinator;
        _baselineChecker = baselineChecker;
        _startupManager = startupManager;
        _logger = logger;
    }

    public async Task InitializeOnStartupAsync(bool isSilentLaunch, CancellationToken ct = default)
    {
        _logger?.LogInformation("Application lifecycle initializing (SilentLaunch: {IsSilent}).", isSilentLaunch);

        // 1. Crash Recovery: Detect and recover stale system proxy left behind by previous unexpected termination
        try
        {
            var recovered = await _proxyManager.DetectAndRecoverStaleProxyAsync(ct);
            if (recovered)
            {
                _logger?.LogWarning("Stale System Proxy state was successfully cleaned up on startup.");
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Stale proxy check encountered error: {Message}", ex.Message);
        }

        // 2. Load Desired State
        DesiredState desired;
        try
        {
            desired = await _desiredStateService.GetDesiredStateAsync(ct);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to load desired state, using defaults: {Message}", ex.Message);
            desired = new DesiredState();
        }

        // Synchronize Windows startup setting
        if (desired.StartWithWindows && !_startupManager.IsStartupEnabled())
        {
            _startupManager.EnableStartup(desired.StartMinimizedToTray);
        }

        // 3. Restore VPN if Desired State was Connected
        if (desired.DesiredVpnState == ConnectionState.Connected)
        {
            _logger?.LogInformation("Desired state indicates VPN should be active. Checking network readiness...");

            var isOnline = await _baselineChecker.IsNetworkAvailableAsync(ct);
            if (!isOnline)
            {
                _logger?.LogInformation("Baseline Internet unavailable on startup. Waiting for network...");
                // Background task or coordinator will handle network recovery
                return;
            }

            _logger?.LogInformation("Network online. Restoring VPN connection...");
            if (desired.AutoEnabled || string.IsNullOrEmpty(desired.LastKnownWorkingNodeId))
            {
                await _connectionCoordinator.ConnectAutoAsync(null, ct);
            }
            else
            {
                var connected = await _connectionCoordinator.ConnectNodeAsync(desired.LastKnownWorkingNodeId, ct);
                if (!connected && desired.AutoEnabled)
                {
                    _logger?.LogWarning("Last known working node failed, falling back to AUTO selection.");
                    await _connectionCoordinator.ConnectAutoAsync(null, ct);
                }
            }
        }
    }

    public async Task ShutdownAsync(CancellationToken ct = default)
    {
        _logger?.LogInformation("Application lifecycle shutting down.");

        try
        {
            // Persist current active status to desired state
            var currentStatus = _connectionCoordinator.CurrentStatus;
            var desired = await _desiredStateService.GetDesiredStateAsync(ct);

            desired.LastKnownWorkingNodeId = currentStatus.ActiveNode?.Id ?? desired.LastKnownWorkingNodeId;
            desired.UpdatedAt = DateTime.UtcNow;

            await _desiredStateService.SaveDesiredStateAsync(desired, ct);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Error saving desired state during shutdown: {Message}", ex.Message);
        }

        // Graceful coordinator disconnect
        try
        {
            await _connectionCoordinator.DisconnectAsync(ct);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Error disconnecting coordinator during shutdown: {Message}", ex.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
