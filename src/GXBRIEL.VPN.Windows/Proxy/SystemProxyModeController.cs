using System.Runtime.Versioning;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.Windows.Proxy;

[SupportedOSPlatform("windows")]
public sealed class SystemProxyModeController : IConnectionModeController
{
    private readonly ISystemProxyManager _proxyManager;
    private readonly ILogger<SystemProxyModeController>? _logger;

    public ConnectionMode Mode => ConnectionMode.SystemProxy;

    public SystemProxyModeController(
        ISystemProxyManager proxyManager,
        ILogger<SystemProxyModeController>? logger = null)
    {
        _proxyManager = proxyManager;
        _logger = logger;
    }

    public async Task ApplyRoutingAsync(int localHttpPort, int localSocksPort, CancellationToken ct = default)
    {
        if (localHttpPort <= 0)
            throw new ArgumentException("Invalid local HTTP port for System Proxy.", nameof(localHttpPort));

        _logger?.LogInformation("Applying System Proxy routing for local HTTP port {Port}.", localHttpPort);
        await _proxyManager.ApplyProxyAsync(localHttpPort, localSocksPort, null, ct);
    }

    public async Task RestoreRoutingAsync(CancellationToken ct = default)
    {
        _logger?.LogInformation("Restoring original Windows System Proxy settings.");
        await _proxyManager.RestoreSnapshotAsync(null, ct);
    }
}
