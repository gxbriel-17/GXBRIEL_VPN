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

    public static bool TryNormalizeExplainTarget(string? input, out string target)
    {
        target = string.Empty;
        if (string.IsNullOrWhiteSpace(input)) return false;

        var trimmed = input.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host) &&
            (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) || uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
        {
            target = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
            return true;
        }

        if (IPAddress.TryParse(trimmed, out var ip))
        {
            target = ip.ToString();
            return true;
        }

        // [IPv6]:port
        if (trimmed.StartsWith('[') && trimmed.Contains("]:"))
        {
            target = trimmed;
            return true;
        }

        // host:port
        if (trimmed.Count(c => c == ':') == 1)
        {
            var parts = trimmed.Split(':');
            if (int.TryParse(parts[1], out var p) && p is > 0 and <= 65535 && TryNormalize(parts[0], out var normHost))
            {
                target = $"{normHost}:{p}";
                return true;
            }
            return false;
        }

        return TryNormalize(trimmed, out target);
    }
}
