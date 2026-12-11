using System.Web;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Domain.Parsers;

/// <summary>Parses the legacy Hysteria v1 share-link format. hysteria:// is not Hysteria 2.</summary>
public sealed class HysteriaUriParser : IProxyUriParser
{
    public ProxyProtocol Protocol => ProxyProtocol.Hysteria;
    public string SchemePrefix => "hysteria://";

    public bool CanParse(string rawUri) => !string.IsNullOrWhiteSpace(rawUri) &&
        rawUri.Trim().TrimStart('\uFEFF').StartsWith(SchemePrefix, StringComparison.OrdinalIgnoreCase);

    bool IProxyUriParser.TryParse(string rawUri, out ProxyNode? node, out string? errorMessage) => TryParse(rawUri, out node, out errorMessage);

    public static bool TryParse(string rawUri, out ProxyNode? node, out string? errorMessage)
    {
        node = null;
        errorMessage = null;
        var trimmed = rawUri?.Trim().TrimStart('\uFEFF') ?? string.Empty;
        if (!trimmed.StartsWith("hysteria://", StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "URI must start with hysteria://.";
            return false;
        }

        try
        {
            var split = SplitRemark(trimmed, out var remark);
            var uri = new Uri(split);
            var query = HttpUtility.ParseQueryString(uri.Query);
            var protocol = query["protocol"] ?? "udp";
            var up = ParsePositiveInt(query["upmbps"] ?? query["up"]);
            var down = ParsePositiveInt(query["downmbps"] ?? query["down"]);
            if (up is null || down is null)
            {
                errorMessage = "Hysteria v1 URI must include positive upmbps and downmbps values.";
                return false;
            }

            var auth = query["auth"] ?? HttpUtility.UrlDecode(uri.UserInfo);
            var obfs = query["obfs"];
            var supportedObfs = string.IsNullOrWhiteSpace(obfs) || string.Equals(obfs, "xplus", StringComparison.OrdinalIgnoreCase);
            var supportedProtocol = string.Equals(protocol, "udp", StringComparison.OrdinalIgnoreCase);
            var address = uri.IdnHost;
            var port = uri.Port > 0 ? uri.Port : 0;
            if (string.IsNullOrWhiteSpace(address) || port is < 1 or > 65535)
            {
                errorMessage = "Hysteria v1 URI must contain a server host and a valid port.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(remark)) remark = $"{address}:{port}";
            var result = new ProxyNode
            {
                Protocol = ProxyProtocol.Hysteria,
                Address = address,
                Port = port,
                Password = string.IsNullOrWhiteSpace(auth) ? null : auth,
                Security = SecurityType.Tls,
                Transport = TransportType.Quic,
                Sni = query["peer"] ?? query["sni"],
                Alpn = query["alpn"],
                Insecure = query["insecure"] is "1" or "true",
                ObfsType = obfs,
                ObfsPassword = query["obfsParam"] ?? query["obfs-param"],
                UpMbps = up,
                DownMbps = down,
                Remark = remark,
                SourceUri = trimmed,
                ParsedSuccessfully = true,
                IsRunnableByInstalledCore = supportedProtocol && supportedObfs
            };
            result.UpdateFingerprint();
            node = result;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"Failed to parse Hysteria v1 URI: {ex.Message}";
            return false;
        }
    }

    private static string SplitRemark(string value, out string remark)
    {
        var index = value.IndexOf('#');
        remark = index >= 0 ? HttpUtility.UrlDecode(value[(index + 1)..]) ?? string.Empty : string.Empty;
        return index >= 0 ? value[..index] : value;
    }

    private static int? ParsePositiveInt(string? value) =>
        int.TryParse(value, out var parsed) && parsed > 0 ? parsed : null;
}
