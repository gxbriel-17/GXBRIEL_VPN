using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Domain.Parsers;

public interface IProxyUriParser
{
    ProxyProtocol Protocol { get; }
    string SchemePrefix { get; }
    bool CanParse(string rawUri);
    bool TryParse(string rawUri, out ProxyNode? node, out string? errorMessage);
}
