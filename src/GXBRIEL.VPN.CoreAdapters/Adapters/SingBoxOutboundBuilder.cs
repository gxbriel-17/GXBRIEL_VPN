using System.Text.Json.Nodes;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.CoreAdapters.Adapters;

public static class SingBoxOutboundBuilder
{
    public static JsonObject Build(ProxyNode node, string tag = "proxy")
    {
        var outbound = new JsonObject
        {
            ["tag"] = tag,
            ["type"] = node.Protocol switch
            {
                ProxyProtocol.Vless => "vless",
                ProxyProtocol.Vmess => "vmess",
                ProxyProtocol.Trojan => "trojan",
                ProxyProtocol.Shadowsocks => "shadowsocks",
                ProxyProtocol.Hysteria => "hysteria",
                ProxyProtocol.Hysteria2 => "hysteria2",
                ProxyProtocol.Tuic => "tuic",
                ProxyProtocol.Naive => "naive",
                ProxyProtocol.Socks => "socks",
                ProxyProtocol.Http => "http",
                ProxyProtocol.Wireguard => "wireguard",
                _ => node.Protocol.ToString().ToLowerInvariant()
            },
            ["server"] = node.Address,
            ["server_port"] = node.Port
        };

        switch (node.Protocol)
        {
            case ProxyProtocol.Vless:
                outbound["uuid"] = node.UserId;
                if (!string.IsNullOrWhiteSpace(node.Flow))
                    outbound["flow"] = node.Flow;
                break;

            case ProxyProtocol.Vmess:
                outbound["uuid"] = node.UserId;
                outbound["security"] = string.IsNullOrWhiteSpace(node.SsMethod) ? "auto" : node.SsMethod;
                outbound["alter_id"] = node.AlterId;
                break;

            case ProxyProtocol.Trojan:
                outbound["password"] = node.Password ?? node.UserId ?? string.Empty;
                break;

            case ProxyProtocol.Shadowsocks:
                outbound["method"] = string.IsNullOrWhiteSpace(node.SsMethod) ? "aes-128-gcm" : node.SsMethod;
                outbound["password"] = node.Password ?? node.UserId ?? string.Empty;
                break;

            case ProxyProtocol.Hysteria2:
                outbound["password"] = node.Password ?? node.UserId ?? string.Empty;
                if (node.UpMbps.HasValue && node.UpMbps.Value > 0)
                    outbound["up_mbps"] = node.UpMbps.Value;
                if (node.DownMbps.HasValue && node.DownMbps.Value > 0)
                    outbound["down_mbps"] = node.DownMbps.Value;
                if (!string.IsNullOrWhiteSpace(node.ObfsPassword))
                {
                    outbound["obfs"] = new JsonObject
                    {
                        ["type"] = !string.IsNullOrWhiteSpace(node.ObfsType) ? node.ObfsType : "salamander",
                        ["password"] = node.ObfsPassword
                    };
                }
                break;

            case ProxyProtocol.Hysteria:
                outbound["auth_str"] = node.Password ?? node.UserId ?? string.Empty;
                outbound["up_mbps"] = node.UpMbps is > 0 ? node.UpMbps.Value : 10;
                outbound["down_mbps"] = node.DownMbps is > 0 ? node.DownMbps.Value : 50;
                if (!string.IsNullOrWhiteSpace(node.ObfsPassword))
                    outbound["obfs"] = node.ObfsPassword;
                break;

            case ProxyProtocol.Naive:
                if (!string.IsNullOrWhiteSpace(node.UserId)) outbound["username"] = node.UserId;
                if (!string.IsNullOrWhiteSpace(node.Password)) outbound["password"] = node.Password;
                outbound["quic"] = node.Transport == TransportType.Quic;
                break;

            case ProxyProtocol.Tuic:
                outbound["uuid"] = node.UserId ?? node.Password ?? string.Empty;
                outbound["password"] = node.Password ?? node.UserId ?? string.Empty;
                outbound["congestion_control"] = string.IsNullOrWhiteSpace(node.CongestionControl) ? "bbr" : node.CongestionControl;
                outbound["udp_relay_mode"] = string.IsNullOrWhiteSpace(node.UdpRelayMode) ? "native" : node.UdpRelayMode;
                outbound["zero_rtt_handshake"] = false;
                break;
        }

        var transport = BuildTransport(node);
        if (transport != null)
        {
            outbound["transport"] = transport;
        }

        var tls = BuildTls(node);
        if (tls != null)
        {
            outbound["tls"] = tls;
        }

        return outbound;
    }

    private static JsonObject? BuildTransport(ProxyNode node)
    {
        if (node.Transport == TransportType.Ws)
        {
            var ws = new JsonObject
            {
                ["type"] = "ws",
                ["path"] = string.IsNullOrWhiteSpace(node.Path) ? "/" : node.Path
            };
            if (!string.IsNullOrWhiteSpace(node.Host))
            {
                ws["headers"] = new JsonObject
                {
                    ["Host"] = node.Host
                };
            }
            return ws;
        }
        else if (node.Transport == TransportType.Grpc)
        {
            return new JsonObject
            {
                ["type"] = "grpc",
                ["service_name"] = node.ServiceName ?? node.Path ?? string.Empty
            };
        }
        else if (node.Transport == TransportType.HttpUpgrade)
        {
            var httpupgrade = new JsonObject
            {
                ["type"] = "httpupgrade",
                ["path"] = string.IsNullOrWhiteSpace(node.Path) ? "/" : node.Path
            };
            if (!string.IsNullOrWhiteSpace(node.Host))
            {
                httpupgrade["host"] = node.Host;
            }
            return httpupgrade;
        }

        return null;
    }

    private static JsonObject? BuildTls(ProxyNode node)
    {
        var serverName = !string.IsNullOrWhiteSpace(node.Sni)
            ? node.Sni
            : (!string.IsNullOrWhiteSpace(node.Host) ? node.Host : node.Address);

        if (node.Security == SecurityType.Reality && !string.IsNullOrWhiteSpace(node.PublicKey))
        {
            return new JsonObject
            {
                ["enabled"] = true,
                ["server_name"] = serverName,
                ["reality"] = new JsonObject
                {
                    ["enabled"] = true,
                    ["public_key"] = node.PublicKey,
                    ["short_id"] = node.ShortId ?? string.Empty
                },
                ["utls"] = new JsonObject
                {
                    ["enabled"] = true,
                    ["fingerprint"] = string.IsNullOrWhiteSpace(node.FingerprintTls) ? "chrome" : node.FingerprintTls
                }
            };
        }

        if (node.Security == SecurityType.Tls || (node.Security == SecurityType.Reality && string.IsNullOrWhiteSpace(node.PublicKey)) || node.Protocol is ProxyProtocol.Hysteria or ProxyProtocol.Hysteria2 or ProxyProtocol.Tuic or ProxyProtocol.Trojan or ProxyProtocol.Naive)
        {
            var isInsecure = node.Insecure || (node.SourceUri != null && (node.SourceUri.Contains("insecure=1", StringComparison.OrdinalIgnoreCase) || node.SourceUri.Contains("allowInsecure=1", StringComparison.OrdinalIgnoreCase)));
            var tls = new JsonObject
            {
                ["enabled"] = true,
                ["server_name"] = serverName,
                ["insecure"] = isInsecure
            };

            if (!string.IsNullOrWhiteSpace(node.Alpn))
            {
                var alpnArr = new JsonArray();
                var parts = node.Alpn.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var a in parts) alpnArr.Add(a);
                tls["alpn"] = alpnArr;
            }

            if (!string.IsNullOrWhiteSpace(node.FingerprintTls) && node.Protocol is not ProxyProtocol.Hysteria2 and not ProxyProtocol.Tuic)
            {
                tls["utls"] = new JsonObject
                {
                    ["enabled"] = true,
                    ["fingerprint"] = node.FingerprintTls
                };
            }

            return tls;
        }

        return null;
    }
}
