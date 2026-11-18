using System.Text.Json;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Subscriptions.Parsers;

public sealed class SingBoxJsonDocumentParser : ISubscriptionDocumentParser
{
    private static readonly HashSet<string> NonProxyOutboundTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "direct", "block", "dns", "selector", "urltest"
    };

    public SubscriptionFormat Format => SubscriptionFormat.SingBoxJson;

    public bool CanParse(string rawContent, SubscriptionFormat detectedFormat)
    {
        return detectedFormat == SubscriptionFormat.SingBoxJson;
    }

    public SubscriptionParseResult Parse(string rawContent, string? defaultSubscriptionName = null)
    {
        var result = new SubscriptionParseResult
        {
            Format = SubscriptionFormat.SingBoxJson
        };

        if (string.IsNullOrWhiteSpace(rawContent))
        {
            result.Warnings.Add("Empty sing-box JSON content.");
            return result;
        }

        var content = rawContent.Trim().TrimStart('\uFEFF');

        try
        {
            using var doc = JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = 64, AllowTrailingCommas = true });
            var root = doc.RootElement;

            if (root.TryGetProperty("nodes", out var gxNodes) && gxNodes.ValueKind == JsonValueKind.Array)
            {
                return ParseGxbrielNodes(gxNodes, result, defaultSubscriptionName);
            }

            if (!root.TryGetProperty("outbounds", out var outbounds) || outbounds.ValueKind != JsonValueKind.Array)
            {
                result.Warnings.Add("JSON document does not contain a supported 'outbounds' or 'nodes' array.");
                return result;
            }

            result.TotalEntries = outbounds.GetArrayLength();
            result.TotalLines = outbounds.GetArrayLength();

            var seenFingerprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var elem in outbounds.EnumerateArray())
            {
                if (elem.ValueKind != JsonValueKind.Object)
                {
                    result.InvalidCount++;
                    result.FailedCount++;
                    continue;
                }

                if (!elem.TryGetProperty("type", out var typeProp) || typeProp.ValueKind != JsonValueKind.String)
                {
                    result.InvalidCount++;
                    result.FailedCount++;
                    continue;
                }

                var type = typeProp.GetString()?.ToLowerInvariant() ?? string.Empty;

                if (NonProxyOutboundTypes.Contains(type))
                {
                    result.SkippedCount++;
                    continue;
                }

                var parsedNode = ParseSingBoxOutbound(elem, type, result);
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
            result.Warnings.Add($"Failed to parse sing-box JSON: {ex.Message}");
            return result;
        }
    }

    private static SubscriptionParseResult ParseGxbrielNodes(JsonElement nodes, SubscriptionParseResult result, string? defaultSubscriptionName)
    {
        result.TotalEntries = nodes.GetArrayLength();
        result.TotalLines = nodes.GetArrayLength();

        var seenFingerprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var elem in nodes.EnumerateArray())
        {
            if (elem.ValueKind != JsonValueKind.Object)
            {
                result.InvalidCount++;
                result.FailedCount++;
                continue;
            }

            var parsedNode = ParseGxbrielNode(elem, defaultSubscriptionName);
            if (parsedNode == null)
            {
                result.InvalidCount++;
                result.FailedCount++;
                continue;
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

        return result;
    }

    private static ProxyNode? ParseGxbrielNode(JsonElement obj, string? defaultSubscriptionName)
    {
        var address = GetString(obj, "address") ?? GetString(obj, "Address");
        var port = GetInt(obj, "port") ?? GetInt(obj, "Port") ?? 443;
        if (string.IsNullOrWhiteSpace(address))
            return null;

        var node = new ProxyNode
        {
            Protocol = GetEnum(obj, "protocol", ProxyProtocol.Vless),
            Address = address,
            Port = port,
            UserId = GetString(obj, "userId") ?? GetString(obj, "uuid") ?? GetString(obj, "UserId"),
            Password = GetString(obj, "password") ?? GetString(obj, "Password"),
            Security = GetEnum(obj, "security", SecurityType.None),
            Flow = GetString(obj, "flow") ?? GetString(obj, "Flow"),
            Transport = GetEnum(obj, "transport", TransportType.Tcp),
            Host = GetString(obj, "host") ?? GetString(obj, "Host"),
            Sni = GetString(obj, "sni") ?? GetString(obj, "Sni"),
            FingerprintTls = GetString(obj, "fingerprintTls") ?? GetString(obj, "fp") ?? GetString(obj, "FingerprintTls"),
            PublicKey = GetString(obj, "publicKey") ?? GetString(obj, "pbk") ?? GetString(obj, "PublicKey"),
            ShortId = GetString(obj, "shortId") ?? GetString(obj, "sid") ?? GetString(obj, "ShortId"),
            SpiderX = GetString(obj, "spiderX") ?? GetString(obj, "spx") ?? GetString(obj, "SpiderX"),
            Path = GetString(obj, "path") ?? GetString(obj, "Path"),
            ServiceName = GetString(obj, "serviceName") ?? GetString(obj, "ServiceName"),
            Alpn = GetString(obj, "alpn") ?? GetString(obj, "Alpn"),
            AlterId = GetInt(obj, "alterId") ?? GetInt(obj, "AlterId") ?? 0,
            SsMethod = GetString(obj, "ssMethod") ?? GetString(obj, "method") ?? GetString(obj, "SsMethod"),
            Plugin = GetString(obj, "plugin") ?? GetString(obj, "Plugin"),
            PluginOpts = GetString(obj, "pluginOpts") ?? GetString(obj, "PluginOpts"),
            ObfsType = GetString(obj, "obfsType") ?? GetString(obj, "ObfsType"),
            ObfsPassword = GetString(obj, "obfsPassword") ?? GetString(obj, "ObfsPassword"),
            HeaderType = GetString(obj, "headerType") ?? GetString(obj, "HeaderType"),
            CongestionControl = GetString(obj, "congestionControl") ?? GetString(obj, "CongestionControl"),
            UdpRelayMode = GetString(obj, "udpRelayMode") ?? GetString(obj, "UdpRelayMode"),
            Insecure = GetBool(obj, "insecure") ?? GetBool(obj, "Insecure") ?? false,
            Ports = GetString(obj, "ports") ?? GetString(obj, "Ports"),
            HopInterval = GetInt(obj, "hopInterval") ?? GetInt(obj, "HopInterval"),
            UpMbps = GetInt(obj, "upMbps") ?? GetInt(obj, "UpMbps"),
            DownMbps = GetInt(obj, "downMbps") ?? GetInt(obj, "DownMbps"),
            Remark = GetString(obj, "remark") ?? GetString(obj, "displayName") ?? GetString(obj, "Remark") ?? defaultSubscriptionName ?? string.Empty,
            CustomRemark = GetString(obj, "customRemark") ?? GetString(obj, "CustomRemark"),
            CountryCode = GetString(obj, "countryCode") ?? GetString(obj, "CountryCode") ?? "XX",
            SourceUri = GetString(obj, "sourceUri") ?? GetString(obj, "SourceUri"),
            ParsedSuccessfully = true,
            IsRunnableByInstalledCore = true,
            IsManual = true,
            IsFavorite = GetBool(obj, "isFavorite") ?? GetBool(obj, "IsFavorite") ?? false,
            IsExcluded = GetBool(obj, "isExcluded") ?? GetBool(obj, "IsExcluded") ?? false
        };

        node.UpdateFingerprint();
        return node;
    }

    private static ProxyNode? ParseSingBoxOutbound(JsonElement obj, string type, SubscriptionParseResult result)
    {
        var tag = GetString(obj, "tag") ?? string.Empty;
        var server = GetString(obj, "server");
        var port = GetInt(obj, "server_port") ?? 443;

        if (string.IsNullOrWhiteSpace(server))
        {
            result.InvalidCount++;
            result.FailedCount++;
            return null;
        }

        switch (type)
        {
            case "vless":
                return ParseVless(obj, tag, server, port);

            case "vmess":
                return ParseVmess(obj, tag, server, port);

            case "trojan":
                return ParseTrojan(obj, tag, server, port);

            case "shadowsocks":
                return ParseShadowsocks(obj, tag, server, port);

            case "hysteria2":
                return ParseHysteria2(obj, tag, server, port);

            case "tuic":
                return ParseTuic(obj, tag, server, port);

            default:
                result.UnsupportedEntries.Add($"Unsupported sing-box outbound type: {type}");
                result.SkippedCount++;
                return null;
        }
    }

    private static ProxyNode ParseVless(JsonElement obj, string tag, string server, int port)
    {
        var uuid = GetString(obj, "uuid") ?? string.Empty;
        var flow = GetString(obj, "flow");

        // Transport
        var transport = TransportType.Tcp;
        string? path = null;
        string? host = null;
        string? serviceName = null;
        string? mode = null;

        if (obj.TryGetProperty("transport", out var transElem) && transElem.ValueKind == JsonValueKind.Object)
        {
            var transType = GetString(transElem, "type")?.ToLowerInvariant();
            transport = transType switch
            {
                "ws" => TransportType.Ws,
                "grpc" => TransportType.Grpc,
                "xhttp" => TransportType.Xhttp,
                "http" => TransportType.HttpUpgrade,
                "httpupgrade" => TransportType.HttpUpgrade,
                _ => TransportType.Tcp
            };

            path = GetString(transElem, "path");
            host = GetString(transElem, "host") ?? GetHeaderHost(transElem);
            serviceName = GetString(transElem, "service_name");
            mode = GetString(transElem, "mode");
        }

        // TLS
        var security = SecurityType.None;
        string? sni = null;
        string? alpn = null;
        string? publicKey = null;
        string? shortId = null;
        string? spiderX = null;
        string? clientFp = null;
        var insecure = false;

        if (obj.TryGetProperty("tls", out var tlsElem) && tlsElem.ValueKind == JsonValueKind.Object)
        {
            var tlsEnabled = GetBool(tlsElem, "enabled") ?? true;
            if (tlsEnabled)
            {
                security = SecurityType.Tls;
                sni = GetString(tlsElem, "server_name");
                insecure = GetBool(tlsElem, "insecure") ?? false;
                clientFp = GetClientFingerprint(tlsElem);
                alpn = GetStringOrArray(tlsElem, "alpn");

                if (tlsElem.TryGetProperty("reality", out var realityElem) && realityElem.ValueKind == JsonValueKind.Object)
                {
                    var realityEnabled = GetBool(realityElem, "enabled") ?? true;
                    if (realityEnabled)
                    {
                        security = SecurityType.Reality;
                        publicKey = GetString(realityElem, "public_key");
                        shortId = GetString(realityElem, "short_id");
                        spiderX = GetString(realityElem, "spider_x");
                    }
                }
            }
        }

        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vless,
            Address = server,
            Port = port,
            UserId = uuid,
            Flow = flow,
            Transport = transport,
            Security = security,
            Sni = sni,
            Alpn = alpn,
            PublicKey = publicKey,
            ShortId = shortId,
            SpiderX = spiderX,
            FingerprintTls = clientFp,
            Path = path,
            Host = host,
            ServiceName = serviceName,
            HeaderType = mode,
            Insecure = insecure,
            Remark = tag,
            ParsedSuccessfully = true,
            IsRunnableByInstalledCore = true
        };

        node.UpdateFingerprint();
        return node;
    }

    private static ProxyNode ParseVmess(JsonElement obj, string tag, string server, int port)
    {
        var uuid = GetString(obj, "uuid") ?? string.Empty;
        var securityStr = GetString(obj, "security") ?? "auto";
        var alterId = GetInt(obj, "alter_id") ?? GetInt(obj, "alterId") ?? 0;

        var transport = TransportType.Tcp;
        string? path = null;
        string? host = null;
        string? serviceName = null;
        string? mode = null;

        if (obj.TryGetProperty("transport", out var transElem) && transElem.ValueKind == JsonValueKind.Object)
        {
            var transType = GetString(transElem, "type")?.ToLowerInvariant();
            transport = transType switch
            {
                "ws" => TransportType.Ws,
                "grpc" => TransportType.Grpc,
                "xhttp" => TransportType.Xhttp,
                "http" => TransportType.HttpUpgrade,
                "httpupgrade" => TransportType.HttpUpgrade,
                _ => TransportType.Tcp
            };
            path = GetString(transElem, "path");
            host = GetString(transElem, "host") ?? GetHeaderHost(transElem);
            serviceName = GetString(transElem, "service_name");
            mode = GetString(transElem, "mode");
        }

        var security = SecurityType.None;
        string? sni = null;
        string? alpn = null;
        string? clientFp = null;
        var insecure = false;

        if (obj.TryGetProperty("tls", out var tlsElem) && tlsElem.ValueKind == JsonValueKind.Object)
        {
            var tlsEnabled = GetBool(tlsElem, "enabled") ?? true;
            if (tlsEnabled)
            {
                security = SecurityType.Tls;
                sni = GetString(tlsElem, "server_name");
                insecure = GetBool(tlsElem, "insecure") ?? false;
                alpn = GetStringOrArray(tlsElem, "alpn");
                clientFp = GetClientFingerprint(tlsElem);
            }
        }

        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vmess,
            Address = server,
            Port = port,
            UserId = uuid,
            AlterId = alterId,
            Transport = transport,
            Security = security,
            Sni = sni,
            Alpn = alpn,
            FingerprintTls = clientFp,
            Path = path,
            Host = host,
            ServiceName = serviceName,
            HeaderType = mode,
            Insecure = insecure,
            Remark = tag,
            ParsedSuccessfully = true,
            IsRunnableByInstalledCore = true
        };

        node.UpdateFingerprint();
        return node;
    }

    private static ProxyNode ParseTrojan(JsonElement obj, string tag, string server, int port)
    {
        var password = GetString(obj, "password") ?? string.Empty;

        var transport = TransportType.Tcp;
        string? path = null;
        string? host = null;
        string? serviceName = null;
        string? mode = null;
        if (obj.TryGetProperty("transport", out var transElem) && transElem.ValueKind == JsonValueKind.Object)
        {
            var transType = GetString(transElem, "type")?.ToLowerInvariant();
            transport = transType switch
            {
                "ws" => TransportType.Ws,
                "grpc" => TransportType.Grpc,
                "xhttp" => TransportType.Xhttp,
                "http" => TransportType.HttpUpgrade,
                "httpupgrade" => TransportType.HttpUpgrade,
                _ => TransportType.Tcp
            };
            path = GetString(transElem, "path");
            host = GetString(transElem, "host") ?? GetHeaderHost(transElem);
            serviceName = GetString(transElem, "service_name");
            mode = GetString(transElem, "mode");
        }

        string? sni = null;
        string? alpn = null;
        string? clientFp = null;
        var insecure = false;

        if (obj.TryGetProperty("tls", out var tlsElem) && tlsElem.ValueKind == JsonValueKind.Object)
        {
            sni = GetString(tlsElem, "server_name");
            insecure = GetBool(tlsElem, "insecure") ?? false;
            alpn = GetStringOrArray(tlsElem, "alpn");
            clientFp = GetClientFingerprint(tlsElem);
        }

        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Trojan,
            Address = server,
            Port = port,
            Password = password,
            Transport = transport,
            Security = SecurityType.Tls,
            Sni = sni,
            Alpn = alpn,
            FingerprintTls = clientFp,
            Insecure = insecure,
            Path = path,
            Host = host,
            ServiceName = serviceName,
            HeaderType = mode,
            Remark = tag,
            ParsedSuccessfully = true,
            IsRunnableByInstalledCore = true
        };

        node.UpdateFingerprint();
        return node;
    }

    private static ProxyNode ParseShadowsocks(JsonElement obj, string tag, string server, int port)
    {
        var method = GetString(obj, "method") ?? string.Empty;
        var password = GetString(obj, "password") ?? string.Empty;
        var plugin = GetString(obj, "plugin");

        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Shadowsocks,
            Address = server,
            Port = port,
            SsMethod = method,
            Password = password,
            Plugin = plugin,
            Transport = TransportType.Tcp,
            Security = SecurityType.None,
            Remark = tag,
            ParsedSuccessfully = true,
            IsRunnableByInstalledCore = true
        };

        node.UpdateFingerprint();
        return node;
    }

    private static ProxyNode ParseHysteria2(JsonElement obj, string tag, string server, int port)
    {
        var password = GetString(obj, "password") ?? string.Empty;
        var up = GetInt(obj, "up_mbps");
        var down = GetInt(obj, "down_mbps");

        string? sni = null;
        var insecure = false;
        string? alpn = null;

        if (obj.TryGetProperty("tls", out var tlsElem) && tlsElem.ValueKind == JsonValueKind.Object)
        {
            sni = GetString(tlsElem, "server_name");
            insecure = GetBool(tlsElem, "insecure") ?? false;
            alpn = GetStringOrArray(tlsElem, "alpn");
        }

        string? obfsType = null;
        string? obfsPassword = null;
        if (obj.TryGetProperty("obfs", out var obfsElem) && obfsElem.ValueKind == JsonValueKind.Object)
        {
            obfsType = GetString(obfsElem, "type");
            obfsPassword = GetString(obfsElem, "password");
        }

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
            Alpn = alpn,
            ObfsType = obfsType,
            ObfsPassword = obfsPassword,
            UpMbps = up,
            DownMbps = down,
            Remark = tag,
            ParsedSuccessfully = true,
            IsRunnableByInstalledCore = true
        };

        node.UpdateFingerprint();
        return node;
    }

    private static ProxyNode ParseTuic(JsonElement obj, string tag, string server, int port)
    {
        var uuid = GetString(obj, "uuid") ?? string.Empty;
        var password = GetString(obj, "password") ?? string.Empty;
        var congestion = GetString(obj, "congestion_control") ?? "bbr";
        var udpRelay = GetString(obj, "udp_relay_mode") ?? "native";

        string? sni = null;
        var insecure = false;
        string? alpn = null;

        if (obj.TryGetProperty("tls", out var tlsElem) && tlsElem.ValueKind == JsonValueKind.Object)
        {
            sni = GetString(tlsElem, "server_name");
            insecure = GetBool(tlsElem, "insecure") ?? false;
            alpn = GetStringOrArray(tlsElem, "alpn");
        }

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
            Insecure = insecure,
            Alpn = alpn,
            CongestionControl = congestion,
            UdpRelayMode = udpRelay,
            Remark = tag,
            ParsedSuccessfully = true,
            IsRunnableByInstalledCore = true
        };

        node.UpdateFingerprint();
        return node;
    }

    private static string? GetString(JsonElement obj, string prop)
    {
        if (obj.TryGetProperty(prop, out var val))
        {
            if (val.ValueKind == JsonValueKind.String)
                return val.GetString();
            if (val.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                return val.ToString();
        }
        return null;
    }

    private static string? GetStringOrArray(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var val))
            return null;

        if (val.ValueKind == JsonValueKind.String)
            return val.GetString();

        if (val.ValueKind == JsonValueKind.Array)
        {
            var list = new List<string>();
            foreach (var item in val.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var s = item.GetString();
                    if (!string.IsNullOrEmpty(s)) list.Add(s);
                }
            }
            return list.Count > 0 ? string.Join(",", list) : null;
        }

        return null;
    }

    private static string? GetClientFingerprint(JsonElement tlsElem)
    {
        if (tlsElem.TryGetProperty("utls", out var utlsElem))
        {
            if (utlsElem.ValueKind == JsonValueKind.Object)
            {
                return GetString(utlsElem, "fingerprint");
            }
            if (utlsElem.ValueKind == JsonValueKind.String)
            {
                return utlsElem.GetString();
            }
        }
        return GetString(tlsElem, "client_fingerprint");
    }

    private static string? GetHeaderHost(JsonElement transportElem)
    {
        if (!transportElem.TryGetProperty("headers", out var headers) || headers.ValueKind != JsonValueKind.Object)
            return null;

        return GetString(headers, "Host") ?? GetString(headers, "host");
    }

    private static int? GetInt(JsonElement obj, string prop)
    {
        if (obj.TryGetProperty(prop, out var val))
        {
            if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out var num))
                return num;
            if (val.ValueKind == JsonValueKind.String && int.TryParse(val.GetString(), out var parsed))
                return parsed;
        }
        return null;
    }

    private static bool? GetBool(JsonElement obj, string prop)
    {
        if (obj.TryGetProperty(prop, out var val))
        {
            if (val.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return val.GetBoolean();
            if (val.ValueKind == JsonValueKind.String && bool.TryParse(val.GetString(), out var parsed))
                return parsed;
        }
        return null;
    }

    private static TEnum GetEnum<TEnum>(JsonElement obj, string prop, TEnum fallback)
        where TEnum : struct, Enum
    {
        var raw = GetString(obj, prop) ?? GetString(obj, char.ToUpperInvariant(prop[0]) + prop[1..]);
        return Enum.TryParse<TEnum>(raw, ignoreCase: true, out var parsed) ? parsed : fallback;
    }
}
