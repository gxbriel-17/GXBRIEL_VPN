using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace GXBRIEL.VPN.Windows.Proxy;

[SupportedOSPlatform("windows")]
public sealed class SystemProxyManager : ISystemProxyManager
{
    private const string DefaultInternetSettingsKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private const string DefaultBypassList = "<local>;localhost;127.*;10.*;172.16.*;172.17.*;172.18.*;172.19.*;172.20.*;172.21.*;172.22.*;172.23.*;172.24.*;172.25.*;172.26.*;172.27.*;172.28.*;172.29.*;172.30.*;172.31.*;192.168.*";
    private const string ManagedProxyMarker = "GXBRIEL_VPN";
    private static readonly string DefaultSnapshotPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GXBRIEL_VPN",
        "data",
        "system-proxy-snapshot.json");

    private const int INTERNET_OPTION_SETTINGS_CHANGED = 39;
    private const int INTERNET_OPTION_REFRESH = 37;

    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

    private readonly ILogger<SystemProxyManager>? _logger;
    private readonly string _internetSettingsKey;
    private readonly string _snapshotPath;
    private SystemProxySnapshot? _persistedPreGxbrielSnapshot;

    public SystemProxyManager(ILogger<SystemProxyManager>? logger = null, string? settingsKey = null, string? snapshotPath = null)
    {
        _logger = logger;
        _internetSettingsKey = settingsKey ?? DefaultInternetSettingsKey;
        _snapshotPath = snapshotPath ?? DefaultSnapshotPath;
    }

    public Task<SystemProxySnapshot> CaptureSnapshotAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(new SystemProxySnapshot());
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_internetSettingsKey, writable: false);
            if (key == null)
            {
                return Task.FromResult(new SystemProxySnapshot());
            }

            var proxyEnableVal = key.GetValue("ProxyEnable");
            var isEnabled = proxyEnableVal is int intVal && intVal == 1;
            var proxyServer = key.GetValue("ProxyServer") as string;
            var proxyOverride = key.GetValue("ProxyOverride") as string;
            var autoConfigUrl = key.GetValue("AutoConfigURL") as string;

            var snapshot = new SystemProxySnapshot
            {
                ProxyEnable = isEnabled,
                ProxyServer = proxyServer,
                ProxyOverride = proxyOverride,
                AutoConfigURL = autoConfigUrl,
                CapturedAt = DateTime.UtcNow,
                IsManagedByGxbriel = !string.IsNullOrWhiteSpace(proxyOverride) &&
                                     proxyOverride.Contains(ManagedProxyMarker, StringComparison.OrdinalIgnoreCase)
            };

            return Task.FromResult(snapshot);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to capture current Windows proxy settings snapshot: {Message}", ex.Message);
            return Task.FromResult(new SystemProxySnapshot());
        }
    }

    public async Task ApplyProxyAsync(int httpPort, int socksPort, string? bypassList = null, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return;

        ct.ThrowIfCancellationRequested();
        if (httpPort is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(httpPort));

        // If we haven't stored original user settings yet, capture before modifying
        if (_persistedPreGxbrielSnapshot == null)
        {
            var current = await CaptureSnapshotAsync(ct);
            if (IsGxbrielManagedSnapshot(current))
            {
                _persistedPreGxbrielSnapshot = LoadPersistedSnapshot();
            }
            else
            {
                PersistSnapshot(current);
                _persistedPreGxbrielSnapshot = current;
            }
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_internetSettingsKey, writable: true)
                ?? throw new InvalidOperationException("Windows proxy settings key is unavailable.");
            if (key != null)
            {
                key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
                key.SetValue("ProxyServer", $"127.0.0.1:{httpPort}", RegistryValueKind.String);
                key.SetValue("ProxyOverride", AppendManagedMarker(bypassList ?? DefaultBypassList), RegistryValueKind.String);
                try { key.DeleteValue("AutoConfigURL", false); } catch { }
            }

            await NotifyWinINetAsync(ct);
            _logger?.LogInformation("Windows System Proxy applied to 127.0.0.1:{HttpPort}.", httpPort);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to apply Windows System Proxy: {Message}", ex.Message);
            throw;
        }
    }

    public async Task RestoreSnapshotAsync(SystemProxySnapshot? snapshot = null, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return;

        if (snapshot == null && !IsGxbrielManagedSnapshot(await CaptureSnapshotAsync(ct)))
        {
            // Another application or the user has replaced our proxy since connection.
            _persistedPreGxbrielSnapshot = null;
            ClearPersistedSnapshot();
            return;
        }

        var targetSnapshot = snapshot ?? _persistedPreGxbrielSnapshot ?? LoadPersistedSnapshot() ?? new SystemProxySnapshot { ProxyEnable = false };

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_internetSettingsKey, writable: true)
                ?? throw new InvalidOperationException("Windows proxy settings key is unavailable.");
            if (key != null)
            {
                key.SetValue("ProxyEnable", targetSnapshot.ProxyEnable ? 1 : 0, RegistryValueKind.DWord);

                if (!string.IsNullOrEmpty(targetSnapshot.ProxyServer))
                {
                    key.SetValue("ProxyServer", targetSnapshot.ProxyServer, RegistryValueKind.String);
                }
                else
                {
                    try { key.DeleteValue("ProxyServer", false); } catch { }
                }

                if (!string.IsNullOrEmpty(targetSnapshot.ProxyOverride))
                {
                    key.SetValue("ProxyOverride", targetSnapshot.ProxyOverride, RegistryValueKind.String);
                }
                else
                {
                    try { key.DeleteValue("ProxyOverride", false); } catch { }
                }

                if (!string.IsNullOrEmpty(targetSnapshot.AutoConfigURL))
                {
                    key.SetValue("AutoConfigURL", targetSnapshot.AutoConfigURL, RegistryValueKind.String);
                }
                else
                {
                    try { key.DeleteValue("AutoConfigURL", false); } catch { }
                }
            }

            await NotifyWinINetAsync(ct);
            ClearPersistedSnapshot();
            _persistedPreGxbrielSnapshot = null;
            _logger?.LogInformation("Windows System Proxy restored to previous state (ProxyEnable: {Enabled}).", targetSnapshot.ProxyEnable);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to restore previous Windows System Proxy state: {Message}", ex.Message);
        }
    }

    public async Task<bool> DetectAndRecoverStaleProxyAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            var current = await CaptureSnapshotAsync(ct);
            if (!current.ProxyEnable || string.IsNullOrEmpty(current.ProxyServer))
            {
                return false;
            }

            var localhostPorts = ExtractLocalhostPorts(current.ProxyServer);
            if (localhostPorts.Count > 0)
            {
                var isGxbrielManaged = IsGxbrielManagedSnapshot(current);
                var hasPersistedSnapshot = File.Exists(_snapshotPath);
                var allPortsDead = localhostPorts.All(port => !IsPortListening(port));
                var anyPortDead = localhostPorts.Any(port => !IsPortListening(port));

                // Recover only if GXBRIEL manages this proxy or left a snapshot behind.
                // Never clobber unowned third-party local proxies (e.g. Zapret, Clash, Burp).
                if ((isGxbrielManaged && anyPortDead) || (allPortsDead && (hasPersistedSnapshot || isGxbrielManaged)))
                {
                    _logger?.LogWarning("Detected stale Windows System Proxy on dead localhost port(s) {Ports}. Recovering...", string.Join(",", localhostPorts));
                    await RestoreSnapshotAsync(null, ct);
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Error checking for stale proxy state: {Message}", ex.Message);
            return false;
        }
    }

    public Task NotifyWinINetAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return Task.CompletedTask;

        try
        {
            InternetSetOption(IntPtr.Zero, INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
            InternetSetOption(IntPtr.Zero, INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "WinINet notification call failed: {Message}", ex.Message);
        }

        return Task.CompletedTask;
    }

    private static bool IsGxbrielManagedSnapshot(SystemProxySnapshot snapshot)
        => snapshot.IsManagedByGxbriel ||
           (!string.IsNullOrWhiteSpace(snapshot.ProxyOverride) &&
            snapshot.ProxyOverride.Contains(ManagedProxyMarker, StringComparison.OrdinalIgnoreCase));

    private static string AppendManagedMarker(string bypassList)
        => bypassList.Contains(ManagedProxyMarker, StringComparison.OrdinalIgnoreCase)
            ? bypassList
            : $"{bypassList};{ManagedProxyMarker}";

    private static IReadOnlyList<int> ExtractLocalhostPorts(string proxyServer)
    {
        var ports = new HashSet<int>();
        try
        {
            foreach (var rawPart in proxyServer.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var endpoint = rawPart.Contains('=', StringComparison.Ordinal)
                    ? rawPart[(rawPart.IndexOf('=') + 1)..]
                    : rawPart;

                endpoint = endpoint.Trim();
                if (endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    endpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    endpoint.StartsWith("socks://", StringComparison.OrdinalIgnoreCase))
                {
                    if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
                        continue;

                    if (IsLocalhost(uri.Host) && uri.Port > 0 && uri.Port <= 65535)
                    {
                        ports.Add(uri.Port);
                    }

                    continue;
                }

                var colonIndex = endpoint.LastIndexOf(':');
                if (colonIndex <= 0 || colonIndex == endpoint.Length - 1)
                    continue;

                var host = endpoint[..colonIndex].Trim('[', ']', ' ');
                var portPart = endpoint[(colonIndex + 1)..].Trim();
                if (IsLocalhost(host) && int.TryParse(portPart, out var port) && port > 0 && port <= 65535)
                {
                    ports.Add(port);
                }
            }
        }
        catch { }

        return ports.ToArray();
    }

    private static bool IsLocalhost(string host)
        => host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
           host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
           host.Equals("::1", StringComparison.OrdinalIgnoreCase);

    private void PersistSnapshot(SystemProxySnapshot snapshot)
    {
        var tempPath = _snapshotPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_snapshotPath)!);
            File.WriteAllText(tempPath, JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tempPath, _snapshotPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    private SystemProxySnapshot? LoadPersistedSnapshot()
    {
        try
        {
            if (!File.Exists(_snapshotPath))
                return null;

            return JsonSerializer.Deserialize<SystemProxySnapshot>(File.ReadAllText(_snapshotPath));
        }
        catch
        {
            return null;
        }
    }

    private void ClearPersistedSnapshot()
    {
        try
        {
            if (File.Exists(_snapshotPath))
                File.Delete(_snapshotPath);
        }
        catch { }
    }

    private static bool IsPortListening(int port)
    {
        try
        {
            using var client = new TcpClient();
            var connectTask = client.ConnectAsync("127.0.0.1", port);
            if (connectTask.Wait(300))
            {
                return client.Connected;
            }
        }
        catch
        {
            return false;
        }
        return false;
    }
}
