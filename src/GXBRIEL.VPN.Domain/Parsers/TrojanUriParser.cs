using System.Web;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Domain.Parsers;

public sealed class TrojanUriParser : IProxyUriParser
{
    public ProxyProtocol Protocol => ProxyProtocol.Trojan;
    public string SchemePrefix => "trojan://";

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
        if (!trimmed.StartsWith("trojan://", StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "URI must start with trojan:// protocol scheme.";
            return false;
        }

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
            var password = HttpUtility.UrlDecode(uri.UserInfo);
            if (string.IsNullOrWhiteSpace(password))
            {
                errorMessage = "Trojan password is missing in URI.";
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
                "none" => SecurityType.None,
                _ => SecurityType.Tls // Trojan defaults to TLS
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

            var flow = query["flow"] ?? query["security_flow"];
            var sni = query["sni"] ?? query["peer"] ?? query["serverName"] ?? query["host"];
            var fp = query["fp"] ?? query["fingerprint"];
            var pbk = query["pbk"] ?? query["publicKey"] ?? query["public_key"];
            var sid = query["sid"] ?? query["shortId"] ?? query["short_id"];
            var spx = query["spx"] ?? query["spiderX"] ?? query["spider_x"];
            var path = query["path"];
            var serviceName = query["serviceName"] ?? query["service_name"] ?? (transport == TransportType.Grpc ? query["path"] : null);
            var host = query["host"];
            var alpn = query["alpn"];
            var mode = query["mode"] ?? query["headerType"];
            var insecure = query["allowInsecure"] is "1" or "true" ||
                           query["allow_insecure"] is "1" or "true" ||
                           query["insecure"] is "1" or "true" ||
                           query["skip-cert-verify"] is "1" or "true";

            var proxyNode = new ProxyNode
            {
                Protocol = ProxyProtocol.Trojan,
                Address = address,
                Port = port,
                Password = password,
                Security = security,
                Transport = transport,
                Flow = flow,
                Sni = sni,
                FingerprintTls = fp,
                PublicKey = pbk,
                ShortId = sid,
                SpiderX = spx,
                Path = path,
                ServiceName = serviceName,
                Host = host,
                Alpn = alpn,
                HeaderType = mode,
                Insecure = insecure,
                Remark = remark,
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
            errorMessage = $"Failed to parse Trojan URI: {ex.Message}";
            return false;
        }
    }
}
