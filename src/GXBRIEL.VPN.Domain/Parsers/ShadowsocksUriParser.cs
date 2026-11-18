using System.Text;
using System.Web;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Domain.Parsers;

public sealed class ShadowsocksUriParser : IProxyUriParser
{
    public ProxyProtocol Protocol => ProxyProtocol.Shadowsocks;
    public string SchemePrefix => "ss://";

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
        if (!trimmed.StartsWith("ss://", StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "URI must start with ss:// protocol scheme.";
            return false;
        }

        try
        {
            var withoutScheme = trimmed["ss://".Length..];
            var remark = string.Empty;
            var hashIdx = withoutScheme.IndexOf('#');
            if (hashIdx >= 0)
            {
                remark = HttpUtility.UrlDecode(withoutScheme[(hashIdx + 1)..]);
                withoutScheme = withoutScheme[..hashIdx];
            }

            string method;
            string password;
            string address;
            int port;
            string? plugin = null;
            string? pluginOpts = null;

            if (withoutScheme.Contains('@'))
            {
                // SIP002 format or plain userinfo format: ss://[base64(method:password) or method:password]@host:port/?plugin=...
                var atIdx = withoutScheme.IndexOf('@');
                var userInfoPart = withoutScheme[..atIdx];
                var hostPart = withoutScheme[(atIdx + 1)..];

                // Decode userInfo (could be base64 or method:password)
                var decodedUser = DecodeBase64OrPlain(userInfoPart);
                var colonUserIdx = decodedUser.IndexOf(':');
                if (colonUserIdx <= 0)
                {
                    errorMessage = "Invalid Shadowsocks method/password encoding.";
                    return false;
                }

                method = decodedUser[..colonUserIdx];
                password = decodedUser[(colonUserIdx + 1)..];

                // Host and query part
                var queryIdx = hostPart.IndexOf('?');
                var queryStr = string.Empty;
                if (queryIdx >= 0)
                {
                    queryStr = hostPart[(queryIdx + 1)..];
                    hostPart = hostPart[..queryIdx].TrimEnd('/');
                }

                var colonHostIdx = hostPart.LastIndexOf(':');
                if (colonHostIdx <= 0)
                {
                    errorMessage = "Invalid Shadowsocks host:port format.";
                    return false;
                }

                address = hostPart[..colonHostIdx].TrimStart('[').TrimEnd(']');
                if (!int.TryParse(hostPart[(colonHostIdx + 1)..], out port))
                {
                    port = 8388;
                }

                if (!string.IsNullOrWhiteSpace(queryStr))
                {
                    var query = HttpUtility.ParseQueryString(queryStr);
                    plugin = query["plugin"];
                    if (!string.IsNullOrWhiteSpace(plugin))
                    {
                        var semiIdx = plugin.IndexOf(';');
                        if (semiIdx >= 0)
                        {
                            pluginOpts = plugin[(semiIdx + 1)..];
                            plugin = plugin[..semiIdx];
                        }
                    }
                }
            }
            else
            {
                // Legacy format: ss://base64(method:password@hostname:port)
                var decoded = DecodeBase64String(withoutScheme);
                if (string.IsNullOrWhiteSpace(decoded))
                {
                    errorMessage = "Failed to decode legacy Shadowsocks base64 payload.";
                    return false;
                }

                var atIdx = decoded.IndexOf('@');
                if (atIdx <= 0)
                {
                    errorMessage = "Invalid legacy Shadowsocks payload: missing @.";
                    return false;
                }

                var credPart = decoded[..atIdx];
                var hostPart = decoded[(atIdx + 1)..];

                var colonCredIdx = credPart.IndexOf(':');
                if (colonCredIdx <= 0)
                {
                    errorMessage = "Invalid legacy Shadowsocks method/password.";
                    return false;
                }

                method = credPart[..colonCredIdx];
                password = credPart[(colonCredIdx + 1)..];

                var colonHostIdx = hostPart.LastIndexOf(':');
                if (colonHostIdx <= 0)
                {
                    errorMessage = "Invalid legacy Shadowsocks host:port.";
                    return false;
                }

                address = hostPart[..colonHostIdx].TrimStart('[').TrimEnd(']');
                if (!int.TryParse(hostPart[(colonHostIdx + 1)..], out port))
                {
                    port = 8388;
                }
            }

            if (string.IsNullOrWhiteSpace(remark))
            {
                remark = $"{address}:{port}";
            }

            var transport = TransportType.Tcp;
            var security = SecurityType.None;
            string? host = null;
            string? sni = null;
            string? path = null;

            if (!string.IsNullOrWhiteSpace(plugin))
            {
                var lowerPlugin = plugin.ToLowerInvariant();
                if (lowerPlugin is "v2ray-plugin" or "obfs-local" or "simple-obfs")
                {
                    var opts = pluginOpts ?? string.Empty;
                    var optPairs = opts.Split(';', StringSplitOptions.RemoveEmptyEntries);
                    foreach (var pair in optPairs)
                    {
                        var kv = pair.Split('=', 2);
                        var k = kv[0].Trim().ToLowerInvariant();
                        var v = kv.Length > 1 ? kv[1].Trim() : string.Empty;

                        if (k == "mode" && v.Equals("websocket", StringComparison.OrdinalIgnoreCase))
                        {
                            transport = TransportType.Ws;
                        }
                        else if (k is "host" or "obfs-host")
                        {
                            host = v;
                            sni = v;
                        }
                        else if (k == "path")
                        {
                            path = v;
                        }
                        else if (k == "tls")
                        {
                            security = SecurityType.Tls;
                        }
                    }
                    if (lowerPlugin == "v2ray-plugin" && transport == TransportType.Tcp)
                    {
                        transport = TransportType.Ws;
                    }
                }
            }

            var proxyNode = new ProxyNode
            {
                Protocol = ProxyProtocol.Shadowsocks,
                Address = address,
                Port = port,
                Password = password,
                SsMethod = method,
                Plugin = plugin,
                PluginOpts = pluginOpts,
                Security = security,
                Transport = transport,
                Host = host,
                Sni = sni,
                Path = path,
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
            errorMessage = $"Failed to parse Shadowsocks URI: {ex.Message}";
            return false;
        }
    }

    private static string DecodeBase64OrPlain(string raw)
    {
        if (raw.Contains(':'))
            return raw;

        var decoded = DecodeBase64String(raw);
        return string.IsNullOrEmpty(decoded) ? raw : decoded;
    }

    private static string? DecodeBase64String(string base64)
    {
        try
        {
            var clean = base64.Trim().Replace('-', '+').Replace('_', '/');
            var remainder = clean.Length % 4;
            if (remainder == 2) clean += "==";
            else if (remainder == 3) clean += "=";
            else if (remainder == 1) return null;

            var bytes = Convert.FromBase64String(clean);
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return null;
        }
    }
}
