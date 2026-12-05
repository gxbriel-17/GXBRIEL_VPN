using GXBRIEL.VPN.Application.PrivateRoute;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.CoreAdapters.PrivateRoute;

public sealed class PrivateRouteCompatibilityEvaluator : IPrivateRouteCompatibilityEvaluator
{
    private static readonly HashSet<ProxyProtocol> SupportedProtocols =
    [
        ProxyProtocol.Vless,
        ProxyProtocol.Trojan,
        ProxyProtocol.Vmess,
        ProxyProtocol.Shadowsocks,
        ProxyProtocol.Hysteria2,
        ProxyProtocol.Tuic
    ];

    public PrivateRouteCompatibilityResult Evaluate(ProxyNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        if (!SupportedProtocols.Contains(node.Protocol))
        {
            return PrivateRouteCompatibilityResult.Incompatible(
                node.Id,
                $"Protocol {node.Protocol} is not compatible with Private Route upstream transport.");
        }

        if (string.IsNullOrWhiteSpace(node.Address) || node.Port <= 0 || node.Port > 65535)
        {
            return PrivateRouteCompatibilityResult.Incompatible(
                node.Id,
                "Node has invalid address or port.");
        }

        // The sing-box outbound builder only implements these stream transports.
        // Accepting XHTTP/KCP/QUIC here silently produced a plain TCP connection.
        if (node.Transport is not (TransportType.Tcp or TransportType.Ws or TransportType.Grpc or TransportType.HttpUpgrade))
        {
            return PrivateRouteCompatibilityResult.Incompatible(
                node.Id,
                $"Transport {node.Transport} is not supported by the Private Route sing-box backend.");
        }

        // Credentials validation
        if (node.Protocol is ProxyProtocol.Vless or ProxyProtocol.Vmess && string.IsNullOrWhiteSpace(node.UserId))
        {
            return PrivateRouteCompatibilityResult.Incompatible(
                node.Id,
                $"{node.Protocol} node has no user UUID.");
        }

        if (node.Security == SecurityType.Reality && string.IsNullOrWhiteSpace(node.PublicKey))
        {
            return PrivateRouteCompatibilityResult.Incompatible(
                node.Id,
                "VLESS Reality node is missing required public key (pbk).");
        }

        if (node.Protocol == ProxyProtocol.Shadowsocks && string.IsNullOrWhiteSpace(node.Password ?? node.UserId))
        {
            return PrivateRouteCompatibilityResult.Incompatible(
                node.Id,
                "Shadowsocks node is missing password.");
        }

        if (node.Protocol is ProxyProtocol.Trojan or ProxyProtocol.Hysteria2 or ProxyProtocol.Tuic &&
            string.IsNullOrWhiteSpace(node.Password ?? node.UserId))
        {
            return PrivateRouteCompatibilityResult.Incompatible(
                node.Id,
                $"{node.Protocol} node is missing password/credentials.");
        }

        // Calculate compatibility score (higher is better for Tor entry transport)
        int score = 60;

        // VLESS Reality and Trojan TLS have high stability; WebSocket cleanly carries inner TCP
        if (node.Protocol == ProxyProtocol.Vless && node.Security == SecurityType.Reality)
        {
            if (!string.IsNullOrWhiteSpace(node.Flow) && node.Flow.Contains("vision", StringComparison.OrdinalIgnoreCase))
            {
                score += 5; // xtls-rprx-vision enforces browser TLS on inner payload and drops Tor relay handshakes
            }
            else
            {
                score += 30; // Clean Reality without Vision is top-tier
            }
        }
        else if (node.Transport == TransportType.Ws)
            score += 28;
        else if (node.Protocol == ProxyProtocol.Trojan && node.Security == SecurityType.Tls)
            score += 25;
        else if (node.Protocol == ProxyProtocol.Vless && node.Security == SecurityType.Tls)
            score += 20;
        else if (node.Protocol == ProxyProtocol.Vmess)
            score += 20;
        else if (node.Protocol == ProxyProtocol.Shadowsocks)
            score += 15;
        else if (node.Protocol is ProxyProtocol.Hysteria2 or ProxyProtocol.Tuic)
            score += 2; // Prefer native TCP/TLS transports over QUIC when auto-selecting Tor entry nodes

        if (node.Transport == TransportType.Tcp)
            score += 5;

        return PrivateRouteCompatibilityResult.Compatible(node.Id, Math.Clamp(score, 10, 100));
    }

    public IReadOnlyList<ProxyNode> FilterAndRank(IEnumerable<ProxyNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);

        var list = new List<(ProxyNode Node, int Score)>();

        foreach (var node in nodes)
        {
            var result = Evaluate(node);
            if (result.IsCompatible)
            {
                list.Add((node, result.CompatibilityScore));
            }
        }

        // Rank primarily by compatibility score descending, then standard port 443 first, secure flags, and node ID
        return list
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Node.Port == 443 ? 0 : 1)
            .ThenBy(x => x.Node.Insecure ? 1 : 0)
            .ThenBy(x => x.Node.Id)
            .Select(x => x.Node)
            .ToList();
    }
}
