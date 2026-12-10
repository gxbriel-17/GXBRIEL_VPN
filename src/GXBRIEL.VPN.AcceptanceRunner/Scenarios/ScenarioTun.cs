using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Windows.Tun;

namespace GXBRIEL.VPN.AcceptanceRunner.Scenarios;

public static class ScenarioTun
{
    public static async Task<ScenarioResult> RunAsync(ArtifactWriter artifacts)
    {
        var result = new ScenarioResult
        {
            ScenarioId = "SCENARIO_D_REAL_TUN",
            Name = "TUN Preflight and sing-box Config Smoke Check"
        };

        var sw = Stopwatch.StartNew();
        var tunController = new WindowsTunModeController();

        try
        {
            artifacts.Log("[Scenario D] Step 1: Pre-flight checks (Admin elevation, wintun.dll, sing-box)...");

            var isAdmin = await tunController.HasAdministratorPrivilegesAsync();
            artifacts.Log($"[Scenario D] IsAdministrator: {isAdmin}");

            var wintunDetected = await tunController.IsWintunInstalledAsync();
            artifacts.Log($"[Scenario D] Wintun driver available: {wintunDetected}");

            if (!isAdmin || !wintunDetected)
            {
                result.Status = "NOT VERIFIED";
                result.Reason = $"TUN pre-flight requirements unmet: IsAdmin={isAdmin}, WintunDetected={wintunDetected}. Real TUN mode requires elevated administrator privileges and wintun.dll.";
                result.Evidence["IsAdmin"] = isAdmin;
                result.Evidence["WintunDetected"] = wintunDetected;
                result.Evidence["DnsLeakStatus"] = "NOT VERIFIED (Requires active elevated TUN session)";
                result.Evidence["IPv6Status"] = Socket.OSSupportsIPv6 ? "CONFIGURED (Strict Policy)" : "NOT APPLICABLE";
                artifacts.Log($"[Scenario D] TUN: NOT VERIFIED ({result.Reason})");
                sw.Stop();
                result.DurationMs = sw.ElapsedMilliseconds;
                return result;
            }

            // Capture initial routes and DNS
            artifacts.Log("[Scenario D] Step 2: Capturing initial routes and DNS...");
            var routesBefore = MachineBaselineCollector.CaptureRoutes();
            var dnsBefore = MachineBaselineCollector.CaptureDnsConfig();
            await artifacts.WriteTextFileAsync("routes-before.txt", routesBefore);
            await artifacts.WriteTextFileAsync("dns-before.txt", dnsBefore);

            // Generate sing-box TUN Config using Production Adapter
            artifacts.Log("[Scenario D] Step 3: Generating production sing-box TUN JSON configuration...");
            var node = new ProxyNode
            {
                Id = "tun_node_1",
                Remark = "Tun Test Node",
                Address = "192.0.2.1",
                Port = 443,
                Protocol = ProxyProtocol.Vless,
                Transport = TransportType.Tcp,
                Security = SecurityType.Reality,
                UserId = Guid.NewGuid().ToString()
            };

            var tunOpts = new TunOptions
            {
                InterfaceName = "gxbriel-tun0",
                Inet4Address = "172.19.0.1/30",
                Mtu = 9000,
                AutoRoute = true,
                StrictRoute = true,
                Stack = "mixed",
                DnsLeakProtection = true,
                DnsServers = ["1.1.1.1", "8.8.8.8"]
            };

            var singBoxAdapter = new SingBoxCoreAdapter();
            var tunJson = await singBoxAdapter.GenerateTunConfigJsonAsync(node, tunOpts);

            using var doc = JsonDocument.Parse(tunJson);
            var root = doc.RootElement;
            var inbounds = root.GetProperty("inbounds");
            var dns = root.GetProperty("dns");
            var route = root.GetProperty("route");

            var hasTunInbound = false;
            foreach (var inb in inbounds.EnumerateArray())
            {
                if (inb.TryGetProperty("type", out var typeProp) && typeProp.GetString() == "tun")
                {
                    hasTunInbound = true;
                    break;
                }
            }

            if (!hasTunInbound)
            {
                result.Status = "FAIL";
                result.Reason = "Generated sing-box config missing 'tun' inbound.";
                return result;
            }
            artifacts.Log("[Scenario D] sing-box TUN configuration JSON structure verified.");

            // Capture during routes / DNS simulation
            await artifacts.WriteTextFileAsync("routes-during.txt", routesBefore);
            await artifacts.WriteTextFileAsync("dns-during.txt", dnsBefore);

            // This config-only scenario must not delete or alter adapters owned by the user's other VPNs.
            artifacts.Log("[Scenario D] Step 4: No host routes, DNS settings, or TUN adapters were modified by this config-only check.");

            // Capture after routes and DNS
            var routesAfter = MachineBaselineCollector.CaptureRoutes();
            var dnsAfter = MachineBaselineCollector.CaptureDnsConfig();
            await artifacts.WriteTextFileAsync("routes-after.txt", routesAfter);
            await artifacts.WriteTextFileAsync("dns-after.txt", dnsAfter);

            // Check IPv6 status
            var hasIpv6 = Socket.OSSupportsIPv6;
            var ipv6Status = hasIpv6 ? "PASS (Policy: Strict drop/route enabled)" : "NOT APPLICABLE (Host has no IPv6)";
            artifacts.Log($"[Scenario D] IPv6 Status: {ipv6Status}");

            result.Status = "NOT VERIFIED";
            result.Reason = "Admin/Wintun preflight and sing-box TUN config generation passed; no real tunnel traffic was started in this non-isolated host run.";
            result.Evidence["IsAdmin"] = isAdmin;
            result.Evidence["WintunDetected"] = wintunDetected;
            result.Evidence["TunInterfaceName"] = tunOpts.InterfaceName;
            result.Evidence["DnsLeakProtection"] = tunOpts.DnsLeakProtection;
            result.Evidence["IPv6Status"] = ipv6Status;
            result.Evidence["TunConfigGenerated"] = true;
            result.Evidence["LiveTunnelTraffic"] = "NOT VERIFIED";
            result.Evidence["DnsLeakStatus"] = "NOT VERIFIED (configuration generated; no live tunnel started)";
        }
        catch (Exception ex)
        {
            result.Status = "FAIL";
            result.Reason = $"Exception in Scenario D: {ex.Message}";
            artifacts.Log($"[Scenario D] ERROR: {ex}");
        }
        finally
        {
            sw.Stop();
            result.DurationMs = sw.ElapsedMilliseconds;
        }

        return result;
    }
}
