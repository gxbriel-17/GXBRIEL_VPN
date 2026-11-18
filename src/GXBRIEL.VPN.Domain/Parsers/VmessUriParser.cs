using System.Text;
using System.Text.Json;
using System.Web;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Domain.Parsers;

public sealed class VmessUriParser : IProxyUriParser
{
    public ProxyProtocol Protocol => ProxyProtocol.Vmess;
    public string SchemePrefix => "vmess://";

    public bool CanParse(string rawUri)
    {
        return !string.IsNullOrWhiteSpace(rawUri) &&
               rawUri.Trim().TrimStart('\uFEFF').StartsWith(SchemePrefix, StringComparison.OrdinalIgnoreCase);
    }

    bool IProxyUriParser.TryParse(string rawUri, out ProxyNode? node, out string? errorMessage)
    {
        return TryParse(rawUri, out node, out errorMessage);
    }

    public static bool TryParse(string rawUri, out ProxyNode? node, out string? errorMessage)
    {
        node = null;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(rawUri))
        {
            errorMessage = "URI string is empty.";
            return false;
        }

        var trimmed = rawUri.Trim().TrimStart('\uFEFF');
        if (!trimmed.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "URI must start with vmess:// protocol scheme.";
            return false;
        }

        // v2rayN parity: check if standard URI format (contains '@') e.g. vmess://uuid@host:port?query#remark
        if (trimmed["vmess://".Length..].Contains('@'))
        {
            return TryParseStandardVmess(trimmed, out node, out errorMessage);
        }

        try
        {
            var base64Part = trimmed["vmess://".Length..].Trim();
            if (string.IsNullOrWhiteSpace(base64Part))
            {
                errorMessage = "VMess base64 payload is empty.";
                return false;
            }

            var jsonBytes = DecodeBase64Url(base64Part);
            if (jsonBytes == null || jsonBytes.Length == 0)
            {
                errorMessage = "Invalid VMess base64 encoding.";
                return false;
            }

            var jsonString = Encoding.UTF8.GetString(jsonBytes);
            using var doc = JsonDocument.Parse(jsonString);
            var root = doc.RootElement;

            var address = GetStringProperty(root, "add") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(address))
            {
                errorMessage = "VMess server address ('add') is missing.";
                return false;
            }

            var port = GetIntProperty(root, "port", 443);
            var id = GetStringProperty(root, "id");
            if (string.IsNullOrWhiteSpace(id))
            {
                errorMessage = "VMess user ID ('id') is missing.";
                return false;
            }

            var remark = GetStringProperty(root, "ps");
            if (string.IsNullOrWhiteSpace(remark))
            {
                remark = $"{address}:{port}";
            }

            var netStr = (GetStringProperty(root, "net") ?? "tcp").ToLowerInvariant();
            var transport = netStr switch
            {
                "ws" => TransportType.Ws,
                "grpc" => TransportType.Grpc,
                "xhttp" => TransportType.Xhttp,
                "httpupgrade" => TransportType.HttpUpgrade,
                "kcp" => TransportType.Kcp,
                "quic" => TransportType.Quic,
                _ => TransportType.Tcp
            };

            var tlsStr = (GetStringProperty(root, "tls") ?? string.Empty).ToLowerInvariant();
            var security = tlsStr switch
            {
                "tls" => SecurityType.Tls,
                "reality" => SecurityType.Reality,
                _ => SecurityType.None
            };

            var host = GetStringProperty(root, "host");
            var path = GetStringProperty(root, "path");
            var sni = GetStringProperty(root, "sni") ?? host;
            var alpn = GetStringProperty(root, "alpn");
            var fp = GetStringProperty(root, "fp");
            var scy = GetStringProperty(root, "scy");
            var alterId = GetIntProperty(root, "aid", 0);
            var headerType = GetStringProperty(root, "type");
            if (string.Equals(headerType, "none", StringComparison.OrdinalIgnoreCase))
            {
                headerType = null;
            }

            var insecure = GetBoolProperty(root, "allowInsecure")
                || GetBoolProperty(root, "insecure")
                || GetBoolProperty(root, "skip-cert-verify");

            var serviceName = GetStringProperty(root, "serviceName") ?? GetStringProperty(root, "service_name") ?? (transport == TransportType.Grpc ? path : null);

            var proxyNode = new ProxyNode
            {
                Protocol = ProxyProtocol.Vmess,
                Address = address,
                Port = port,
                UserId = id,
                Security = security,
                Transport = transport,
                Host = host,
                Path = path,
                ServiceName = serviceName,
                Sni = sni,
                Alpn = alpn,
                FingerprintTls = fp,
                AlterId = alterId,
                HeaderType = headerType,
                Insecure = insecure,
                Remark = remark,
                SsMethod = scy,
                SourceUri = trimmed,
                ParsedSuccessfully = true,
                IsRunnableByInstalledCore = true
            };

            proxyNode.UpdateFingerprint();
            node = proxyNode;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"Failed to parse VMess URI: {ex.Message}";
            return false;
        }
    }

    private static byte[]? DecodeBase64Url(string base64)
    {
        try
        {
            var clean = base64.Trim().Replace('-', '+').Replace('_', '/');
            var remainder = clean.Length % 4;
            if (remainder == 2) clean += "==";
            else if (remainder == 3) clean += "=";
            else if (remainder == 1) return null;

            return Convert.FromBase64String(clean);
        }
        catch
        {
            return null;
        }
    }

    private static string? GetStringProperty(JsonElement element, string propertyName)
    {
        if (element.TryGetProperty(propertyName, out var prop))
        {
            if (prop.ValueKind == JsonValueKind.String)
                return prop.GetString();
            if (prop.ValueKind == JsonValueKind.Number)
                return prop.GetRawText();
        }
        return null;
    }

    private static int GetIntProperty(JsonElement element, string propertyName, int defaultValue)
    {
        if (element.TryGetProperty(propertyName, out var prop))
        {
            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var val))
                return val;
            if (prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), out var parsed))
                return parsed;
        }
        return defaultValue;
    }

    private static bool GetBoolProperty(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var prop))
            return false;

        return prop.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => prop.TryGetInt32(out var val) && val != 0,
            JsonValueKind.String => prop.GetString() is { } s &&
                                    (s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1"),
            _ => false
        };
    }

    private static bool TryParseStandardVmess(string trimmed, out ProxyNode? node, out string? errorMessage)
    {
        node = null;
        errorMessage = null;

        try
        {
            var remark = string.Empty;
            var workingUri = trimmed;
            var hashIdx = workingUri.IndexOf('#');
            if (hashIdx >= 0)
            {
                remark = HttpUtility.UrlDecode(workingUri[(hashIdx + 1)..]);
                workingUri = workingUri[..hashIdx];
            }

            var uri = new Uri(workingUri);
            var userInfo = HttpUtility.UrlDecode(uri.UserInfo);
            if (string.IsNullOrWhiteSpace(userInfo))
            {
                errorMessage = "VMess UUID is missing in URI.";
                return false;
            }

            var address = uri.IdnHost;
            var port = uri.Port > 0 ? uri.Port : 443;
            if (string.IsNullOrWhiteSpace(remark))
            {
                remark = $"{address}:{port}";
            }

            var query = HttpUtility.ParseQueryString(uri.Query);

            var securityStr = query["security"]?.ToLowerInvariant();
            var security = securityStr switch
            {
                "reality" => SecurityType.Reality,
                "tls" => SecurityType.Tls,
                _ => SecurityType.None
            };

            var typeStr = (query["type"] ?? query["net"])?.ToLowerInvariant();
            var transport = typeStr switch
            {
                "ws" => TransportType.Ws,
                "grpc" => TransportType.Grpc,
                "xhttp" => TransportType.Xhttp,
                "httpupgrade" => TransportType.HttpUpgrade,
                "kcp" => TransportType.Kcp,
                "quic" => TransportType.Quic,
                _ => TransportType.Tcp
            };

            var sni = query["sni"] ?? query["peer"] ?? query["serverName"] ?? query["host"];
            var fp = query["fp"] ?? query["fingerprint"];
            var path = query["path"];
            var serviceName = query["serviceName"] ?? query["service_name"] ?? (transport == TransportType.Grpc ? query["path"] : null);
            var host = query["host"];
            var alpn = query["alpn"];
            var mode = query["mode"] ?? query["headerType"];
            var scy = query["scy"] ?? query["security_method"] ?? "auto";
            var alterId = int.TryParse(query["aid"] ?? query["alterId"], out var aid) ? aid : 0;
            var insecure = query["allowInsecure"] is "1" or "true" ||
                           query["allow_insecure"] is "1" or "true" ||
                           query["insecure"] is "1" or "true" ||
                           query["skip-cert-verify"] is "1" or "true";

            var proxyNode = new ProxyNode
            {
                Protocol = ProxyProtocol.Vmess,
                Address = address,
                Port = port,
                UserId = userInfo,
                Security = security,
                Transport = transport,
                Host = host,
                Path = path,
                ServiceName = serviceName,
                Sni = sni,
                Alpn = alpn,
                FingerprintTls = fp,
                AlterId = alterId,
                HeaderType = mode,
                Insecure = insecure,
                Remark = remark,
                SsMethod = scy,
                SourceUri = trimmed,
                ParsedSuccessfully = true,
                IsRunnableByInstalledCore = true
            };

            proxyNode.UpdateFingerprint();
            node = proxyNode;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"Failed to parse standard VMess URI: {ex.Message}";
            return false;
        }
    }
}
