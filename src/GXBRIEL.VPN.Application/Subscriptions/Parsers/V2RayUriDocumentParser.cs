using System.Text;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Domain.Parsers;

namespace GXBRIEL.VPN.Application.Subscriptions.Parsers;

public sealed class V2RayUriDocumentParser : ISubscriptionDocumentParser
{
    private readonly IProxyUriParserRegistry _registry;

    public SubscriptionFormat Format => SubscriptionFormat.V2RayUriList;

    public V2RayUriDocumentParser(IProxyUriParserRegistry? registry = null)
    {
        _registry = registry ?? ProxyUriParserRegistry.Default;
    }

    public bool CanParse(string rawContent, SubscriptionFormat detectedFormat)
    {
        return detectedFormat is SubscriptionFormat.V2RayUriList or SubscriptionFormat.V2RayBase64;
    }

    public SubscriptionParseResult Parse(string rawContent, string? defaultSubscriptionName = null)
    {
        var result = new SubscriptionParseResult
        {
            Format = SubscriptionFormat.V2RayUriList
        };

        if (string.IsNullOrWhiteSpace(rawContent))
        {
            result.Warnings.Add("Empty document content.");
            return result;
        }

        var contentToParse = rawContent.Trim().TrimStart('\uFEFF');

        // Check if content is base64 encoded (v2rayN parity: check recursive base64 up to 2 times)
        if (IsBase64String(contentToParse, out var decoded))
        {
            result.Format = SubscriptionFormat.V2RayBase64;
            contentToParse = decoded.Trim().TrimStart('\uFEFF');
            if (IsBase64String(contentToParse, out var decoded2))
            {
                contentToParse = decoded2.Trim().TrimStart('\uFEFF');
            }
        }

        var lines = contentToParse.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        result.TotalLines = lines.Length;
        result.TotalEntries = lines.Length;

        var seenFingerprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim().TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(line)) continue;

            if (line.StartsWith('#') || line.StartsWith("//") || line.StartsWith(';'))
            {
                result.SkippedCount++;
                continue;
            }

            // If line is base64 without scheme, attempt inline decode (e.g. ss:// or vless:// inside base64 line)
            if (!line.Contains("://") && IsBase64String(line, out var innerDecoded) && innerDecoded.Contains("://"))
            {
                line = innerDecoded.Trim().TrimStart('\uFEFF');
            }

            if (_registry.TryParse(line, out var node, out var error))
            {
                if (node != null)
                {
                    if (string.IsNullOrWhiteSpace(node.Remark) && !string.IsNullOrWhiteSpace(defaultSubscriptionName))
                    {
                        node.Remark = defaultSubscriptionName;
                    }

                    if (seenFingerprints.Add(node.Fingerprint))
                    {
                        result.Nodes.Add(node);
                        if (!result.ProtocolBreakdown.TryAdd(node.Protocol, 1))
                        {
                            result.ProtocolBreakdown[node.Protocol]++;
                        }
                    }
                    else
                    {
                        result.DuplicateCount++;
                        result.SkippedCount++;
                    }
                }
            }
            else
            {
                if (line.Contains("://"))
                {
                    var scheme = line[..line.IndexOf("://", StringComparison.Ordinal)];
                    result.UnsupportedEntries.Add($"Unsupported scheme: {scheme}");
                }
                result.InvalidCount++;
                result.FailedCount++;
                if (!string.IsNullOrEmpty(error))
                {
                    result.Warnings.Add($"Line failed to parse: {error}");
                }
            }
        }

        return result;
    }

    private static bool IsBase64String(string s, out string decoded)
    {
        decoded = string.Empty;
        if (string.IsNullOrWhiteSpace(s)) return false;

        try
        {
            var clean = s.Trim().TrimStart('\uFEFF')
                .Replace("\r", "")
                .Replace("\n", "")
                .Replace(" ", "")
                .Replace('_', '/')
                .Replace('-', '+');

            if (clean.Length < 8) return false;

            if (clean.Length % 4 > 0)
            {
                clean = clean.PadRight(clean.Length + 4 - (clean.Length % 4), '=');
            }

            var bytes = Convert.FromBase64String(clean);
            var str = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            if (!string.IsNullOrWhiteSpace(str) && (str.Contains("://") || str.Contains("proxies:") || str.Contains("outbounds")))
            {
                decoded = str;
                return true;
            }
        }
        catch { }

        return false;
    }
}
