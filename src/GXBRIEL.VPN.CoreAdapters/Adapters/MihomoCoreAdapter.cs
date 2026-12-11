using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.CoreAdapters.Registry;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.CoreAdapters.Adapters;

/// <summary>Builds Mihomo/Clash Meta YAML (JSON is a valid YAML 1.2 document).</summary>
public sealed class MihomoCoreAdapter : ICoreAdapter
{
    private const string ProxyGroup = "GXBRIEL";
    private readonly CoreDefinition _definition;

    public MihomoCoreAdapter(CoreDefinition? definition = null) =>
        _definition = definition ?? new CoreRegistry().GetDefinition("mihomo")!;

    public string CoreId => _definition.Id;
    public string DisplayName => _definition.DisplayName;
    public CoreCapabilities Capabilities => _definition.Capabilities | CoreCapabilities.InsecureTls;
    public CoreDefinition Definition => _definition;

    public bool Supports(ProxyProtocol protocol, TransportType transport, SecurityType security)
    {
        if (!_definition.Supports(protocol, transport, security)) return false;
        return protocol switch
        {
            ProxyProtocol.Vless => transport is TransportType.Tcp or TransportType.Ws or TransportType.Grpc or TransportType.HttpUpgrade or TransportType.Xhttp &&
                                   (security != SecurityType.Reality || transport is TransportType.Tcp or TransportType.Grpc or TransportType.Xhttp),
            ProxyProtocol.Vmess or ProxyProtocol.Trojan =>
                security != SecurityType.Reality && transport is TransportType.Tcp or TransportType.Ws or TransportType.Grpc or TransportType.HttpUpgrade,
            ProxyProtocol.Shadowsocks or ProxyProtocol.Socks or ProxyProtocol.Http =>
                transport == TransportType.Tcp && security != SecurityType.Reality,
            ProxyProtocol.Hysteria2 or ProxyProtocol.Tuic =>
                transport == TransportType.Quic && security == SecurityType.Tls,
            _ => false
        };
    }

    public bool Supports(ProxyNode node) => Supports(node.Protocol, node.Transport, node.Security);

    public async Task<string> GetVersionAsync(string binaryPath, CancellationToken ct = default)
    {
        if (!File.Exists(binaryPath)) return "Not Installed";
        var (code, output) = await RunAsync(binaryPath, ["-v"], Path.GetDirectoryName(binaryPath)!, ct);
        var line = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        return code == 0 ? line ?? "Mihomo" : $"Mihomo version check failed ({code}): {line}";
    }

    public async Task<(bool IsValid, string Output)> ValidateConfigAsync(string binaryPath, string configPath, CancellationToken ct = default)
    {
        if (!File.Exists(binaryPath) || !File.Exists(configPath)) return (false, "Binary or config file not found.");
        var (code, output) = await RunAsync(binaryPath, ["-t", "-f", configPath, "-d", Path.GetDirectoryName(configPath)!],
            Path.GetDirectoryName(binaryPath)!, ct);
        return (code == 0, output.Trim());
    }

    public Task<string> GenerateClientConfigJsonAsync(ProxyNode node, int localSocksPort, int localHttpPort, CancellationToken ct = default) =>
        GenerateClientConfigJsonAsync(node, localSocksPort, localHttpPort, null, ct);

    public Task<string> GenerateClientConfigJsonAsync(ProxyNode node, int localSocksPort, int localHttpPort,
        RoutingProfile? profile, CancellationToken ct = default)
    {
        EnsureSupported(node);
        var config = CreateBaseConfig();
        config["port"] = localHttpPort;
        config["socks-port"] = localSocksPort;
        config["proxies"] = new JsonArray(BuildProxy(node, UniqueName(node, 0)));
        config["proxy-groups"] = new JsonArray(BuildProxyGroup([UniqueName(node, 0)]));
        config["rules"] = BuildRules(profile);
        SetExternalController(config, localHttpPort > 0 ? localHttpPort + 2 : 9090);
        return Task.FromResult(config.ToJsonString(JsonOptions));
    }

    public Task<string> GenerateBatchClientConfigJsonAsync(IReadOnlyList<(ProxyNode Node, int Port)> nodePorts,
        CancellationToken ct = default)
    {
        if (nodePorts.Count == 0) throw new ArgumentException("At least one node is required.", nameof(nodePorts));
        var proxies = new JsonArray();
        var listeners = new JsonArray();
        var names = new List<string>();
        for (var i = 0; i < nodePorts.Count; i++)
        {
            var (node, port) = nodePorts[i];
            EnsureSupported(node);
            var name = UniqueName(node, i);
            names.Add(name);
            proxies.Add(BuildProxy(node, name));
            listeners.Add(new JsonObject
            {
                ["name"] = $"GXBRIEL-{port}", ["type"] = "mixed", ["listen"] = "127.0.0.1",
                ["port"] = port, ["proxy"] = name
            });
        }

        var config = CreateBaseConfig();
        config["proxies"] = proxies;
        config["listeners"] = listeners;
        config["proxy-groups"] = new JsonArray(BuildProxyGroup(names));
        config["rules"] = new JsonArray("MATCH,DIRECT");
        return Task.FromResult(config.ToJsonString(JsonOptions));
    }

    public Task<string> GenerateTunConfigJsonAsync(ProxyNode node, TunOptions tunOptions,
        RoutingProfile? profile = null, CancellationToken ct = default) =>
        GenerateTunConfigJsonAsync(node, tunOptions, profile, 10808, 10809, 0, ct);

    public Task<string> GenerateTunConfigJsonAsync(ProxyNode node, TunOptions tunOptions, RoutingProfile? profile,
        int localSocksPort, int localHttpPort, int clashApiPort = 0, CancellationToken ct = default)
    {
        EnsureSupported(node);
        var config = CreateBaseConfig();
        SetExternalController(config, clashApiPort > 0 ? clashApiPort : localHttpPort > 0 ? localHttpPort + 2 : 9090);
        config["mixed-port"] = localHttpPort;
        config["proxies"] = new JsonArray(BuildProxy(node, UniqueName(node, 0)));
        config["proxy-groups"] = new JsonArray(BuildProxyGroup([UniqueName(node, 0)]));
        config["dns"] = new JsonObject
        {
            ["enable"] = true, ["ipv6"] = false, ["enhanced-mode"] = "fake-ip",
            ["listen"] = "127.0.0.1:1053",
            ["nameserver"] = new JsonArray("https://1.1.1.1/dns-query", "https://8.8.8.8/dns-query")
        };
        config["tun"] = new JsonObject
        {
            ["enable"] = true, ["device"] = tunOptions.InterfaceName,
            ["stack"] = NormalizeStack(tunOptions.Stack), ["auto-route"] = tunOptions.AutoRoute,
            ["strict-route"] = tunOptions.StrictRoute, ["auto-detect-interface"] = true,
            ["inet4-address"] = new JsonArray(tunOptions.Inet4Address), ["mtu"] = tunOptions.Mtu,
            ["dns-hijack"] = new JsonArray("any:53", "tcp://any:53")
        };
        if (!string.IsNullOrWhiteSpace(tunOptions.Inet6Address))
            ((JsonArray)config["tun"]!["inet6-address"]!).Add(tunOptions.Inet6Address);
        config["rules"] = BuildRules(profile);
        return Task.FromResult(config.ToJsonString(JsonOptions));
    }

    private static JsonObject CreateBaseConfig() => new()
    {
        ["allow-lan"] = false, ["bind-address"] = "127.0.0.1", ["mode"] = "rule",
        ["log-level"] = "warning", ["ipv6"] = false, ["unified-delay"] = true
    };

    private static void SetExternalController(JsonObject config, int port) =>
        config["external-controller"] = $"127.0.0.1:{port}";

    private static JsonObject BuildProxy(ProxyNode node, string name)
    {
        var proxy = new JsonObject { ["name"] = name, ["server"] = node.Address, ["port"] = node.Port };
        switch (node.Protocol)
        {
            case ProxyProtocol.Vless:
                proxy["type"] = "vless";
                proxy["uuid"] = Required(node.UserId, "VLESS UUID");
                if (!string.IsNullOrWhiteSpace(node.Flow)) proxy["flow"] = node.Flow;
                AddTls(proxy, node, node.Security != SecurityType.None);
                AddTransport(proxy, node);
                break;
            case ProxyProtocol.Vmess:
                proxy["type"] = "vmess";
                proxy["uuid"] = Required(node.UserId, "VMess UUID");
                proxy["alterId"] = node.AlterId;
                proxy["cipher"] = string.IsNullOrWhiteSpace(node.SsMethod) ? "auto" : node.SsMethod;
                AddTls(proxy, node, node.Security == SecurityType.Tls);
                AddTransport(proxy, node);
                break;
            case ProxyProtocol.Trojan:
                proxy["type"] = "trojan";
                proxy["password"] = Required(node.Password ?? node.UserId, "Trojan password");
                AddTls(proxy, node, true);
                AddTransport(proxy, node);
                break;
            case ProxyProtocol.Shadowsocks:
                proxy["type"] = "ss";
                proxy["cipher"] = string.IsNullOrWhiteSpace(node.SsMethod) ? "aes-128-gcm" : node.SsMethod;
                proxy["password"] = Required(node.Password ?? node.UserId, "Shadowsocks password");
                proxy["udp"] = true;
                if (!string.IsNullOrWhiteSpace(node.Plugin))
                {
                    proxy["plugin"] = node.Plugin;
                    proxy["plugin-opts"] = ParsePluginOptions(node.PluginOpts);
                }
                break;
            case ProxyProtocol.Hysteria2:
                proxy["type"] = "hysteria2";
                proxy["password"] = Required(node.Password ?? node.UserId, "Hysteria2 password");
                AddTls(proxy, node, true);
                if (node.UpMbps is > 0) proxy["up"] = $"{node.UpMbps} Mbps";
                if (node.DownMbps is > 0) proxy["down"] = $"{node.DownMbps} Mbps";
                if (!string.IsNullOrWhiteSpace(node.ObfsPassword))
                {
                    proxy["obfs"] = string.IsNullOrWhiteSpace(node.ObfsType) ? "salamander" : node.ObfsType;
                    proxy["obfs-password"] = node.ObfsPassword;
                }
                if (!string.IsNullOrWhiteSpace(node.Ports)) proxy["ports"] = node.Ports;
                if (node.HopInterval is > 0) proxy["hop-interval"] = $"{node.HopInterval}s";
                break;
            case ProxyProtocol.Tuic:
                proxy["type"] = "tuic";
                proxy["uuid"] = Required(node.UserId ?? node.Password, "TUIC UUID");
                proxy["password"] = Required(node.Password ?? node.UserId, "TUIC password");
                proxy["congestion-controller"] = string.IsNullOrWhiteSpace(node.CongestionControl) ? "bbr" : node.CongestionControl;
                proxy["udp-relay-mode"] = string.IsNullOrWhiteSpace(node.UdpRelayMode) ? "native" : node.UdpRelayMode;
                proxy["disable-sni"] = false;
                AddTls(proxy, node, true);
                break;
            case ProxyProtocol.Socks:
                proxy["type"] = "socks5";
                if (!string.IsNullOrWhiteSpace(node.UserId)) proxy["username"] = node.UserId;
                if (!string.IsNullOrWhiteSpace(node.Password)) proxy["password"] = node.Password;
                AddTls(proxy, node, node.Security == SecurityType.Tls);
                break;
            case ProxyProtocol.Http:
                proxy["type"] = "http";
                if (!string.IsNullOrWhiteSpace(node.UserId)) proxy["username"] = node.UserId;
                if (!string.IsNullOrWhiteSpace(node.Password)) proxy["password"] = node.Password;
                AddTls(proxy, node, node.Security == SecurityType.Tls);
                break;
            default: throw new NotSupportedException($"Mihomo does not support {node.Protocol}.");
        }
        return proxy;
    }

    private static void AddTls(JsonObject proxy, ProxyNode node, bool enabled)
    {
        proxy["tls"] = enabled;
        if (!enabled) return;
        var serverName = string.IsNullOrWhiteSpace(node.Sni) ? node.Host : node.Sni;
        if (!string.IsNullOrWhiteSpace(serverName)) proxy["servername"] = serverName;
        proxy["skip-cert-verify"] = node.Insecure;
        if (!string.IsNullOrWhiteSpace(node.FingerprintTls)) proxy["client-fingerprint"] = node.FingerprintTls;
        if (node.Security == SecurityType.Reality)
        {
            proxy["reality-opts"] = new JsonObject
            {
                ["public-key"] = Required(node.PublicKey, "Reality public key"),
                ["short-id"] = node.ShortId ?? string.Empty
            };
        }
        if (!string.IsNullOrWhiteSpace(node.Alpn))
            proxy["alpn"] = new JsonArray(node.Alpn.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
    }

    private static void AddTransport(JsonObject proxy, ProxyNode node)
    {
        switch (node.Transport)
        {
            case TransportType.Tcp: break;
            case TransportType.Ws:
                proxy["network"] = "ws";
                proxy["ws-opts"] = new JsonObject
                {
                    ["path"] = string.IsNullOrWhiteSpace(node.Path) ? "/" : node.Path,
                    ["headers"] = new JsonObject { ["Host"] = node.Host ?? string.Empty }
                };
                break;
            case TransportType.Grpc:
                proxy["network"] = "grpc";
                proxy["grpc-opts"] = new JsonObject { ["grpc-service-name"] = node.ServiceName ?? node.Path ?? string.Empty };
                break;
            case TransportType.HttpUpgrade:
                proxy["network"] = "http";
                proxy["http-opts"] = new JsonObject
                {
                    ["path"] = new JsonArray(string.IsNullOrWhiteSpace(node.Path) ? "/" : node.Path),
                    ["headers"] = new JsonObject { ["Host"] = node.Host ?? string.Empty }
                };
                break;
            case TransportType.Xhttp:
                proxy["network"] = "xhttp";
                proxy["xhttp-opts"] = new JsonObject
                {
                    ["path"] = string.IsNullOrWhiteSpace(node.Path) ? "/" : node.Path,
                    ["mode"] = NormalizeXhttpMode(node.HeaderType),
                    ["host"] = node.Host ?? string.Empty
                };
                break;
        }
    }

    private static JsonObject BuildProxyGroup(IEnumerable<string> names) => new()
    {
        ["name"] = ProxyGroup, ["type"] = "select", ["proxies"] = new JsonArray(names.Select(name => (JsonNode?)JsonValue.Create(name)).ToArray())
    };

    private static JsonArray BuildRules(RoutingProfile? profile)
    {
        var rules = new JsonArray();
        if (profile != null)
        {
            foreach (var rule in profile.Rules.Where(r => r.IsEnabled && !string.IsNullOrWhiteSpace(r.MatchValue)).OrderByDescending(r => r.Priority))
            {
                var (type, value) = rule.MatchType switch
                {
                    RoutingMatchType.ExactDomain => ("DOMAIN", rule.MatchValue),
                    RoutingMatchType.DomainSuffix => ("DOMAIN-SUFFIX", rule.MatchValue.TrimStart('.')),
                    RoutingMatchType.DomainKeyword => ("DOMAIN-KEYWORD", rule.MatchValue),
                    RoutingMatchType.DomainRegex => ("DOMAIN-REGEX", rule.MatchValue),
                    RoutingMatchType.GeoSite => ("GEOSITE", rule.MatchValue),
                    RoutingMatchType.GeoIP => ("GEOIP", rule.MatchValue),
                    RoutingMatchType.CIDR or RoutingMatchType.IP or RoutingMatchType.IPExact => ("IP-CIDR", rule.MatchValue),
                    RoutingMatchType.ProcessName => ("PROCESS-NAME", rule.MatchValue),
                    RoutingMatchType.ProcessPath => ("PROCESS-PATH", rule.MatchValue),
                    RoutingMatchType.Port => ("DST-PORT", rule.MatchValue),
                    RoutingMatchType.NetworkProtocol => ("NETWORK", rule.MatchValue),
                    _ => (string.Empty, string.Empty)
                };
                if (type.Length == 0) continue;
                var target = rule.Target switch
                {
                    RoutingTarget.Proxy => ProxyGroup,
                    RoutingTarget.Block or RoutingTarget.Private => "REJECT",
                    _ => "DIRECT"
                };
                rules.Add($"{type},{value},{target}");
            }
        }
        rules.Add($"MATCH,{(profile?.FallbackTarget == RoutingTarget.Proxy ? ProxyGroup : "DIRECT")}");
        return rules;
    }

    private static JsonNode? ParsePluginOptions(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return new JsonObject();
        var options = new JsonObject();
        foreach (var part in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = part.Split('=', 2, StringSplitOptions.TrimEntries);
            options[pair[0]] = pair.Length == 1 ? "true" : pair[1];
        }
        return options;
    }

    private static string UniqueName(ProxyNode node, int index) => $"GXBRIEL-{index}-{node.Protocol}";
    private static string Required(string? value, string label) => !string.IsNullOrWhiteSpace(value)
        ? value : throw new InvalidOperationException($"Mihomo config requires {label}.");
    private static string NormalizeStack(string stack) => stack.ToLowerInvariant() switch
    {
        "system" or "mixed" => stack.ToLowerInvariant(), _ => "gvisor"
    };
    private static string NormalizeXhttpMode(string? mode) => mode?.ToLowerInvariant() switch
    {
        "auto" or "packet-up" or "stream-up" or "stream-one" => mode.ToLowerInvariant(), _ => "auto"
    };

    private void EnsureSupported(ProxyNode node)
    {
        if (!Supports(node)) throw new NotSupportedException($"Mihomo does not support {node.Protocol}/{node.Transport}/{node.Security}.");
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static async Task<(int ExitCode, string Output)> RunAsync(string binaryPath, IReadOnlyList<string> args,
        string workingDirectory, CancellationToken ct)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = binaryPath, WorkingDirectory = workingDirectory, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            }
        };
        foreach (var arg in args) process.StartInfo.ArgumentList.Add(arg);
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct);
            var output = await Task.WhenAll(stdout, stderr);
            return (process.ExitCode, string.Join(Environment.NewLine, output.Where(s => !string.IsNullOrWhiteSpace(s))));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }
}
