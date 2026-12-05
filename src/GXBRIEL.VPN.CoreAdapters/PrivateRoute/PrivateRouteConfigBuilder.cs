using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using GXBRIEL.VPN.Application.PrivateRoute;
using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.CoreAdapters.PrivateRoute;

public sealed class PrivateRouteConfigBuilder : IPrivateRouteConfigBuilder
{
    private readonly IPrivateRouteCompatibilityEvaluator _compatibilityEvaluator;
    private readonly string? _singBoxBinaryPath;

    public PrivateRouteConfigBuilder(
        IPrivateRouteCompatibilityEvaluator? compatibilityEvaluator = null,
        string? singBoxBinaryPath = null)
    {
        _compatibilityEvaluator = compatibilityEvaluator ?? new PrivateRouteCompatibilityEvaluator();
        _singBoxBinaryPath = singBoxBinaryPath;
    }

    public Task<string> BuildConfigJsonAsync(
        ProxyNode entryNode,
        int socksPort,
        string torExePath,
        string torDataDir,
        bool allowLan = true,
        string? geoIpPath = null,
        string? geoIpv6Path = null,
        CancellationToken ct = default)
    {
        var json = BuildConfigJson(entryNode, socksPort, torExePath, torDataDir, allowLan, geoIpPath, geoIpv6Path);
        return Task.FromResult(json);
    }

    public string BuildConfigJson(
        ProxyNode entryNode,
        int socksPort,
        string torExePath,
        string torDataDir,
        bool allowLan = true,
        string? geoIpPath = null,
        string? geoIpv6Path = null,
        bool isTun = false,
        TunOptions? tunOptions = null)
    {
        ArgumentNullException.ThrowIfNull(entryNode);

        var compatibility = _compatibilityEvaluator.Evaluate(entryNode);
        if (!compatibility.IsCompatible)
        {
            throw new InvalidOperationException(compatibility.IncompatibilityReason ?? "Selected node is not compatible with Private Route.");
        }

        if (socksPort <= 0 || socksPort > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(socksPort), "Listen port must be in valid TCP port range (1-65535).");
        }

        if (string.IsNullOrWhiteSpace(torExePath))
        {
            throw new ArgumentException("Tor executable path cannot be null or empty.", nameof(torExePath));
        }

        if (string.IsNullOrWhiteSpace(torDataDir))
        {
            throw new ArgumentException("Tor data directory cannot be null or empty.", nameof(torDataDir));
        }

        // 1. Build vpn-entry outbound
        var vpnEntry = SingBoxOutboundBuilder.Build(entryNode, "vpn-entry");

        // 2. Build torrc dictionary
        var torrc = new JsonObject
        {
            ["ClientOnly"] = "1"
        };

        if (!string.IsNullOrWhiteSpace(geoIpPath) && File.Exists(geoIpPath))
        {
            torrc["GeoIPFile"] = geoIpPath.Replace('\\', '/');
        }

        if (!string.IsNullOrWhiteSpace(geoIpv6Path) && File.Exists(geoIpv6Path))
        {
            torrc["GeoIPv6File"] = geoIpv6Path.Replace('\\', '/');
        }

        // 3. Build private-route Tor outbound with detour to vpn-entry
        var privateRoute = new JsonObject
        {
            ["type"] = "tor",
            ["tag"] = "private-route",
            ["executable_path"] = Path.GetFullPath(torExePath),
            ["data_directory"] = Path.GetFullPath(torDataDir),
            ["torrc"] = torrc,
            ["detour"] = "vpn-entry"
        };

        // 4. Inbounds
        var inbounds = new JsonArray();

        if (isTun && tunOptions != null)
        {
            var tunAddresses = new JsonArray { tunOptions.Inet4Address };
            if (!string.IsNullOrWhiteSpace(tunOptions.Inet6Address))
            {
                tunAddresses.Add(tunOptions.Inet6Address);
            }

            var tunInbound = new JsonObject
            {
                ["type"] = "tun",
                ["tag"] = "tun-in",
                ["interface_name"] = tunOptions.InterfaceName,
                ["address"] = tunAddresses,
                ["auto_route"] = tunOptions.AutoRoute,
                ["strict_route"] = tunOptions.StrictRoute,
                ["stack"] = tunOptions.Stack,
                ["mtu"] = tunOptions.Mtu
            };
            if (allowLan)
            {
                tunInbound["route_exclude_address"] = new JsonArray
                {
                    "10.0.0.0/8",
                    "172.16.0.0/12",
                    "192.168.0.0/16",
                    "169.254.0.0/16",
                    "fc00::/7",
                    "fe80::/10"
                };
            }
            inbounds.Add(tunInbound);
        }

        // Always provide mixed inbound (SOCKS5 + HTTP)
        inbounds.Add(new JsonObject
        {
            ["type"] = "mixed",
            ["tag"] = "mixed-in",
            ["listen"] = "127.0.0.1",
            ["listen_port"] = socksPort
        });

        // 5. DNS Subsystem (Strict Leak Protection)
        // User traffic DNS queries detour strictly through private-route.
        // Entry node DNS bootstrap must happen before enabling Private Route;
        // the active config itself must not contain a direct outbound.
        var dnsServers = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "tcp",
                ["tag"] = "private-dns",
                ["server"] = "1.1.1.1",
                ["server_port"] = 53,
                ["detour"] = "private-route"
            }
        };

        var dnsRules = new JsonArray();

        var dnsConfig = new JsonObject
        {
            ["servers"] = dnsServers,
            ["rules"] = dnsRules,
            ["final"] = "private-dns",
            ["strategy"] = "prefer_ipv4"
        };

        // 6. Routing rules (Strict Fail-Closed, TCP-only, UDP Blocked)
        var rules = new JsonArray
        {
            // Sniff domain names and override destination (modern sing-box 1.11+)
            new JsonObject
            {
                ["action"] = "sniff"
            },
            new JsonObject
            {
                ["action"] = "resolve"
            },
            // Intercept and route DNS protocol through dns-out
            new JsonObject
            {
                ["protocol"] = "dns",
                ["action"] = "hijack-dns"
            },
            // Block QUIC (UDP 443) so browsers fallback to TCP HTTPS
            new JsonObject
            {
                ["network"] = "udp",
                ["port"] = new JsonArray { 443 },
                ["action"] = "reject",
                ["method"] = "drop"
            },
            // Block all UDP for private traffic (Tor is TCP-only)
            new JsonObject
            {
                ["network"] = "udp",
                ["action"] = "reject",
                ["method"] = "drop"
            },
            // Fail-closed for raw IPv6 traffic to prevent dual-stack IPv6 bypass leaks past Tor
            new JsonObject
            {
                ["ip_version"] = 6,
                ["action"] = "reject",
                ["method"] = "drop"
            }
        };

        if (!allowLan)
        {
            // Strict fail-closed: Private RFC1918 IPs cannot route over Tor when LAN access is disabled
            rules.Add(new JsonObject
            {
                ["ip_is_private"] = true,
                ["action"] = "reject",
                ["method"] = "drop"
            });
        }

        // 7. Full sing-box configuration
        var config = new JsonObject
        {
            ["log"] = new JsonObject
            {
                ["level"] = "info",
                ["disabled"] = false
            },
            ["dns"] = dnsConfig,
            ["inbounds"] = inbounds,
            ["outbounds"] = new JsonArray
            {
                vpnEntry,
                privateRoute,
            },
            ["route"] = new JsonObject
            {
                ["rules"] = rules,
                ["final"] = "private-route",
                ["auto_detect_interface"] = true
            },
            ["experimental"] = new JsonObject
            {
                ["clash_api"] = new JsonObject
                {
                    ["external_controller"] = "127.0.0.1:9090"
                }
            }
        };

        return config.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public async Task<(bool IsValid, string Output)> ValidateConfigAsync(
        string configPath,
        CancellationToken ct = default)
    {
        if (!File.Exists(configPath))
            return (false, $"Config file not found: {configPath}");

        var singBoxExe = LocateSingBox();
        if (string.IsNullOrEmpty(singBoxExe) || !File.Exists(singBoxExe))
            return (false, "sing-box executable not found for validation.");

        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = singBoxExe,
                    Arguments = $"check -c \"{configPath}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            proc.Start();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
                var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
                await proc.WaitForExitAsync(timeoutCts.Token);

                var stdout = await stdoutTask;
                var stderr = await stderrTask;
                var output = string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;

                return (proc.ExitCode == 0, output.Trim());
            }
            finally
            {
                try
                {
                    if (!proc.HasExited)
                        proc.Kill(entireProcessTree: true);
                }
                catch { }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (false, "sing-box config validation timed out.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private string? LocateSingBox()
    {
        if (!string.IsNullOrWhiteSpace(_singBoxBinaryPath) && File.Exists(_singBoxBinaryPath))
            return _singBoxBinaryPath;

        var baseDir = AppContext.BaseDirectory;
        var candidates = new List<string>();
        AddSingBoxCandidates(candidates, baseDir);

        var currentDir = new DirectoryInfo(baseDir);
        for (int i = 0; i < 5 && currentDir != null; i++)
        {
            AddSingBoxCandidates(candidates, currentDir.FullName);
            currentDir = currentDir.Parent;
        }

        var localAppData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        AddSingBoxCandidates(candidates, Path.Combine(localAppData, "GXBRIEL_VPN"));

        return candidates.FirstOrDefault(File.Exists);
    }

    private static void AddSingBoxCandidates(List<string> candidates, string rootDir)
    {
        var versionsDir = Path.Combine(rootDir, "runtime", "cores", "sing-box", "versions");
        if (Directory.Exists(versionsDir))
        {
            try
            {
                foreach (var versionDir in Directory.GetDirectories(versionsDir).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    candidates.Add(Path.Combine(versionDir, "sing-box.exe"));
                }
            }
            catch { }
        }

        candidates.Add(Path.Combine(rootDir, "runtime", "cores", "sing-box", "versions", "1.13.19", "sing-box.exe"));
        candidates.Add(Path.Combine(rootDir, "runtime", "cores", "sing-box", "sing-box.exe"));
    }
}
