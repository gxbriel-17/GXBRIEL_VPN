using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Principal;
using GXBRIEL.VPN.Application.PrivateRoute;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.Windows.PrivacyLock;

[SupportedOSPlatform("windows")]
public sealed class WindowsPrivacyLockService : IPrivacyLockService
{
    private const string RulePrefix = "GXBRIEL_PRIVACY_LOCK_";
    private readonly ILogger<WindowsPrivacyLockService>? _logger;
    private readonly object _lock = new();
    private bool _isActive;
    private string? _currentEntryIp;
    private bool _currentAllowLan;

    public bool IsActive
    {
        get
        {
            lock (_lock) return _isActive;
        }
    }

    public WindowsPrivacyLockService(ILogger<WindowsPrivacyLockService>? logger = null)
    {
        _logger = logger;
    }

    public async Task EngageAsync(string entryServerIp, bool allowLan = true, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryServerIp);

        lock (_lock)
        {
            _currentEntryIp = entryServerIp.Trim();
            _currentAllowLan = allowLan;
        }

        if (!IsAdministrator())
        {
            _logger?.LogWarning("Administrator privileges not available. Firewall rules cannot be applied. Hardware Privacy Lock inactive.");
            lock (_lock) _isActive = false;
            return;
        }

        try
        {
            await ApplyRulesAsync(_currentEntryIp, _currentAllowLan, ct);
            lock (_lock) _isActive = true;
            _logger?.LogInformation("Privacy Lock engaged. Allowed entry IP: {EntryIp}, Allow LAN: {AllowLan}", _currentEntryIp, _currentAllowLan);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to engage Privacy Lock firewall rules.");
            throw;
        }
    }

    public async Task UpdateEntryServerAsync(string newEntryServerIp, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newEntryServerIp);

        string entryIp;
        bool allowLan;
        lock (_lock)
        {
            _currentEntryIp = newEntryServerIp.Trim();
            entryIp = _currentEntryIp;
            allowLan = _currentAllowLan;
        }

        if (!IsAdministrator())
            return;

        try
        {
            // Update the allowed entry server rule without creating a leak window
            await RunNetshAsync($"advfirewall firewall set rule name=\"{RulePrefix}ALLOW_ENTRY\" new remoteip=\"{entryIp}\"", ct);
            _logger?.LogInformation("Privacy Lock updated with new entry IP: {EntryIp}", entryIp);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to update entry server rule. Re-applying all rules.");
            await ApplyRulesAsync(entryIp, allowLan, ct);
        }
    }

    public async Task DisengageAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            _isActive = false;
            _currentEntryIp = null;
        }

        if (!IsAdministrator())
            return;

        try
        {
            await RemoveAllLockRulesAsync(ct);
            _logger?.LogInformation("Privacy Lock disengaged and firewall rules removed.");
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to remove Privacy Lock firewall rules.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (IsActive)
        {
            await DisengageAsync();
        }
    }

    private async Task ApplyRulesAsync(string entryIp, bool allowLan, CancellationToken ct)
    {
        // 1. Delete old lock rules without reopening outbound policy (prevents any leak window during updates)
        await DeleteLockRulesOnlyAsync(ct);

        // 2. Allow Loopback (127.0.0.1, ::1)
        await RunNetshAsync($"advfirewall firewall add rule name=\"{RulePrefix}ALLOW_LOOPBACK\" dir=out action=allow remoteip=127.0.0.1,::1 enable=yes", ct);

        // 3. Allow Entry Node IP(s) exclusively
        await RunNetshAsync($"advfirewall firewall add rule name=\"{RulePrefix}ALLOW_ENTRY\" dir=out action=allow remoteip=\"{entryIp}\" enable=yes", ct);

        // 4. Allow DHCP (UDP 67-68) and TUN virtual subnet/interface so TUN + Kill Switch stays functional
        await RunNetshAsync($"advfirewall firewall add rule name=\"{RulePrefix}ALLOW_DHCP\" dir=out action=allow protocol=UDP localport=68 remoteport=67 enable=yes", ct);
        await RunNetshAsync($"advfirewall firewall add rule name=\"{RulePrefix}ALLOW_TUN_SUBNET\" dir=out action=allow localip=172.19.0.0/24 enable=yes", ct);

        // 5. Allow LAN (if enabled)
        if (allowLan)
        {
            await RunNetshAsync($"advfirewall firewall add rule name=\"{RulePrefix}ALLOW_LAN\" dir=out action=allow remoteip=\"10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,169.254.0.0/16\" enable=yes", ct);
        }

        // 6. Fail-closed: Set outbound firewall policy to blockoutbound.
        // In Windows Firewall, this allows our explicit ALLOW rules to function while dropping all other unroutable traffic without rule precedence conflicts.
        await RunNetshAsync("advfirewall set allprofiles firewallpolicy blockinbound,blockoutbound", ct);
    }

    private async Task DeleteLockRulesOnlyAsync(CancellationToken ct)
    {
        var rulesToDelete = new[]
        {
            $"{RulePrefix}BLOCK_ALL",
            $"{RulePrefix}ALLOW_ENTRY",
            $"{RulePrefix}ALLOW_LOOPBACK",
            $"{RulePrefix}ALLOW_DHCP",
            $"{RulePrefix}ALLOW_TUN_SUBNET",
            $"{RulePrefix}ALLOW_LAN",
            $"{RulePrefix}ALLOW_DNS_BOOTSTRAP"
        };

        foreach (var rule in rulesToDelete)
        {
            try
            {
                await RunNetshAsync($"advfirewall firewall delete rule name=\"{rule}\"", ct);
            }
            catch
            {
                // Rule might not exist, ignore
            }
        }
    }

    private async Task RemoveAllLockRulesAsync(CancellationToken ct)
    {
        await DeleteLockRulesOnlyAsync(ct);

        // Restore default outbound policy
        try
        {
            await RunNetshAsync("advfirewall set allprofiles firewallpolicy blockinbound,allowoutbound", ct);
        }
        catch { }
    }

    public static async Task CleanOrphanedRulesOnStartupAsync(CancellationToken ct = default)
    {
        if (!IsAdministrator()) return;
        try
        {
            var rulesToDelete = new[]
            {
                $"{RulePrefix}BLOCK_ALL",
                $"{RulePrefix}ALLOW_ENTRY",
                $"{RulePrefix}ALLOW_LOOPBACK",
                $"{RulePrefix}ALLOW_DHCP",
                $"{RulePrefix}ALLOW_TUN_SUBNET",
                $"{RulePrefix}ALLOW_LAN",
                $"{RulePrefix}ALLOW_DNS_BOOTSTRAP"
            };

            foreach (var rule in rulesToDelete)
            {
                try
                {
                    await RunNetshAsync($"advfirewall firewall delete rule name=\"{rule}\"", ct);
                }
                catch { }
            }

            await RunNetshAsync("advfirewall set allprofiles firewallpolicy blockinbound,allowoutbound", ct);
        }
        catch { }
    }

    private static async Task<string> RunNetshAsync(string arguments, CancellationToken ct)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "netsh.exe",
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        proc.Start();
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);

        await proc.WaitForExitAsync(ct);
        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        var output = string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;

        if (proc.ExitCode != 0 && !arguments.Contains("delete rule", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"netsh exited with code {proc.ExitCode}: {output.Trim()}");
        }

        return output;
    }

    private static bool IsAdministrator()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}
