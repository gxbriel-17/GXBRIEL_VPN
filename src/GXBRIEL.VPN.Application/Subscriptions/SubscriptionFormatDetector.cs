using System.Text;
using System.Text.RegularExpressions;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;

namespace GXBRIEL.VPN.Application.Subscriptions;

public sealed class SubscriptionFormatDetector : ISubscriptionFormatDetector
{
    private static readonly Regex Base64Pattern = new(@"^[A-Za-z0-9+/=\r\n\s]+$", RegexOptions.Compiled);
    private static readonly string[] KnownSchemes = ["vless://", "vmess://", "trojan://", "ss://", "hy2://", "hysteria2://", "tuic://", "socks5://", "http://", "https://"];

    public SubscriptionFormat DetectFormat(string rawContent)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
            return SubscriptionFormat.Unknown;

        var trimmed = rawContent.Trim();

        // 1. Check sing-box JSON: Starts with { and contains "outbounds"
        if (trimmed.StartsWith('{') && trimmed.EndsWith('}') && trimmed.Contains("\"outbounds\"", StringComparison.OrdinalIgnoreCase))
        {
            return SubscriptionFormat.SingBoxJson;
        }

        // 2. Check Clash / Mihomo YAML: Contains proxies: or payload:
        if (trimmed.Contains("proxies:", StringComparison.OrdinalIgnoreCase))
        {
            return SubscriptionFormat.ClashYaml;
        }

        if (trimmed.Contains("payload:", StringComparison.OrdinalIgnoreCase))
        {
            return SubscriptionFormat.ClashProviderYaml;
        }

        // 3. Check plain URI list
        var lines = trimmed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var uriSchemeCount = 0;
        foreach (var line in lines)
        {
            foreach (var scheme in KnownSchemes)
            {
                if (line.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
                {
                    uriSchemeCount++;
                    break;
                }
            }
        }

        if (uriSchemeCount > 0 && uriSchemeCount >= lines.Length / 2)
        {
            return SubscriptionFormat.V2RayUriList;
        }

        // 4. Check Base64 encoded payload
        if (IsBase64Content(trimmed, out var decodedText))
        {
            var decodedTrimmed = decodedText.Trim();
            if (decodedTrimmed.StartsWith('{') && decodedTrimmed.EndsWith('}') && decodedTrimmed.Contains("\"outbounds\"", StringComparison.OrdinalIgnoreCase))
            {
                return SubscriptionFormat.SingBoxJson;
            }
            if (decodedTrimmed.Contains("proxies:", StringComparison.OrdinalIgnoreCase))
            {
                return SubscriptionFormat.ClashYaml;
            }
            if (decodedTrimmed.Contains("payload:", StringComparison.OrdinalIgnoreCase))
            {
                return SubscriptionFormat.ClashProviderYaml;
            }

            return SubscriptionFormat.V2RayBase64;
        }

        // Fallback: If contains multiple lines with known schemes anywhere
        if (uriSchemeCount > 0)
        {
            return SubscriptionFormat.V2RayUriList;
        }

        return SubscriptionFormat.Unknown;
    }

    public static bool TryDecodeBase64String(string content, out string decodedText)
    {
        return IsBase64Content(content, out decodedText);
    }

    private static bool IsBase64Content(string content, out string decodedText)
    {
        decodedText = string.Empty;
        if (string.IsNullOrWhiteSpace(content))
            return false;

        try
        {
            var sanitized = content.Trim()
                .TrimStart('\uFEFF')
                .Replace("\r", "")
                .Replace("\n", "")
                .Replace(" ", "")
                .Replace('_', '/')
                .Replace('-', '+');

            if (sanitized.Length < 4)
                return false;

            if (sanitized.Length % 4 > 0)
            {
                sanitized = sanitized.PadRight(sanitized.Length + 4 - (sanitized.Length % 4), '=');
            }

            var bytes = Convert.FromBase64String(sanitized);
            var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            if (!string.IsNullOrWhiteSpace(text) && (text.Contains("://") || text.Contains("proxies:") || text.Contains("outbounds") || text.Contains("server")))
            {
                decodedText = text;
                return true;
            }
        }
        catch
        {
        }

        return false;
    }
}
