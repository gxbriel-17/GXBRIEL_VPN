using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Subscriptions;

public sealed class SubscriptionParser : ISubscriptionParser
{
    private readonly ISubscriptionFormatRegistry _formatRegistry;

    public const int MaxLineLength = 16384;
    public const int MaxImportedNodes = 25000;

    public SubscriptionParser(ISubscriptionFormatRegistry? formatRegistry = null)
    {
        _formatRegistry = formatRegistry ?? SubscriptionFormatRegistry.Default;
    }

    public SubscriptionParseResult Parse(string rawContent, string? defaultSubscriptionName = null)
    {
        return _formatRegistry.ParseDocument(rawContent, defaultSubscriptionName);
    }
}
