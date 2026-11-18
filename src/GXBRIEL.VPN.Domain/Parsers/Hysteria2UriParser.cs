using System.Web;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Domain.Parsers;

public sealed class Hysteria2UriParser : IProxyUriParser
{
    public ProxyProtocol Protocol => ProxyProtocol.Hysteria2;
    public string SchemePrefix => "hy2://";

    public bool CanParse(string rawUri)
    {
        if (string.IsNullOrWhiteSpace(rawUri)) return false;
        var trimmed = rawUri.Trim().TrimStart('\uFEFF');
        return trimmed.StartsWith("hy2://", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("hysteria2://", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("hysteria://", StringComparison.OrdinalIgnoreCase);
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
        var isHy2 = trimmed.StartsWith("hy2://", StringComparison.OrdinalIgnoreCase);
        var isHysteria2 = trimmed.StartsWith("hysteria2://", StringComparison.OrdinalIgnoreCase);
        var isHysteria = trimmed.StartsWith("hysteria://", StringComparison.OrdinalIgnoreCase);

        if (!isHy2 && !isHysteria2 && !isHysteria)
        {
            errorMessage = "URI must start with hy2://, hysteria2:// or hysteria:// protocol scheme.";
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

            // Normalize to standard uri schema for System.Uri parsing if necessary
            var parseUriString = workingUri.StartsWith("hysteria2://", StringComparison.OrdinalIgnoreCase)
                ? "hy2://" + workingUri["hysteria2://".Length..]
                : (workingUri.StartsWith("hysteria://", StringComparison.OrdinalIgnoreCase)
                    ? "hy2://" + workingUri["hysteria://".Length..]
                    : workingUri);

            var uri = new Uri(parseUriString);

            var password = HttpUtility.UrlDecode(uri.UserInfo);
            if (string.IsNullOrWhiteSpace(password))
            {
                errorMessage = "Hysteria2 password (auth) is missing in URI.";
                return false;
            }
            var address = uri.IdnHost;
            var port = uri.Port > 0 ? uri.Port : 443;
            if (string.IsNullOrWhiteSpace(remark))
            {
                remark = $"{address}:{port}";
            }

            var query = HttpUtility.ParseQueryString(uri.Query);

            var sni = query["sni"] ?? query["peer"] ?? query["serverName"] ?? query["host"];
            var pinSha256 = query["pinSHA256"] ?? query["pin_sha256"] ?? query["pin-sha256"];
            var insecure = query["insecure"] is "1" or "true" ||
                           query["allowInsecure"] is "1" or "true" ||
                           query["allow_insecure"] is "1" or "true" ||
                           query["skip-cert-verify"] is "1" or "true" ||
                           !string.IsNullOrWhiteSpace(pinSha256);
            var alpn = query["alpn"];
            var obfsPassword = query["obfs-password"] ?? query["obfs_password"] ?? query["obfs-param"] ?? query["obfspassword"] ?? query["obfs_param"];
            var obfs = query["obfs"];
            if (string.IsNullOrWhiteSpace(obfs) && !string.IsNullOrWhiteSpace(obfsPassword))
            {
                obfs = "salamander";
            }
            var mport = query["mport"] ?? query["ports"];
            var upmbpsStr = query["upmbps"] ?? query["up"];
            var downmbpsStr = query["downmbps"] ?? query["down"];

            int? upMbps = int.TryParse(upmbpsStr, out var u) ? u : null;
            int? downMbps = int.TryParse(downmbpsStr, out var d) ? d : null;

            var proxyNode = new ProxyNode
            {
                Protocol = ProxyProtocol.Hysteria2,
                Address = address,
                Port = port,
                Password = password,
                Security = SecurityType.Tls,
                Transport = TransportType.Quic,
                Sni = sni,
                Alpn = alpn,
                Insecure = insecure,
                ObfsType = obfs,
                ObfsPassword = obfsPassword,
                Ports = mport,
                UpMbps = upMbps,
                DownMbps = downMbps,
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
            errorMessage = $"Failed to parse Hysteria2 URI: {ex.Message}";
            return false;
        }
    }
}
