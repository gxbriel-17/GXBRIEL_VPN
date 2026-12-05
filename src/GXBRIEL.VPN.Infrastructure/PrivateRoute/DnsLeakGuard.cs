using System.Runtime.Versioning;
using GXBRIEL.VPN.Application.PrivateRoute;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace GXBRIEL.VPN.Infrastructure.PrivateRoute;

public sealed class DnsLeakGuard : IDnsLeakGuard
{
    private readonly ILogger<DnsLeakGuard>? _logger;
    private readonly object _lock = new();
    private bool _isActive;
    private int? _previousSmartDnsValue;

    public bool IsActive
    {
        get
        {
            lock (_lock) return _isActive;
        }
    }

    public DnsLeakGuard(ILogger<DnsLeakGuard>? logger = null)
    {
        _logger = logger;
    }

    public Task ActivateAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_isActive) return Task.CompletedTask;
        }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                DisableSmartNameResolution();
                lock (_lock) _isActive = true;
                _logger?.LogInformation("DNS Leak Guard activated (Smart Name Resolution disabled).");
            }
            catch (Exception ex)
            {
                lock (_lock) _isActive = false;
                _logger?.LogWarning(ex, "Failed to set Smart Name Resolution registry policy: {Message}", ex.Message);
            }
        }

        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (!_isActive) return Task.CompletedTask;
            _isActive = false;
        }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                RestoreSmartNameResolution();
                _logger?.LogInformation("DNS Leak Guard deactivated.");
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to restore Smart Name Resolution registry policy: {Message}", ex.Message);
            }
        }

        return Task.CompletedTask;
    }

    [SupportedOSPlatform("windows")]
    private void DisableSmartNameResolution()
    {
        const string keyPath = @"Software\Policies\Microsoft\Windows NT\DNSClient";
        using var key = Registry.LocalMachine.CreateSubKey(keyPath, writable: true);
        if (key != null)
        {
            var current = key.GetValue("DisableSmartNameResolution");
            if (current is int val)
            {
                _previousSmartDnsValue = val;
            }
            key.SetValue("DisableSmartNameResolution", 1, RegistryValueKind.DWord);
        }
    }

    [SupportedOSPlatform("windows")]
    private void RestoreSmartNameResolution()
    {
        const string keyPath = @"Software\Policies\Microsoft\Windows NT\DNSClient";
        using var key = Registry.LocalMachine.OpenSubKey(keyPath, writable: true);
        if (key != null)
        {
            if (_previousSmartDnsValue.HasValue)
            {
                key.SetValue("DisableSmartNameResolution", _previousSmartDnsValue.Value, RegistryValueKind.DWord);
            }
            else
            {
                try { key.DeleteValue("DisableSmartNameResolution"); } catch { }
            }
        }
    }
}
