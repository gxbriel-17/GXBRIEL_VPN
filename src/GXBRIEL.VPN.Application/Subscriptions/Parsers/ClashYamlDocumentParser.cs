using System.Collections;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using YamlDotNet.RepresentationModel;

namespace GXBRIEL.VPN.Application.Subscriptions.Parsers;

public sealed class ClashYamlDocumentParser : ISubscriptionDocumentParser
{
    private const int MaxAllowedNodes = 25000;
    private const int MaxDocumentLength = 10 * 1024 * 1024; // 10 MB limit

    public SubscriptionFormat Format => SubscriptionFormat.ClashYaml;

    public bool CanParse(string rawContent, SubscriptionFormat detectedFormat)
    {
        return detectedFormat is SubscriptionFormat.ClashYaml or SubscriptionFormat.ClashProviderYaml;
    }

    public SubscriptionParseResult Parse(string rawContent, string? defaultSubscriptionName = null)
    {
        var result = new SubscriptionParseResult
        {
            Format = SubscriptionFormat.ClashYaml
        };

        if (string.IsNullOrWhiteSpace(rawContent))
        {
            result.Warnings.Add("Empty Clash YAML content.");
            return result;
        }

        var content = rawContent.Trim().TrimStart('\uFEFF');

        if (content.Length > MaxDocumentLength)
        {
            result.Warnings.Add($"Document exceeds maximum allowed length ({MaxDocumentLength} bytes).");
            result.FailedCount = 1;
            return result;
        }

        try
        {
            using var reader = new StringReader(content);
            var yaml = new YamlStream();
            yaml.Load(reader);

            if (yaml.Documents.Count == 0 || yaml.Documents[0].RootNode is not YamlMappingNode rootMapping)
            {
                result.Warnings.Add("Invalid Clash YAML structure: root node must be a mapping.");
                return result;
            }

            // Extract metadata if available
            ExtractMetadata(rootMapping, result);

            // Find proxies or payload sequence
            YamlSequenceNode? proxySequence = null;
            if (TryGetNode(rootMapping, "proxies", out var proxiesNode) && proxiesNode is YamlSequenceNode pSeq)
            {
                proxySequence = pSeq;
                result.Format = SubscriptionFormat.ClashYaml;
            }
            else if (TryGetNode(rootMapping, "payload", out var payloadNode) && payloadNode is YamlSequenceNode plSeq)
            {
                proxySequence = plSeq;
                result.Format = SubscriptionFormat.ClashProviderYaml;
            }

            if (proxySequence == null)
            {
                result.Warnings.Add("No 'proxies' or 'payload' sequence found in YAML document.");
                return result;
            }

            result.TotalEntries = proxySequence.Children.Count;
            result.TotalLines = proxySequence.Children.Count;

            var seenFingerprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var count = 0;

            foreach (var item in proxySequence.Children)
            {
                if (++count > MaxAllowedNodes)
                {
                    result.Warnings.Add($"Reached maximum node processing limit of {MaxAllowedNodes}.");
                    break;
                }

                if (item is not YamlMappingNode proxyMap)
                {
                    result.InvalidCount++;
                    result.FailedCount++;
                    continue;
                }

                var type = GetString(proxyMap, "type")?.ToLowerInvariant();
                if (string.IsNullOrEmpty(type))
                {
                    result.InvalidCount++;
                    result.FailedCount++;
                    continue;
                }

                var parsedNode = ParseClashProxy(proxyMap, type, result);
                if (parsedNode != null)
                {
                    if (string.IsNullOrWhiteSpace(parsedNode.Remark) && !string.IsNullOrWhiteSpace(defaultSubscriptionName))
                    {
                        parsedNode.Remark = defaultSubscriptionName;
                    }

                    if (seenFingerprints.Add(parsedNode.Fingerprint))
                    {
                        result.Nodes.Add(parsedNode);
                        if (!result.ProtocolBreakdown.TryAdd(parsedNode.Protocol, 1))
                        {
                            result.ProtocolBreakdown[parsedNode.Protocol]++;
                        }
                    }
                    else
                    {
                        result.DuplicateCount++;
                        result.SkippedCount++;
                    }
                }
            }

            return result;
        }
        catch (Exception ex)
        {
            result.FailedCount = 1;
            result.Warnings.Add($"Failed to parse Clash YAML document: {ex.Message}");
            return result;
        }
    }

    private static ProxyNode? ParseClashProxy(YamlMappingNode map, string type, SubscriptionParseResult result)
    {
        var name = GetString(map, "name") ?? string.Empty;
        var server = GetString(map, "server");
        var port = GetInt(map, "port") ?? 443;

        if (string.IsNullOrWhiteSpace(server))
        {
            result.InvalidCount++;
            result.FailedCount++;
            return null;
        }

        switch (type)
        {
            case "vless":
                return ParseVless(map, name, server, port);

            case "vmess":
                return ParseVmess(map, name, server, port);

            case "trojan":
                return ParseTrojan(map, name, server, port);

            case "ss":
            case "shadowsocks":
                return ParseShadowsocks(map, name, server, port);

            case "hysteria2":
            case "hy2":
                return ParseHysteria2(map, name, server, port);

            case "tuic":
                return ParseTuic(map, name, server, port);

            default:
                result.UnsupportedEntries.Add($"Unsupported Clash proxy type: {type}");
                result.SkippedCount++;
                return null;
        }
    }

    private static ProxyNode ParseVless(YamlMappingNode map, string name, string server, int port)
    {
        var uuid = GetString(map, "uuid") ?? string.Empty;
        var network = GetString(map, "network")?.ToLowerInvariant();
        var tls = GetBool(map, "tls") ?? false;
        var servername = GetString(map, "servername") ?? GetString(map, "sni");
        var flow = GetString(map, "flow");
        var clientFp = GetString(map, "client-fingerprint");
        var alpn = GetStringOrSequence(map, "alpn");
        var insecure = GetBool(map, "skip-cert-verify") ?? GetBool(map, "insecure") ?? false;

        string? publicKey = null;
        string? shortId = null;
        string? spiderX = null;
        if (TryGetNode(map, "reality-opts", out var realityNode) && realityNode is YamlMappingNode rMap)
        {
            publicKey = GetString(rMap, "public-key");
            shortId = GetString(rMap, "short-id");
            spiderX = GetString(rMap, "spider-x");
            tls = true;
        }

        string? path = null;
        string? host = null;
        string? serviceName = null;
        string? mode = null;

        if (TryGetNode(map, "ws-opts", out var wsNode) && wsNode is YamlMappingNode wsMap)
        {
            path = GetString(wsMap, "path");
            if (TryGetNode(wsMap, "headers", out var headersNode) && headersNode is YamlMappingNode hMap)
            {
                host = GetString(hMap, "Host") ?? GetString(hMap, "host");
            }
        }
        else if (TryGetNode(map, "grpc-opts", out var grpcNode) && grpcNode is YamlMappingNode gMap)
        {
            serviceName = GetString(gMap, "grpc-service-name") ?? GetString(gMap, "serviceName");
        }
        else if (TryGetNode(map, "http-opts", out var httpNode) && httpNode is YamlMappingNode httpMap)
        {
            path = GetStringOrSequence(httpMap, "path");
            host = GetStringOrSequence(httpMap, "host");
        }
        else if (TryGetNode(map, "xhttp-opts", out var xhttpNode) && xhttpNode is YamlMappingNode xhttpMap)
        {
            path = GetString(xhttpMap, "path");
            host = GetString(xhttpMap, "host");
            mode = GetString(xhttpMap, "mode");
        }

        var transport = network switch
        {
            "ws" => TransportType.Ws,
            "grpc" => TransportType.Grpc,
            "xhttp" => TransportType.Xhttp,
            "httpupgrade" => TransportType.HttpUpgrade,
            "http" => TransportType.HttpUpgrade,
            "h2" => TransportType.HttpUpgrade,
            _ => TransportType.Tcp
        };

        var security = !string.IsNullOrEmpty(publicKey)
            ? SecurityType.Reality
            : (tls ? SecurityType.Tls : SecurityType.None);

        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vless,
            Address = server,
            Port = port,
            UserId = uuid,
            Security = security,
            Transport = transport,
            Flow = flow,
            Sni = servername,
            FingerprintTls = clientFp,
            PublicKey = publicKey,
            ShortId = shortId,
            SpiderX = spiderX,
            Path = path,
            Host = host,
            ServiceName = serviceName,
            Alpn = alpn,
            HeaderType = mode,
            Insecure = insecure,
            Remark = name,
            ParsedSuccessfully = true,
            IsRunnableByInstalledCore = true
        };

        node.UpdateFingerprint();
        return node;
    }

    private static ProxyNode ParseVmess(YamlMappingNode map, string name, string server, int port)
    {
        var uuid = GetString(map, "uuid") ?? string.Empty;
        var cipher = GetString(map, "cipher") ?? "auto";
        var alterId = GetInt(map, "alterId") ?? GetInt(map, "alter-id") ?? GetInt(map, "aid") ?? 0;
        var tls = GetBool(map, "tls") ?? false;
        var servername = GetString(map, "servername") ?? GetString(map, "sni");
        var network = GetString(map, "network")?.ToLowerInvariant();
        var alpn = GetStringOrSequence(map, "alpn");
        var clientFp = GetString(map, "client-fingerprint");
        var insecure = GetBool(map, "skip-cert-verify") ?? GetBool(map, "insecure") ?? false;

        string? path = null;
        string? host = null;
        string? serviceName = null;
        string? mode = null;

        if (TryGetNode(map, "ws-opts", out var wsNode) && wsNode is YamlMappingNode wsMap)
        {
            path = GetString(wsMap, "path");
            if (TryGetNode(wsMap, "headers", out var headersNode) && headersNode is YamlMappingNode hMap)
            {
                host = GetString(hMap, "Host") ?? GetString(hMap, "host");
            }
        }
        else if (TryGetNode(map, "grpc-opts", out var grpcNode) && grpcNode is YamlMappingNode gMap)
        {
            serviceName = GetString(gMap, "grpc-service-name") ?? GetString(gMap, "serviceName");
        }
        else if (TryGetNode(map, "http-opts", out var httpNode) && httpNode is YamlMappingNode httpMap)
        {
            path = GetStringOrSequence(httpMap, "path");
            host = GetStringOrSequence(httpMap, "host");
        }
        else if (TryGetNode(map, "xhttp-opts", out var xhttpNode) && xhttpNode is YamlMappingNode xhttpMap)
        {
            path = GetString(xhttpMap, "path");
            host = GetString(xhttpMap, "host");
            mode = GetString(xhttpMap, "mode");
        }

        var transport = network switch
        {
            "ws" => TransportType.Ws,
            "grpc" => TransportType.Grpc,
            "xhttp" => TransportType.Xhttp,
            "httpupgrade" => TransportType.HttpUpgrade,
            "http" => TransportType.HttpUpgrade,
            "h2" => TransportType.HttpUpgrade,
            _ => TransportType.Tcp
        };

        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vmess,
            Address = server,
            Port = port,
            UserId = uuid,
            AlterId = alterId,
            Security = tls ? SecurityType.Tls : SecurityType.None,
            Transport = transport,
            Sni = servername,
            Alpn = alpn,
            FingerprintTls = clientFp,
            Path = path,
            Host = host,
            ServiceName = serviceName,
            HeaderType = mode,
            Insecure = insecure,
            Remark = name,
            ParsedSuccessfully = true,
            IsRunnableByInstalledCore = true
        };

        node.UpdateFingerprint();
        return node;
    }

    private static ProxyNode ParseTrojan(YamlMappingNode map, string name, string server, int port)
    {
        var password = GetString(map, "password") ?? string.Empty;
        var sni = GetString(map, "sni") ?? GetString(map, "servername");
        var network = GetString(map, "network")?.ToLowerInvariant();
        var alpn = GetStringOrSequence(map, "alpn");
        var clientFp = GetString(map, "client-fingerprint");
        var insecure = GetBool(map, "skip-cert-verify") ?? GetBool(map, "insecure") ?? false;

        string? path = null;
        string? host = null;
        string? serviceName = null;
        string? mode = null;

        if (TryGetNode(map, "ws-opts", out var wsNode) && wsNode is YamlMappingNode wsMap)
        {
            path = GetString(wsMap, "path");
            if (TryGetNode(wsMap, "headers", out var headersNode) && headersNode is YamlMappingNode hMap)
            {
                host = GetString(hMap, "Host") ?? GetString(hMap, "host");
            }
        }
        else if (TryGetNode(map, "grpc-opts", out var grpcNode) && grpcNode is YamlMappingNode gMap)
        {
            serviceName = GetString(gMap, "grpc-service-name") ?? GetString(gMap, "serviceName");
        }
        else if (TryGetNode(map, "http-opts", out var httpNode) && httpNode is YamlMappingNode httpMap)
        {
            path = GetStringOrSequence(httpMap, "path");
            host = GetStringOrSequence(httpMap, "host");
        }
        else if (TryGetNode(map, "xhttp-opts", out var xhttpNode) && xhttpNode is YamlMappingNode xhttpMap)
        {
            path = GetString(xhttpMap, "path");
            host = GetString(xhttpMap, "host");
            mode = GetString(xhttpMap, "mode");
        }

        var transport = network switch
        {
            "ws" => TransportType.Ws,
            "grpc" => TransportType.Grpc,
            "xhttp" => TransportType.Xhttp,
            "httpupgrade" => TransportType.HttpUpgrade,
            "http" => TransportType.HttpUpgrade,
            "h2" => TransportType.HttpUpgrade,
            _ => TransportType.Tcp
        };

        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Trojan,
            Address = server,
            Port = port,
            Password = password,
            Security = SecurityType.Tls,
            Transport = transport,
            Sni = sni,
            Alpn = alpn,
            FingerprintTls = clientFp,
            Insecure = insecure,
            Path = path,
            Host = host,
            ServiceName = serviceName,
            HeaderType = mode,
            Remark = name,
            ParsedSuccessfully = true,
            IsRunnableByInstalledCore = true
        };

        node.UpdateFingerprint();
        return node;
    }

    private static ProxyNode ParseShadowsocks(YamlMappingNode map, string name, string server, int port)
    {
        var cipher = GetString(map, "cipher") ?? string.Empty;
        var password = GetString(map, "password") ?? string.Empty;
        var plugin = GetString(map, "plugin");

        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Shadowsocks,
            Address = server,
            Port = port,
            SsMethod = cipher,
            Password = password,
            Plugin = plugin,
            Security = SecurityType.None,
            Transport = TransportType.Tcp,
            Remark = name,
            ParsedSuccessfully = true,
            IsRunnableByInstalledCore = true
        };

        node.UpdateFingerprint();
        return node;
    }

    private static ProxyNode ParseHysteria2(YamlMappingNode map, string name, string server, int port)
    {
        var password = GetString(map, "password") ?? GetString(map, "auth") ?? string.Empty;
        var sni = GetString(map, "sni") ?? GetString(map, "servername");
        var insecure = GetBool(map, "skip-cert-verify") ?? GetBool(map, "insecure") ?? false;
        var obfs = GetString(map, "obfs");
        var obfsPassword = GetString(map, "obfs-password") ?? GetString(map, "obfs_password");
        var alpn = GetStringOrSequence(map, "alpn");
        var ports = GetStringOrSequence(map, "ports") ?? GetStringOrSequence(map, "mport");
        var up = GetInt(map, "up");
        var down = GetInt(map, "down");

        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Hysteria2,
            Address = server,
            Port = port,
            Password = password,
            Security = SecurityType.Tls,
            Transport = TransportType.Quic,
            Sni = sni,
            Insecure = insecure,
            ObfsType = obfs,
            ObfsPassword = obfsPassword,
            Alpn = alpn,
            Ports = ports,
            UpMbps = up,
            DownMbps = down,
            Remark = name,
            ParsedSuccessfully = true,
            IsRunnableByInstalledCore = true
        };

        node.UpdateFingerprint();
        return node;
    }

    private static ProxyNode ParseTuic(YamlMappingNode map, string name, string server, int port)
    {
        var uuid = GetString(map, "uuid") ?? string.Empty;
        var password = GetString(map, "password") ?? string.Empty;
        var sni = GetString(map, "sni") ?? GetString(map, "servername");
        var alpn = GetStringOrSequence(map, "alpn");
        var congestion = GetString(map, "congestion-controller") ?? GetString(map, "congestion_controller") ?? "bbr";
        var udpRelay = GetString(map, "udp-relay-mode") ?? GetString(map, "udp_relay_mode") ?? "native";
        var insecure = GetBool(map, "skip-cert-verify") ?? false;

        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Tuic,
            Address = server,
            Port = port,
            UserId = uuid,
            Password = password,
            Security = SecurityType.Tls,
            Transport = TransportType.Quic,
            Sni = sni,
            Alpn = alpn,
            CongestionControl = congestion,
            UdpRelayMode = udpRelay,
            Insecure = insecure,
            Remark = name,
            ParsedSuccessfully = true,
            IsRunnableByInstalledCore = true
        };

        node.UpdateFingerprint();
        return node;
    }

    private static void ExtractMetadata(YamlMappingNode root, SubscriptionParseResult result)
    {
        if (TryGetNode(root, "profile-update-interval", out var intervalNode) && intervalNode is YamlScalarNode sNode)
        {
            result.Metadata["profile-update-interval"] = sNode.Value ?? string.Empty;
        }
        if (TryGetNode(root, "subscription-userinfo", out var userinfoNode) && userinfoNode is YamlScalarNode uNode)
        {
            result.Metadata["subscription-userinfo"] = uNode.Value ?? string.Empty;
        }
    }

    private static bool TryGetNode(YamlMappingNode mapping, string key, out YamlNode? node)
    {
        node = null;
        foreach (var entry in mapping.Children)
        {
            if (entry.Key is YamlScalarNode scalar && string.Equals(scalar.Value, key, StringComparison.OrdinalIgnoreCase))
            {
                node = entry.Value;
                return true;
            }
        }
        return false;
    }

    private static string? GetString(YamlMappingNode mapping, string key)
    {
        if (TryGetNode(mapping, key, out var node) && node is YamlScalarNode scalar)
        {
            return scalar.Value;
        }
        return null;
    }

    private static string? GetStringOrSequence(YamlMappingNode mapping, string key)
    {
        if (TryGetNode(mapping, key, out var node))
        {
            if (node is YamlScalarNode scalar)
                return scalar.Value;

            if (node is YamlSequenceNode seq)
            {
                var list = new List<string>();
                foreach (var child in seq.Children)
                {
                    if (child is YamlScalarNode childScalar && !string.IsNullOrEmpty(childScalar.Value))
                    {
                        list.Add(childScalar.Value);
                    }
                }
                return list.Count > 0 ? string.Join(",", list) : null;
            }
        }
        return null;
    }

    private static int? GetInt(YamlMappingNode mapping, string key)
    {
        var str = GetString(mapping, key);
        return int.TryParse(str, out var v) ? v : null;
    }

    private static bool? GetBool(YamlMappingNode mapping, string key)
    {
        var str = GetString(mapping, key);
        if (bool.TryParse(str, out var v)) return v;
        if (string.Equals(str, "1", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(str, "0", StringComparison.OrdinalIgnoreCase)) return false;
        return null;
    }
}
