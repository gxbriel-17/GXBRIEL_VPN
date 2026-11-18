using System.Web;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Domain.Parsers;

public sealed class TuicUriParser : IProxyUriParser
{
    public ProxyProtocol Protocol => ProxyProtocol.Tuic;
    public string SchemePrefix => "tuic://";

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
        if (!trimmed.StartsWith("tuic://", StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "URI must start with tuic:// protocol scheme.";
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
            var userInfo = HttpUtility.UrlDecode(uri.UserInfo);
            string? uuid = null;
            string? password = null;

            if (!string.IsNullOrEmpty(userInfo))
            {
                var parts = userInfo.Split(':', 2);
                uuid = parts[0];
                if (parts.Length > 1)
                {
                    password = parts[1];
                }
            }

            if (string.IsNullOrWhiteSpace(uuid))
            {
                errorMessage = "TUIC UUID is missing in URI.";
                return false;
            }

            var address = uri.IdnHost;
            var port = uri.Port > 0 ? uri.Port : 443;
            if (string.IsNullOrWhiteSpace(remark))
            {
                remark = $"{address}:{port}";
            }

            var query = HttpUtility.ParseQueryString(uri.Query);

            if (string.IsNullOrEmpty(password) && !string.IsNullOrEmpty(query["password"]))
            {
                password = query["password"];
            }

            var sni = query["sni"] ?? query["peer"] ?? query["serverName"] ?? query["host"];
            var alpn = query["alpn"];
            var congestion = query["congestion_control"] ?? query["congestion-control"] ?? query["congestion"] ?? query["cc"] ?? "bbr";
            var udpRelay = query["udp_relay_mode"] ?? query["udp-relay-mode"] ?? query["udp_relay"] ?? query["udp-relay"] ?? "native";
            var allowInsecure = query["allow_insecure"] is "1" or "true" ||
                                query["allowInsecure"] is "1" or "true" ||
                                query["insecure"] is "1" or "true" ||
                                query["skip-cert-verify"] is "1" or "true";

            var proxyNode = new ProxyNode
            {
                Protocol = ProxyProtocol.Tuic,
                Address = address,
                Port = port,
                UserId = uuid,
                Password = password,
                Security = SecurityType.Tls,
                Transport = TransportType.Quic,
                Sni = sni,
                Alpn = alpn,
                CongestionControl = congestion,
                UdpRelayMode = udpRelay,
                Insecure = allowInsecure,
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
            errorMessage = $"Failed to parse TUIC URI: {ex.Message}";
            return false;
        }
    }
}
