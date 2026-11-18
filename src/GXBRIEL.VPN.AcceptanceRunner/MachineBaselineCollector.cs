using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Windows.Proxy;

namespace GXBRIEL.VPN.AcceptanceRunner;

public sealed class MachineBaseline
{
    public string OsVersion { get; set; } = string.Empty;
    public string Architecture { get; set; } = string.Empty;
    public bool IsAdmin { get; set; }
    public List<NetworkInterfaceInfo> NetworkInterfaces { get; set; } = new();
    public List<string> DnsServers { get; set; } = new();
    public string? DefaultGateway { get; set; }
    public bool SupportsIPv4 { get; set; }
    public bool SupportsIPv6 { get; set; }
    public SystemProxySnapshot SystemProxy { get; set; } = new();
    public List<string> RunningGxCores { get; set; } = new();
    public List<string> WintunAdapters { get; set; } = new();
    public string DirectConnectivity { get; set; } = "NOT TESTED";
    public int DirectLatencyMs { get; set; } = -1;
    public string? DirectExitIp { get; set; }
}

public sealed class NetworkInterfaceInfo
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string InterfaceType { get; set; } = string.Empty;
    public List<string> UnicastAddresses { get; set; } = new();
    public List<string> Gateways { get; set; } = new();
}

public static class MachineBaselineCollector
{
    public static async Task<MachineBaseline> CollectAsync(SystemProxyManager proxyManager, Action<string>? log = null)
    {
        var baseline = new MachineBaseline
        {
            OsVersion = RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            IsAdmin = CheckIsAdmin(),
            SupportsIPv4 = Socket.OSSupportsIPv4,
            SupportsIPv6 = Socket.OSSupportsIPv6,
            SystemProxy = await proxyManager.CaptureSnapshotAsync()
        };

        // Collect network interfaces
        try
        {
            var interfaces = NetworkInterface.GetAllNetworkInterfaces();
            foreach (var iface in interfaces)
            {
                if (iface.OperationalStatus == OperationalStatus.Up)
                {
                    var ipProps = iface.GetIPProperties();
                    var info = new NetworkInterfaceInfo
                    {
                        Name = iface.Name,
                        Description = iface.Description,
                        Status = iface.OperationalStatus.ToString(),
                        InterfaceType = iface.NetworkInterfaceType.ToString(),
                        UnicastAddresses = ipProps.UnicastAddresses.Select(a => a.Address.ToString()).ToList(),
                        Gateways = ipProps.GatewayAddresses.Select(g => g.Address.ToString()).ToList()
                    };

                    baseline.NetworkInterfaces.Add(info);

                    foreach (var dns in ipProps.DnsAddresses)
                    {
                        var dnsStr = dns.ToString();
                        if (!baseline.DnsServers.Contains(dnsStr))
                            baseline.DnsServers.Add(dnsStr);
                    }

                    if (string.IsNullOrEmpty(baseline.DefaultGateway) && info.Gateways.Count > 0)
                    {
                        baseline.DefaultGateway = info.Gateways[0];
                    }

                    if (iface.Description.Contains("Wintun", StringComparison.OrdinalIgnoreCase) ||
                        iface.Name.Contains("wintun", StringComparison.OrdinalIgnoreCase))
                    {
                        baseline.WintunAdapters.Add(iface.Name);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"[Baseline] Warning: Failed collecting network interfaces: {ex.Message}");
        }

        // Collect running cores
        try
        {
            var coreNames = new[] { "xray", "sing-box", "mihomo", "v2ray", "GXBRIEL.VPN.App" };
            var running = Process.GetProcesses()
                .Where(p => coreNames.Any(c => p.ProcessName.Contains(c, StringComparison.OrdinalIgnoreCase)))
                .Select(p => $"{p.ProcessName} (PID {p.Id})")
                .ToList();
            baseline.RunningGxCores = running;
        }
        catch
        {
            // Ignore
        }

        // Test Direct Connectivity
        try
        {
            log?.Invoke("[Baseline] Testing direct Internet connectivity...");
            using var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                ConnectTimeout = TimeSpan.FromSeconds(5)
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(6) };

            var sw = Stopwatch.StartNew();
            using var resp = await client.GetAsync("https://cp.cloudflare.com/generate_204");
            sw.Stop();

            if (resp.IsSuccessStatusCode)
            {
                baseline.DirectConnectivity = "PASS";
                baseline.DirectLatencyMs = (int)sw.ElapsedMilliseconds;
                log?.Invoke($"[Baseline] Direct connectivity PASS ({baseline.DirectLatencyMs} ms)");
            }
            else
            {
                baseline.DirectConnectivity = "FAIL";
                log?.Invoke($"[Baseline] Direct connectivity returned status {resp.StatusCode}");
            }

            // Attempt to get public IP
            try
            {
                var ipResp = await client.GetStringAsync("https://api.ipify.org");
                baseline.DirectExitIp = ipResp.Trim();
                log?.Invoke($"[Baseline] Direct Public IP: {baseline.DirectExitIp}");
            }
            catch
            {
                // Non-critical
            }
        }
        catch (Exception ex)
        {
            baseline.DirectConnectivity = "FAIL";
            log?.Invoke($"[Baseline] Direct connectivity check failed: {ex.Message}");
        }

        return baseline;
    }

    public static string CaptureRoutes()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "route",
                Arguments = "print -4",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc != null)
            {
                var output = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit(3000);
                return output;
            }
        }
        catch (Exception ex)
        {
            return $"Error capturing routes: {ex.Message}";
        }
        return "Unable to capture routes.";
    }

    public static string CaptureDnsConfig()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "ipconfig",
                Arguments = "/all",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc != null)
            {
                var output = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit(3000);
                return output;
            }
        }
        catch (Exception ex)
        {
            return $"Error capturing DNS config: {ex.Message}";
        }
        return "Unable to capture DNS config.";
    }

    private static bool CheckIsAdmin()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return false;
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
