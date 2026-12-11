using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.CoreAdapters.Adapters;

public sealed class XrayCoreAdapter : ICoreAdapter
{
    private readonly CoreDefinition _definition;

    public string CoreId => _definition.Id;
    public string DisplayName => _definition.DisplayName;
    public CoreCapabilities Capabilities => _definition.Capabilities;
    public CoreDefinition Definition => _definition;

    public XrayCoreAdapter(CoreDefinition? definition = null)
    {
        _definition = definition ?? new CoreDefinition
        {
            Id = "xray",
            DisplayName = "Xray-core",
            Category = CoreCategory.Universal,
            RepositoryOwner = "XTLS",
            RepositoryName = "Xray-core",
            ExecutableNames = ["xray.exe", "xray"],
            Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.Routing |
                           CoreCapabilities.DnsServer | CoreCapabilities.TrafficStatsApi |
                           CoreCapabilities.GeoIpRouting | CoreCapabilities.GeoSiteRouting | CoreCapabilities.UdpFullCone |
                           CoreCapabilities.IPv6 | CoreCapabilities.VlessReality | CoreCapabilities.Observatory |
                           CoreCapabilities.Multiprotocol,
            SupportedProtocols = [ProxyProtocol.Vless, ProxyProtocol.Vmess, ProxyProtocol.Trojan, ProxyProtocol.Shadowsocks, ProxyProtocol.Socks, ProxyProtocol.Http, ProxyProtocol.Wireguard],
            SupportedTransports = [TransportType.Tcp, TransportType.Kcp, TransportType.Ws, TransportType.Grpc, TransportType.HttpUpgrade, TransportType.Xhttp],
            SupportedSecurities = [SecurityType.None, SecurityType.Tls, SecurityType.Reality],
            ConfigFormat = ConfigFormat.Json,
            VersionCommand = "version",
            LaunchArgumentsTemplate = "run -c {0}",
            TestConfigArgumentsTemplate = "run -test -c {0}",
            IsPrimary = true
        };
    }

    public bool Supports(ProxyProtocol protocol, TransportType transport, SecurityType security)
    {
        // Xray 26.11 removed its legacy QUIC stream transport. VLESS without TLS is
        // also rejected for public endpoints; sing-box remains the compatible adapter.
        // This adapter also supplies shared JSON generation for V2Fly, whose v4 core
        // still supports plain VLESS and legacy KCP. Keep Xray-only restrictions scoped
        // to the Xray definition instead of silently applying them to every derived core.
        if (string.Equals(_definition.Id, "xray", StringComparison.OrdinalIgnoreCase) &&
            (transport == TransportType.Quic || protocol == ProxyProtocol.Vless && security == SecurityType.None))
            return false;

        return _definition.Supports(protocol, transport, security);
    }

    public bool Supports(ProxyNode node) =>
        Supports(node.Protocol, node.Transport, node.Security) &&
        (!node.Insecure || string.Equals(_definition.Id, "v2fly", StringComparison.OrdinalIgnoreCase));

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
            return firstLine?.Trim() ?? "Xray-core";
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
            var args = string.Format(_definition.TestConfigArgumentsTemplate ?? "run -test -c {0}", $"\"{configPath}\"");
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

            var assetDir = Path.GetDirectoryName(binaryPath);
            if (!string.IsNullOrEmpty(assetDir))
            {
                proc.StartInfo.Environment["XRAY_LOCATION_ASSET"] = assetDir;
            }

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
        if (!Supports(node))
            throw new NotSupportedException($"Xray does not support {node.Protocol}/{node.Transport}/{node.Security} with the installed Xray configuration format.");

        JsonObject routingNode;
        if (profile != null)
        {
            var compiled = GXBRIEL.VPN.CoreAdapters.Routing.XrayRoutingCompiler.Compile(profile, ConnectionMode.SystemProxy);
            routingNode = JsonNode.Parse(compiled.ConfigJson)!.AsObject();
        }
        else
        {
            routingNode = new JsonObject
            {
                ["domainStrategy"] = "AsIs",
                ["rules"] = new JsonArray()
            };
        }

        var inbounds = new JsonArray
        {
            new JsonObject
            {
                ["tag"] = "socks-in",
                ["port"] = localSocksPort,
                ["listen"] = "127.0.0.1",
                ["protocol"] = "socks",
                ["settings"] = new JsonObject
                {
                    ["auth"] = "noauth",
                    ["udp"] = true
                },
                ["sniffing"] = new JsonObject
                {
                    ["enabled"] = true,
                    ["destOverride"] = new JsonArray { "http", "tls", "quic" },
                    ["routeOnly"] = false
                }
            },
            new JsonObject
            {
                ["tag"] = "http-in",
                ["port"] = localHttpPort,
                ["listen"] = "127.0.0.1",
                ["protocol"] = "http",
                ["settings"] = new JsonObject
                {
                    ["allowTransparent"] = false
                },
                ["sniffing"] = new JsonObject
                {
                    ["enabled"] = true,
                    ["destOverride"] = new JsonArray { "http", "tls", "quic" },
                    ["routeOnly"] = false
                }
            }
        };

        if (profile != null && localHttpPort > 0)
        {
            var apiPort = localHttpPort + 2;
            inbounds.Add(new JsonObject
            {
                ["tag"] = "api",
                ["port"] = apiPort,
                ["listen"] = "127.0.0.1",
                ["protocol"] = "dokodemo-door",
                ["settings"] = new JsonObject
                {
                    ["address"] = "127.0.0.1"
                }
            });
        }

        var outbounds = new JsonArray
        {
            BuildProxyOutbound(node, allowLegacyInsecure: string.Equals(_definition.Id, "v2fly", StringComparison.OrdinalIgnoreCase)),
            new JsonObject
            {
                ["tag"] = "direct",
                ["protocol"] = "freedom",
                ["settings"] = new JsonObject()
            },
            new JsonObject
            {
                ["tag"] = "block",
                ["protocol"] = "blackhole",
                ["settings"] = new JsonObject()
            }
        };

        if (profile != null && localHttpPort > 0)
        {
            outbounds.Add(new JsonObject
            {
                ["tag"] = "api",
                ["protocol"] = "freedom",
                ["settings"] = new JsonObject()
            });
        }

        var config = new JsonObject
        {
            ["log"] = new JsonObject
            {
                ["loglevel"] = profile != null ? "warning" : "info"
            },
            ["inbounds"] = inbounds,
            ["outbounds"] = outbounds,
            ["routing"] = routingNode
        };

        if (profile != null && localHttpPort > 0)
        {
            config["stats"] = new JsonObject();
            config["api"] = new JsonObject
            {
                ["tag"] = "api",
                ["services"] = new JsonArray { "StatsService" }
            };
            config["policy"] = new JsonObject
            {
                ["system"] = new JsonObject
                {
                    ["statsInboundUplink"] = true,
                    ["statsInboundDownlink"] = true
                }
            };

            if (routingNode["rules"] == null)
            {
                routingNode["rules"] = new JsonArray();
            }
            var rulesArray = routingNode["rules"]?.AsArray();
            if (rulesArray != null)
            {
                rulesArray.Insert(0, new JsonObject
                {
                    ["inboundTag"] = new JsonArray { "api" },
                    ["outboundTag"] = "api",
                    ["type"] = "field"
                });
            }
        }

        if (profile?.DnsSettings != null)
        {
            var rawDirect = string.IsNullOrWhiteSpace(profile.DnsSettings.DirectDnsServer) ? "77.88.8.8" : profile.DnsSettings.DirectDnsServer.Trim();
            var directDns = rawDirect.Equals("local", StringComparison.OrdinalIgnoreCase) || rawDirect.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                ? "localhost"
                : rawDirect;
            var proxyDns = string.IsNullOrWhiteSpace(profile.DnsSettings.ProxyDnsServer) ? "https://1.1.1.1/dns-query" : profile.DnsSettings.ProxyDnsServer.Trim();
            var isFullVpn = profile.PresetType == RoutingPresetType.FullVpn;

            var dnsServers = new JsonArray();
            if (!isFullVpn)
            {
                dnsServers.Add(new JsonObject
                {
                    ["address"] = directDns,
                    ["domains"] = new JsonArray { "geosite:category-ru", "geosite:cn", "domain:ru" },
                    ["expectIPs"] = new JsonArray { "geoip:ru", "geoip:cn" }
                });
                dnsServers.Add(new JsonObject
                {
                    ["address"] = proxyDns,
                    ["domains"] = new JsonArray { "geosite:geolocation-!cn" }
                });
            }
            else
            {
                dnsServers.Add(proxyDns);
            }
            dnsServers.Add("1.1.1.1");
            dnsServers.Add("localhost");

            config["dns"] = new JsonObject
            {
                ["servers"] = dnsServers,
                ["tag"] = "dns-in"
            };

            if (routingNode["rules"] == null)
            {
                routingNode["rules"] = new JsonArray();
            }
            var rulesArray = routingNode["rules"]?.AsArray();
            if (rulesArray != null)
            {
                if (!isFullVpn)
                {
                    var directIpList = new JsonArray();
                    if (System.Net.IPAddress.TryParse(directDns, out _) && !directDns.Equals("1.1.1.1", StringComparison.Ordinal))
                    {
                        directIpList.Add(directDns);
                    }
                    directIpList.Add("77.88.8.1");
                    directIpList.Add("77.88.8.2");
                    directIpList.Add("77.88.8.8");

                    // Direct DNS queries (Russian DNS goes direct)
                    rulesArray.Insert(0, new JsonObject
                    {
                        ["type"] = "field",
                        ["inboundTag"] = new JsonArray { "dns-in" },
                        ["ip"] = directIpList,
                        ["outboundTag"] = "direct"
                    });

                    // Remote DNS queries (All other DNS from dns-in must be routed via proxy)
                    rulesArray.Insert(1, new JsonObject
                    {
                        ["type"] = "field",
                        ["inboundTag"] = new JsonArray { "dns-in" },
                        ["outboundTag"] = "proxy"
                    });

                    // Direct port 53 traffic to domestic directDns
                    var port53Ips = new JsonArray();
                    foreach (var nodeIp in directIpList)
                    {
                        port53Ips.Add(nodeIp!.GetValue<string>());
                    }
                    rulesArray.Insert(2, new JsonObject
                    {
                        ["type"] = "field",
                        ["port"] = "53",
                        ["ip"] = port53Ips,
                        ["outboundTag"] = "direct"
                    });
                }
                else
                {
                    // FullVPN: strictly proxy all external DNS queries without domestic DNS shortcuts
                    rulesArray.Insert(0, new JsonObject
                    {
                        ["type"] = "field",
                        ["inboundTag"] = new JsonArray { "dns-in" },
                        ["outboundTag"] = "proxy"
                    });
                }
            }
        }

        var json = config.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        return Task.FromResult(json);
    }

    public Task<string> GenerateBatchClientConfigJsonAsync(IReadOnlyList<(ProxyNode Node, int Port)> nodePorts, CancellationToken ct = default)
    {
        var inbounds = new JsonArray();
        var outbounds = new JsonArray();
        var rules = new JsonArray();

        foreach (var (node, port) in nodePorts)
        {
            var inTag = $"socks{port}";
            var outTag = $"proxy{port}";

            inbounds.Add(new JsonObject
            {
                ["listen"] = "127.0.0.1",
                ["port"] = port,
                ["protocol"] = "socks",
                ["settings"] = new JsonObject
                {
                    ["udp"] = true,
                    ["auth"] = "noauth"
                },
                ["tag"] = inTag
            });

            var proxyOutbound = BuildProxyOutbound(node, outTag, string.Equals(_definition.Id, "v2fly", StringComparison.OrdinalIgnoreCase));
            outbounds.Add(proxyOutbound);

            rules.Add(new JsonObject
            {
                ["type"] = "field",
                ["inboundTag"] = new JsonArray { inTag },
                ["outboundTag"] = outTag
            });
        }

        outbounds.Add(new JsonObject
        {
            ["tag"] = "direct",
            ["protocol"] = "freedom",
            ["settings"] = new JsonObject()
        });

        var config = new JsonObject
        {
            ["log"] = new JsonObject
            {
                ["loglevel"] = "warning"
            },
            ["inbounds"] = inbounds,
            ["outbounds"] = outbounds,
            ["routing"] = new JsonObject
            {
                ["domainStrategy"] = "AsIs",
                ["rules"] = rules
            }
        };

        var json = config.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        return Task.FromResult(json);
    }

    public Task<string> GenerateTunConfigJsonAsync(ProxyNode node, TunOptions tunOptions, RoutingProfile? profile = null, CancellationToken ct = default)
    {
        // Xray doesn't natively handle wintun directly on Windows without tun2socks or dokodemo-door; fallback to client config generator with standard local ports
        return GenerateClientConfigJsonAsync(node, 10808, 10809, profile, ct);
    }

    private static JsonObject BuildProxyOutbound(ProxyNode node, string tag = "proxy", bool allowLegacyInsecure = false)
    {
        var outbound = new JsonObject
        {
            ["tag"] = tag,
            ["protocol"] = node.Protocol.ToString().ToLowerInvariant()
        };

        var streamSettings = new JsonObject
        {
            ["network"] = node.Transport.ToString().ToLowerInvariant()
        };

        // Protocol Specific Settings
        if (node.Protocol == ProxyProtocol.Vless)
        {
            var userObj = new JsonObject
            {
                ["id"] = node.UserId,
                ["encryption"] = "none"
            };

            if (!string.IsNullOrWhiteSpace(node.Flow))
            {
                userObj["flow"] = node.Flow;
            }

            outbound["settings"] = new JsonObject
            {
                ["vnext"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["address"] = node.Address,
                        ["port"] = node.Port,
                        ["users"] = new JsonArray { userObj }
                    }
                }
            };
        }
        else if (node.Protocol == ProxyProtocol.Vmess)
        {
            var userObj = new JsonObject
            {
                ["id"] = node.UserId,
                ["alterId"] = node.AlterId,
                ["security"] = string.IsNullOrWhiteSpace(node.SsMethod) ? "auto" : node.SsMethod
            };

            outbound["settings"] = new JsonObject
            {
                ["vnext"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["address"] = node.Address,
                        ["port"] = node.Port,
                        ["users"] = new JsonArray { userObj }
                    }
                }
            };
        }
        else if (node.Protocol == ProxyProtocol.Trojan)
        {
            var serverObj = new JsonObject
            {
                ["address"] = node.Address,
                ["port"] = node.Port,
                ["password"] = node.Password ?? node.UserId ?? string.Empty
            };

            outbound["settings"] = new JsonObject
            {
                ["servers"] = new JsonArray { serverObj }
            };
        }
        else if (node.Protocol == ProxyProtocol.Shadowsocks)
        {
            var serverObj = new JsonObject
            {
                ["address"] = node.Address,
                ["port"] = node.Port,
                ["method"] = string.IsNullOrWhiteSpace(node.SsMethod) ? "aes-128-gcm" : node.SsMethod,
                ["password"] = node.Password ?? node.UserId ?? string.Empty,
                ["ota"] = false
            };

            outbound["settings"] = new JsonObject
            {
                ["servers"] = new JsonArray { serverObj }
            };
        }
        else if (node.Protocol == ProxyProtocol.Socks || node.Protocol == ProxyProtocol.Http)
        {
            var serverObj = new JsonObject
            {
                ["address"] = node.Address,
                ["port"] = node.Port
            };

            if (!string.IsNullOrWhiteSpace(node.UserId))
            {
                serverObj["users"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["user"] = node.UserId,
                        ["pass"] = node.Password ?? string.Empty
                    }
                };
            }

            outbound["settings"] = new JsonObject
            {
                ["servers"] = new JsonArray { serverObj }
            };
        }

        var effectiveServerName = !string.IsNullOrWhiteSpace(node.Sni)
            ? node.Sni
            : (!string.IsNullOrWhiteSpace(node.Host) ? node.Host : node.Address);

        // Security Settings (REALITY / TLS)
        if (node.Security == SecurityType.Reality && !string.IsNullOrWhiteSpace(node.PublicKey))
        {
            streamSettings["security"] = "reality";
            var realityObj = new JsonObject
            {
                ["show"] = false,
                ["serverName"] = effectiveServerName,
                ["fingerprint"] = string.IsNullOrWhiteSpace(node.FingerprintTls) ? "chrome" : node.FingerprintTls,
                ["publicKey"] = node.PublicKey,
                ["shortId"] = node.ShortId ?? string.Empty,
                ["spiderX"] = node.SpiderX ?? string.Empty
            };
            streamSettings["realitySettings"] = realityObj;
        }
        else if (node.Security == SecurityType.Tls || (node.Security == SecurityType.Reality && string.IsNullOrWhiteSpace(node.PublicKey)))
        {
            streamSettings["security"] = "tls";
            var tlsObj = new JsonObject
            {
                ["serverName"] = effectiveServerName,
                ["fingerprint"] = string.IsNullOrWhiteSpace(node.FingerprintTls) ? "chrome" : node.FingerprintTls
            };
            if (allowLegacyInsecure)
                tlsObj["allowInsecure"] = node.Insecure;
            else if (node.Insecure)
                throw new NotSupportedException("Xray cannot disable TLS certificate verification with its current configuration format. Use sing-box for this node.");
            if (!string.IsNullOrWhiteSpace(node.Alpn))
            {
                tlsObj["alpn"] = new JsonArray(node.Alpn.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => (JsonNode)JsonValue.Create(s)!).ToArray());
            }
            streamSettings["tlsSettings"] = tlsObj;
        }
        else
        {
            streamSettings["security"] = "none";
        }

        // Transport Specific Settings
        switch (node.Transport)
        {
            case TransportType.Ws:
                var wsHost = node.Host ?? node.Sni ?? node.Address;
                streamSettings["wsSettings"] = new JsonObject
                {
                    ["path"] = node.Path ?? "/",
                    ["host"] = wsHost,
                    ["headers"] = new JsonObject
                    {
                        ["Host"] = wsHost
                    }
                };
                break;
            case TransportType.Grpc:
                streamSettings["grpcSettings"] = new JsonObject
                {
                    ["serviceName"] = !string.IsNullOrWhiteSpace(node.ServiceName) ? node.ServiceName : (node.Path ?? string.Empty),
                    ["multiMode"] = string.Equals(node.HeaderType, "multi", StringComparison.OrdinalIgnoreCase)
                };
                break;
            case TransportType.HttpUpgrade:
                streamSettings["httpupgradeSettings"] = new JsonObject
                {
                    ["path"] = node.Path ?? "/",
                    ["host"] = node.Host ?? node.Sni ?? node.Address
                };
                break;
            case TransportType.Xhttp:
                streamSettings["xhttpSettings"] = new JsonObject
                {
                    ["path"] = node.Path ?? "/",
                    ["host"] = node.Host ?? node.Sni ?? node.Address,
                    // Subscription formats sometimes use "none" for an unset mode.
                    // Xray's XHTTP transport rejects that value at startup; auto is
                    // the compatible default and lets Xray negotiate the transport.
                    ["mode"] = NormalizeXhttpMode(node.HeaderType)
                };
                break;
            case TransportType.Kcp:
                streamSettings["kcpSettings"] = new JsonObject
                {
                    ["header"] = new JsonObject
                    {
                        ["type"] = !string.IsNullOrWhiteSpace(node.HeaderType) ? node.HeaderType : "none"
                    },
                    ["seed"] = node.Path ?? string.Empty
                };
                break;
            case TransportType.Quic:
                streamSettings["quicSettings"] = new JsonObject
                {
                    ["security"] = !string.IsNullOrWhiteSpace(node.Host) ? node.Host : "none",
                    ["key"] = node.Path ?? string.Empty,
                    ["header"] = new JsonObject
                    {
                        ["type"] = !string.IsNullOrWhiteSpace(node.HeaderType) ? node.HeaderType : "none"
                    }
                };
                break;
        }

        outbound["streamSettings"] = streamSettings;
        return outbound;
    }

    private static string NormalizeXhttpMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode) || mode.Equals("none", StringComparison.OrdinalIgnoreCase))
            return "auto";

        var normalized = mode.Trim().ToLowerInvariant();
        return normalized is "auto" or "packet-up" or "stream-up" or "stream-one"
            ? normalized
            : "auto";
    }
}
