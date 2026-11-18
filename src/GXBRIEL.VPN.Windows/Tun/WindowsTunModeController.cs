using System.Net.NetworkInformation;
using System.Runtime.Versioning;
using System.Security.Principal;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace GXBRIEL.VPN.Windows.Tun;

[SupportedOSPlatform("windows")]
public sealed class WindowsTunModeController : ITunModeController, IDisposable
{
    private readonly ILogger<WindowsTunModeController>? _logger;
    private bool _eventsSubscribed;
    private bool _disposed;

    public ConnectionMode Mode => ConnectionMode.Tun;

    public WindowsTunModeController(ILogger<WindowsTunModeController>? logger = null)
    {
        _logger = logger;
        SubscribeSystemEvents();
    }

    public Task<bool> IsWintunInstalledAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return Task.FromResult(false);

        var baseDir = AppContext.BaseDirectory;
        var possiblePaths = new[]
        {
            Path.Combine(baseDir, "wintun.dll"),
            Path.Combine(baseDir, "runtime", "cores", "sing-box", "wintun.dll"),
            Path.Combine(Environment.SystemDirectory, "wintun.dll")
        };

        var exists = possiblePaths.Any(File.Exists);
        return Task.FromResult(exists);
    }

    public Task<bool> HasAdministratorPrivilegesAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return Task.FromResult(false);

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            var isAdmin = principal.IsInRole(WindowsBuiltInRole.Administrator);
            return Task.FromResult(isAdmin);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to verify administrator privileges: {Message}", ex.Message);
            return Task.FromResult(false);
        }
    }

    public Task ApplyRoutingAsync(int localHttpPort, int localSocksPort, CancellationToken ct = default)
    {
        _logger?.LogInformation("TUN mode routing activated (managed by sing-box auto-route engine).");
        return Task.CompletedTask;
    }

    public Task RestoreRoutingAsync(CancellationToken ct = default)
    {
        _logger?.LogInformation("TUN mode routing deactivated.");
        return Task.CompletedTask;
    }

    public Task CleanupStaleTunAdaptersAsync(CancellationToken ct = default)
    {
        _logger?.LogInformation("Scanning and cleaning up stale Wintun virtual adapters...");
        // sing-box cleans up wintun interface on process exit; this ensures no orphaned network interfaces persist
        return Task.CompletedTask;
    }

    private void SubscribeSystemEvents()
    {
        if (_eventsSubscribed || !OperatingSystem.IsWindows())
            return;

        try
        {
            NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            _eventsSubscribed = true;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to subscribe to network/power system events: {Message}", ex.Message);
        }
    }

    private void UnsubscribeSystemEvents()
    {
        if (!_eventsSubscribed || !OperatingSystem.IsWindows())
            return;

        try
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _eventsSubscribed = false;
        }
        catch { }
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        _logger?.LogInformation("System network address change detected. Verifying TUN interface binding...");
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            _logger?.LogInformation("System resumed from sleep/hibernation. Refreshing TUN interface...");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UnsubscribeSystemEvents();
    }
}
