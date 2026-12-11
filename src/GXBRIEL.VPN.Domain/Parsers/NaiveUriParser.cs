using System.Web;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Domain.Parsers;

/// <summary>Parses NaiveProxy share links using naive+https and naive+quic schemes.</summary>
public sealed class NaiveUriParser : IProxyUriParser
{
    public ProxyProtocol Protocol => ProxyProtocol.Naive;
    public string SchemePrefix => "naive+https://";

    public bool CanParse(string rawUri) => !string.IsNullOrWhiteSpace(rawUri) &&
        (rawUri.Trim().TrimStart('\uFEFF').StartsWith("naive+https://", StringComparison.OrdinalIgnoreCase) ||
         rawUri.Trim().TrimStart('\uFEFF').StartsWith("naive+quic://", StringComparison.OrdinalIgnoreCase));

    bool IProxyUriParser.TryParse(string rawUri, out ProxyNode? node, out string? errorMessage) => TryParse(rawUri, out node, out errorMessage);

    public static bool TryParse(string rawUri, out ProxyNode? node, out string? errorMessage)
    {
        node = null;
        errorMessage = null;
        var trimmed = rawUri?.Trim().TrimStart('\uFEFF') ?? string.Empty;
        var isQuic = trimmed.StartsWith("naive+quic://", StringComparison.OrdinalIgnoreCase);
        var isHttps = trimmed.StartsWith("naive+https://", StringComparison.OrdinalIgnoreCase);
        if (!isQuic && !isHttps)
        {
            errorMessage = "URI must start with naive+https:// or naive+quic://.";
            return false;
        }

        try
        {
            var index = trimmed.IndexOf('#');
            var remark = index >= 0 ? HttpUtility.UrlDecode(trimmed[(index + 1)..]) ?? string.Empty : string.Empty;
            var source = index >= 0 ? trimmed[..index] : trimmed;
            var normalized = "https://" + source[(source.IndexOf("://", StringComparison.Ordinal) + 3)..];
            var uri = new Uri(normalized);
            var userInfo = HttpUtility.UrlDecode(uri.UserInfo);
            string? username = null;
            string? password = null;
            if (!string.IsNullOrWhiteSpace(userInfo))
            {
                var separator = userInfo.IndexOf(':');
                if (separator < 0)
                    password = userInfo;
                else
                {
                    username = userInfo[..separator];
                    password = userInfo[(separator + 1)..];
                }
            }

            var address = uri.IdnHost;
            var port = uri.Port > 0 ? uri.Port : 443;
            var query = HttpUtility.ParseQueryString(uri.Query);
            if (string.IsNullOrWhiteSpace(remark)) remark = $"{address}:{port}";
            var result = new ProxyNode
            {
                Protocol = ProxyProtocol.Naive,
                Address = address,
                Port = port,
                UserId = username,
                Password = password,
                Security = SecurityType.Tls,
                Transport = isQuic ? TransportType.Quic : TransportType.Tcp,
                Sni = query["sni"] ?? query["peer"] ?? address,
                Insecure = query["insecure"] is "1" or "true" || query["allowInsecure"] is "1" or "true",
                Remark = remark,
                SourceUri = trimmed,
                ParsedSuccessfully = true,
                IsRunnableByInstalledCore = true
            };
            result.UpdateFingerprint();
            node = result;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"Failed to parse NaiveProxy URI: {ex.Message}";
            return false;
        }
    }
}
