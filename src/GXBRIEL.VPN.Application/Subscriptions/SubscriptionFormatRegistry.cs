using System.Collections.Concurrent;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Subscriptions.Parsers;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Subscriptions;

public sealed class SubscriptionFormatRegistry : ISubscriptionFormatRegistry
{
    private readonly ISubscriptionFormatDetector _detector;
    private readonly ConcurrentDictionary<SubscriptionFormat, ISubscriptionDocumentParser> _parsers = new();

    public static SubscriptionFormatRegistry Default { get; } = CreateDefaultRegistry();

    public static SubscriptionFormatRegistry CreateDefaultRegistry()
    {
        var detector = new SubscriptionFormatDetector();
        var registry = new SubscriptionFormatRegistry(detector);

        registry.RegisterParser(new V2RayUriDocumentParser());
        registry.RegisterParser(new ClashYamlDocumentParser());
        registry.RegisterParser(new SingBoxJsonDocumentParser());

        return registry;
    }

    public SubscriptionFormatRegistry(ISubscriptionFormatDetector detector)
    {
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
    }

    public void RegisterParser(ISubscriptionDocumentParser parser)
    {
        ArgumentNullException.ThrowIfNull(parser);
        _parsers[parser.Format] = parser;

        // If parser handles ClashYaml, also register for ClashProviderYaml
        if (parser.Format == SubscriptionFormat.ClashYaml)
        {
            _parsers[SubscriptionFormat.ClashProviderYaml] = parser;
        }
        // If parser handles V2RayUriList, also register for V2RayBase64
        if (parser.Format == SubscriptionFormat.V2RayUriList)
        {
            _parsers[SubscriptionFormat.V2RayBase64] = parser;
        }
    }

    public ISubscriptionDocumentParser? GetParser(SubscriptionFormat format)
    {
        _parsers.TryGetValue(format, out var parser);
        return parser;
    }

    public SubscriptionParseResult ParseDocument(string rawContent, string? defaultSubscriptionName = null)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
        {
            return new SubscriptionParseResult
            {
                Format = SubscriptionFormat.Unknown,
                Warnings = ["Subscription content is empty."]
            };
        }

        var cleanContent = rawContent.Trim().TrimStart('\uFEFF');

        // Check if content is Base64 encoded
        if (SubscriptionFormatDetector.TryDecodeBase64String(cleanContent, out var decodedText))
        {
            var decodedClean = decodedText.Trim().TrimStart('\uFEFF');
            
            // 1. Try V2Ray URI on decoded
            if (_parsers.TryGetValue(SubscriptionFormat.V2RayUriList, out var v2RayParser))
            {
                var v2RayResult = v2RayParser.Parse(decodedClean, defaultSubscriptionName);
                if (v2RayResult.Nodes.Count > 0)
                {
                    v2RayResult.Format = SubscriptionFormat.V2RayBase64;
                    return v2RayResult;
                }
            }

            // 2. Try Clash YAML on decoded
            if (_parsers.TryGetValue(SubscriptionFormat.ClashYaml, out var clashParser))
            {
                var clashResult = clashParser.Parse(decodedClean, defaultSubscriptionName);
                if (clashResult.Nodes.Count > 0)
                    return clashResult;
            }

            // 3. Try SingBox JSON on decoded
            if (_parsers.TryGetValue(SubscriptionFormat.SingBoxJson, out var singBoxParser))
            {
                var singBoxResult = singBoxParser.Parse(decodedClean, defaultSubscriptionName);
                if (singBoxResult.Nodes.Count > 0)
                    return singBoxResult;
            }
        }

        var detectedFormat = _detector.DetectFormat(cleanContent);

        // Try detected format directly
        if (_parsers.TryGetValue(detectedFormat, out var detectedParser))
        {
            var result = detectedParser.Parse(cleanContent, defaultSubscriptionName);
            if (result.Nodes.Count > 0)
            {
                if (result.Format == SubscriptionFormat.Unknown)
                {
                    result.Format = detectedFormat;
                }
                return result;
            }
        }

        // Fallback: try V2Ray parser on raw, then Clash, then sing-box
        if (_parsers.TryGetValue(SubscriptionFormat.V2RayUriList, out var v2RayRawParser))
        {
            var v2RayResult = v2RayRawParser.Parse(cleanContent, defaultSubscriptionName);
            if (v2RayResult.Nodes.Count > 0)
                return v2RayResult;
        }

        if (_parsers.TryGetValue(SubscriptionFormat.ClashYaml, out var clashRawParser))
        {
            var clashResult = clashRawParser.Parse(cleanContent, defaultSubscriptionName);
            if (clashResult.Nodes.Count > 0)
                return clashResult;
        }

        if (_parsers.TryGetValue(SubscriptionFormat.SingBoxJson, out var singBoxRawParser))
        {
            var singBoxResult = singBoxRawParser.Parse(cleanContent, defaultSubscriptionName);
            if (singBoxResult.Nodes.Count > 0)
                return singBoxResult;
        }

        return new SubscriptionParseResult
        {
            Format = SubscriptionFormat.Unknown,
            Warnings = [$"Unable to detect or parse subscription format (detected: {detectedFormat})."],
            FailedCount = 1
        };
    }
}
