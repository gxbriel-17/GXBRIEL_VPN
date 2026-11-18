using System.Globalization;
using System.Net;

namespace GXBRIEL.VPN.App.Services;

public static class RoutingDomainInput
{
    public static bool TryNormalize(string? input, out string domain)
    {
        domain = string.Empty;
        var value = input?.Trim().TrimEnd('.');
        if (string.IsNullOrEmpty(value) || value.IndexOfAny(['/', ':', '?', '#', '@', '*', '\\']) >= 0)
            return false;
        try { value = new IdnMapping().GetAscii(value).ToLowerInvariant(); }
        catch (ArgumentException) { return false; }
        if (value.Length > 253 || !value.Contains('.') || IPAddress.TryParse(value, out _)) return false;
        foreach (var label in value.Split('.'))
        {
            if (label.Length is < 1 or > 63 || label[0] == '-' || label[^1] == '-') return false;
            if (label.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')) return false;
        }
        domain = value;
        return true;
    }
}
