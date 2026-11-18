using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Domain.Helpers;

public static class NodeCountry
{
    public static string GetCode(ProxyNode node)
    {
        var code = node.CountryCode?.Trim().ToUpperInvariant();
        if (code == "UK") code = "GB";
        if (code is { Length: 2 } && code is not "XX" and not "GX") return code;
        return CountryFlagResolver.ResolveCountryCode(node.DisplayName, node.Address);
    }

    public static bool Matches(ProxyNode node, string? requiredCountry) =>
        string.IsNullOrWhiteSpace(requiredCountry) ||
        string.Equals(GetCode(node), requiredCountry, StringComparison.OrdinalIgnoreCase);
}
