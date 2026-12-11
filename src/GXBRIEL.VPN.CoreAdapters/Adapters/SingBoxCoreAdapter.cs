using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.CoreAdapters.Adapters;

public sealed class SingBoxCoreAdapter : ICoreAdapter
{
    private readonly CoreDefinition _definition;

    public string CoreId => _definition.Id;
    public string DisplayName => _definition.DisplayName;
    public CoreCapabilities Capabilities => _definition.Capabilities;
    public CoreDefinition Definition => _definition;

    public SingBoxCoreAdapter(CoreDefinition? definition = null)
    {
        _definition = definition ?? new CoreDefinition
        {
            Id = "sing-box",
            DisplayName = "sing-box",
            Category = CoreCategory.Universal,
            RepositoryOwner = "SagerNet",
            RepositoryName = "sing-box",
            ExecutableNames = ["sing-box.exe", "sing-box-client.exe", "sing-box"],
            Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.Tun | CoreCapabilities.Routing |
                           CoreCapabilities.DnsServer | CoreCapabilities.ProcessRouting | CoreCapabilities.TrafficStatsApi |
                           CoreCapabilities.NativeUrlTest | CoreCapabilities.GeoIpRouting | CoreCapabilities.GeoSiteRouting |
                           CoreCapabilities.RuleSetSrs | CoreCapabilities.UdpFullCone | CoreCapabilities.IPv6 |
                           CoreCapabilities.VlessReality | CoreCapabilities.Hysteria2 | CoreCapabilities.Tuic |
                           CoreCapabilities.Wireguard | CoreCapabilities.ClashApi | CoreCapabilities.Multiprotocol |
                           CoreCapabilities.InsecureTls,
            SupportedProtocols = [ProxyProtocol.Vless, ProxyProtocol.Vmess, ProxyProtocol.Trojan, ProxyProtocol.Shadowsocks, ProxyProtocol.Hysteria, ProxyProtocol.Hysteria2, ProxyProtocol.Tuic, ProxyProtocol.Wireguard, ProxyProtocol.Socks, ProxyProtocol.Http, ProxyProtocol.Naive],
            SupportedTransports = [TransportType.Tcp, TransportType.Ws, TransportType.Grpc, TransportType.HttpUpgrade, TransportType.Quic, TransportType.Xhttp, TransportType.Kcp],
            SupportedSecurities = [SecurityType.None, SecurityType.Tls, SecurityType.Reality],
            ConfigFormat = ConfigFormat.Json,
            VersionCommand = "version",
            LaunchArgumentsTemplate = "run -c {0} --disable-color",
            TestConfigArgumentsTemplate = "check -c {0}",
            IsPrimary = true
        };
    }

    public bool Supports(ProxyProtocol protocol, TransportType transport, SecurityType security)
    {
        if (!_definition.Supports(protocol, transport, security))
            return false;

        return protocol switch
        {
            ProxyProtocol.Hysteria or ProxyProtocol.Hysteria2 or ProxyProtocol.Tuic => transport is TransportType.Quic && security is SecurityType.Tls,
            ProxyProtocol.Naive => transport is TransportType.Tcp or TransportType.Quic && security is SecurityType.Tls,
            ProxyProtocol.Socks or ProxyProtocol.Http or ProxyProtocol.Wireguard => transport is TransportType.Tcp,
            ProxyProtocol.Vless or ProxyProtocol.Vmess or ProxyProtocol.Trojan =>
                transport is TransportType.Tcp or TransportType.Ws or TransportType.Grpc or TransportType.HttpUpgrade,
            ProxyProtocol.Shadowsocks => transport is TransportType.Tcp,
            _ => false
        };
    }

    public bool Supports(ProxyNode node) =>
        Supports(node.Protocol, node.Transport, node.Security);

    public async Task<string> GetVersionAsync(string binaryPath, CancellationToken ct = default)
    {
        if (!File.Exists(binaryPath))
            return "Not Installed";

        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = binaryPath,
                    Arguments = _definition.VersionCommand,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            proc.Start();
            var output = await proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            var firstLine = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            return firstLine?.Trim() ?? "sing-box";
        }
        catch (Exception ex)
        {
            return $"Error: {ex.Message}";
        }
    }

    public async Task<(bool IsValid, string Output)> ValidateConfigAsync(string binaryPath, string configPath, CancellationToken ct = default)
    {
        if (!File.Exists(binaryPath) || !File.Exists(configPath))
            return (false, "Binary or config file not found.");

        try
        {
            var args = string.Format(_definition.TestConfigArgumentsTemplate ?? "check -c {0}", $"\"{configPath}\"");
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = binaryPath,
                    Arguments = args,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            proc.Start();
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            try
            {
                await proc.WaitForExitAsync(ct);
                var stdout = await stdoutTask;
                var stderr = await stderrTask;
                var output = string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
                return (proc.ExitCode == 0, output.Trim());
            }
            finally
            {
                if (!proc.HasExited) { proc.Kill(entireProcessTree: true); await proc.WaitForExitAsync(CancellationToken.None); }
                await Task.WhenAll(stdoutTask, stderrTask);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public Task<string> GenerateClientConfigJsonAsync(ProxyNode node, int localSocksPort, int localHttpPort, CancellationToken ct = default)
        => GenerateClientConfigJsonAsync(node, localSocksPort, localHttpPort, null, ct);

    public Task<string> GenerateClientConfigJsonAsync(ProxyNode node, int localSocksPort, int localHttpPort, RoutingProfile? profile, CancellationToken ct = default)
    {
        JsonObject? routeNode = null;
        if (profile != null)
        {
            var compiled = GXBRIEL.VPN.CoreAdapters.Routing.SingBoxRoutingCompiler.Compile(profile, ConnectionMode.SystemProxy);
            routeNode = JsonNode.Parse(compiled.ConfigJson)!.AsObject();
        }

        var config = new JsonObject
        {
            ["log"] = new JsonObject
            {
                ["level"] = "warn"
            },
            ["inbounds"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "mixed",
                    ["tag"] = "socks-in",
                    ["listen"] = "127.0.0.1",
                    ["listen_port"] = localSocksPort
                },
                new JsonObject
                {
                    ["type"] = "http",
                    ["tag"] = "http-in",
                    ["listen"] = "127.0.0.1",
                    ["listen_port"] = localHttpPort
                }
            },
            ["outbounds"] = new JsonArray
            {
                BuildSingBoxOutbound(node),
                new JsonObject
                {
                    ["type"] = "direct",
                    ["tag"] = "direct"
                },
                new JsonObject
                {
                    ["type"] = "block",
                    ["tag"] = "block"
                }
            }
        };

        if (routeNode != null)
        {
            config["route"] = routeNode;
            if (routeNode["rules"] is not JsonArray rulesArr)
            {
                rulesArr = new JsonArray();
                routeNode["rules"] = rulesArr;
            }
            rulesArr.Insert(0, new JsonObject { ["action"] = "sniff" });
            rulesArr.Insert(1, new JsonObject { ["action"] = "resolve" });

            config["dns"] ??= BuildSingBoxDnsConfig(profile);
            routeNode["default_domain_resolver"] ??= "local-dns";
        }
        else
        {
            config["dns"] = new JsonObject
            {
                ["servers"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["tag"] = "dns-direct",
                        ["type"] = "local"
                    }
                }
            };
            config["route"] = new JsonObject
            {
                ["default_domain_resolver"] = "dns-direct",
                ["rules"] = new JsonArray
                {
                    new JsonObject { ["action"] = "sniff" },
                    new JsonObject { ["action"] = "resolve" }
                }
            };
        }

        if (profile != null || localHttpPort <= 0)
        {
            var clashPort = localHttpPort > 0 ? localHttpPort + 3 : 9090;
            config["experimental"] = new JsonObject
            {
                ["clash_api"] = new JsonObject
                {
                    ["external_controller"] = $"127.0.0.1:{clashPort}"
                }
            };
        }

        var json = config.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        return Task.FromResult(json);
    }

    public Task<string> GenerateTunConfigJsonAsync(ProxyNode node, TunOptions tunOptions, CancellationToken ct = default)
        => GenerateTunConfigJsonAsync(node, tunOptions, null, 0, 0, 0, ct);

    public Task<string> GenerateTunConfigJsonAsync(ProxyNode node, TunOptions tunOptions, RoutingProfile? profile, CancellationToken ct = default)
        => GenerateTunConfigJsonAsync(node, tunOptions, profile, 0, 0, 0, ct);

    public Task<string> GenerateTunConfigJsonAsync(
        ProxyNode node,
        TunOptions tunOptions,
        RoutingProfile? profile,
        int localSocksPort,
        int localHttpPort,
        int clashApiPort = 0,
        CancellationToken ct = default)
    {
        var route = profile != null
            ? JsonNode.Parse(GXBRIEL.VPN.CoreAdapters.Routing.SingBoxRoutingCompiler.Compile(profile, ConnectionMode.Tun).ConfigJson)!.AsObject()
            : new JsonObject { ["auto_detect_interface"] = true, ["final"] = "proxy",
                ["rules"] = new JsonArray { new JsonObject { ["ip_is_private"] = true, ["outbound"] = "direct" } } };

        var rulesArr = route["rules"]!.AsArray();
        rulesArr.Insert(0, new JsonObject { ["protocol"] = "dns", ["action"] = "hijack-dns" });
        rulesArr.Insert(1, new JsonObject { ["action"] = "sniff" });

        // Prevent IPv6 leaks when tunnel only provides IPv4 connectivity
        if (string.IsNullOrWhiteSpace(tunOptions.Inet6Address))
        {
            rulesArr.Insert(2, new JsonObject { ["ip_version"] = 6, ["outbound"] = "block" });
        }

        route["default_domain_resolver"] = "local-dns";
        var addresses = new JsonArray { tunOptions.Inet4Address };
        if (!string.IsNullOrEmpty(tunOptions.Inet6Address)) addresses.Add(tunOptions.Inet6Address);

        var inbounds = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "tun",
                ["tag"] = "tun-in",
                ["interface_name"] = tunOptions.InterfaceName,
                ["address"] = addresses,
                ["auto_route"] = tunOptions.AutoRoute,
                ["strict_route"] = tunOptions.StrictRoute,
                ["stack"] = tunOptions.Stack,
                ["mtu"] = tunOptions.Mtu
            }
        };

        if (localSocksPort > 0)
        {
            inbounds.Add(new JsonObject
            {
                ["type"] = "mixed",
                ["tag"] = "socks-in",
                ["listen"] = "127.0.0.1",
                ["listen_port"] = localSocksPort
            });
        }

        if (localHttpPort > 0)
        {
            inbounds.Add(new JsonObject
            {
                ["type"] = "http",
                ["tag"] = "http-in",
                ["listen"] = "127.0.0.1",
                ["listen_port"] = localHttpPort
            });
        }

        var effectiveClashPort = clashApiPort > 0 ? clashApiPort : (localHttpPort > 0 ? localHttpPort + 3 : 9090);
        var config = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = "warn" },
            ["dns"] = BuildSingBoxDnsConfig(profile),
            ["inbounds"] = inbounds,
            ["outbounds"] = new JsonArray
            {
                BuildSingBoxOutbound(node),
                new JsonObject { ["type"] = "direct", ["tag"] = "direct" },
                new JsonObject { ["type"] = "block", ["tag"] = "block" }
            },
            ["route"] = route,
            ["experimental"] = new JsonObject { ["clash_api"] = new JsonObject { ["external_controller"] = $"127.0.0.1:{effectiveClashPort}" } }
        };
        return Task.FromResult(config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static JsonObject BuildSingBoxDnsConfig(RoutingProfile? profile)
    {
        var rawDirect = profile?.DnsSettings?.DirectDnsServer?.Trim();
        var rawProxy = profile?.DnsSettings?.ProxyDnsServer?.Trim();
        var firstDirectToken = rawDirect?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();

        JsonObject localDns;
        if (string.IsNullOrWhiteSpace(firstDirectToken) || firstDirectToken.Equals("local", StringComparison.OrdinalIgnoreCase))
        {
            localDns = new JsonObject { ["tag"] = "local-dns", ["type"] = "udp", ["server"] = "77.88.8.8" };
        }
        else if (System.Net.IPAddress.TryParse(firstDirectToken, out _))
        {
            localDns = new JsonObject { ["tag"] = "local-dns", ["type"] = "udp", ["server"] = firstDirectToken };
        }
        else
        {
            localDns = new JsonObject { ["tag"] = "local-dns", ["type"] = "local" };
        }

        JsonObject remoteDns;
        if (!string.IsNullOrWhiteSpace(rawProxy) && Uri.TryCreate(rawProxy, UriKind.Absolute, out var dohUri) &&
            dohUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            var serverHost = dohUri.Host;
            var path = string.IsNullOrEmpty(dohUri.AbsolutePath) ? "/dns-query" : dohUri.AbsolutePath;
            remoteDns = new JsonObject
            {
                ["tag"] = "remote-dns",
                ["type"] = "https",
                ["server"] = serverHost,
                ["path"] = path,
                ["detour"] = "proxy"
            };
            if (!System.Net.IPAddress.TryParse(serverHost, out _))
            {
                remoteDns["domain_resolver"] = "local-dns";
            }
        }
        else if (!string.IsNullOrWhiteSpace(rawProxy) && System.Net.IPAddress.TryParse(rawProxy, out _))
        {
            remoteDns = new JsonObject { ["tag"] = "remote-dns", ["type"] = "udp", ["server"] = rawProxy, ["detour"] = "proxy" };
        }
        else
        {
            remoteDns = new JsonObject
            {
                ["tag"] = "remote-dns",
                ["type"] = "https",
                ["server"] = "1.1.1.1",
                ["path"] = "/dns-query",
                ["detour"] = "proxy"
            };
        }

        var dnsConfig = new JsonObject
        {
            ["servers"] = new JsonArray { remoteDns, localDns },
            ["final"] = "remote-dns",
            ["strategy"] = "prefer_ipv4"
        };

        if (profile == null || profile.PresetType != RoutingPresetType.FullVpn)
        {
            var directSuffixSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".ru", ".su", ".xn--p1ai" };
            var directExactSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (profile != null)
            {
                var serviceOverrides = profile.ServiceOverrides
                    .Where(o => o.IsEnabled && !string.IsNullOrWhiteSpace(o.ServiceGroupId))
                    .GroupBy(o => o.ServiceGroupId, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Last().Target, StringComparer.OrdinalIgnoreCase);

                foreach (var rule in profile.Rules.Where(r => r.IsEnabled))
                {
                    var effectiveTarget = (!rule.IsUserCustom && !string.IsNullOrWhiteSpace(rule.ServiceGroupId) &&
                        serviceOverrides.TryGetValue(rule.ServiceGroupId, out var ovr)) ? ovr : rule.Target;
                    if (effectiveTarget != RoutingTarget.Direct) continue;

                    if (rule.MatchType == RoutingMatchType.DomainSuffix && !string.IsNullOrWhiteSpace(rule.MatchValue))
                    {
                        var val = rule.MatchValue.Trim().TrimStart('.');
                        if (!string.IsNullOrEmpty(val)) directSuffixSet.Add(val);
                    }
                    else if (rule.MatchType == RoutingMatchType.DomainExact && !string.IsNullOrWhiteSpace(rule.MatchValue))
                    {
                        var val = rule.MatchValue.Trim();
                        if (!string.IsNullOrEmpty(val)) directExactSet.Add(val);
                    }
                }
            }

            var directRule = new JsonObject
            {
                ["domain_suffix"] = new JsonArray(directSuffixSet.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()),
                ["server"] = "local-dns"
            };
            if (directExactSet.Count > 0)
            {
                directRule["domain"] = new JsonArray(directExactSet.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray());
            }

            dnsConfig["rules"] = new JsonArray { directRule };
        }

        return dnsConfig;
    }

    public Task<string> GenerateBatchClientConfigJsonAsync(IReadOnlyList<(ProxyNode Node, int Port)> nodePorts, CancellationToken ct = default)
    {
        var inbounds = new JsonArray();
        var outbounds = new JsonArray();
        var rules = new JsonArray();

        foreach (var (node, port) in nodePorts)
        {
            var inTag = $"mixed{port}";
            var outTag = $"proxy{port}";

            inbounds.Add(new JsonObject
            {
                ["type"] = "mixed",
                ["tag"] = inTag,
                ["listen"] = "127.0.0.1",
                ["listen_port"] = port
            });

            var proxyOutbound = BuildSingBoxOutbound(node, outTag);
            outbounds.Add(proxyOutbound);

            rules.Add(new JsonObject
            {
                ["inbound"] = new JsonArray { inTag },
                ["outbound"] = outTag
            });
        }

        outbounds.Add(new JsonObject
        {
            ["type"] = "direct",
            ["tag"] = "direct"
        });

        var config = new JsonObject
        {
            ["log"] = new JsonObject
            {
                ["level"] = "warn",
                ["disabled"] = false
            },
            ["inbounds"] = inbounds,
            ["outbounds"] = outbounds,
            ["route"] = new JsonObject
            {
                ["rules"] = rules
            }
        };

        var json = config.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        return Task.FromResult(json);
    }

    private static JsonObject BuildSingBoxOutbound(ProxyNode node, string tag = "proxy")
        => SingBoxOutboundBuilder.Build(node, tag);
}
