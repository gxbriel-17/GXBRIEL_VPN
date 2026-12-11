using System.Collections.Concurrent;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Domain.Parsers;

public interface IProxyUriParserRegistry
{
    void Register(IProxyUriParser parser);
    bool TryParse(string rawUri, out ProxyNode? node, out string? errorMessage);
    IProxyUriParser? FindParser(string rawUri);
    IEnumerable<IProxyUriParser> GetAllParsers();
}

public sealed class ProxyUriParserRegistry : IProxyUriParserRegistry
{
    private readonly ConcurrentDictionary<ProxyProtocol, IProxyUriParser> _parsers = new();

    public static ProxyUriParserRegistry Default { get; } = CreateDefaultRegistry();

    public static ProxyUriParserRegistry CreateDefaultRegistry()
    {
        var registry = new ProxyUriParserRegistry();
        registry.Register(new VlessUriParser());
        registry.Register(new VmessUriParser());
        registry.Register(new TrojanUriParser());
        registry.Register(new ShadowsocksUriParser());
        registry.Register(new Hysteria2UriParser());
        registry.Register(new HysteriaUriParser());
        registry.Register(new NaiveUriParser());
        registry.Register(new TuicUriParser());
        return registry;
    }

    public void Register(IProxyUriParser parser)
    {
        ArgumentNullException.ThrowIfNull(parser);
        _parsers[parser.Protocol] = parser;
    }

    public IProxyUriParser? FindParser(string rawUri)
    {
        if (string.IsNullOrWhiteSpace(rawUri))
            return null;

        var trimmed = rawUri.Trim().TrimStart('\uFEFF');
        foreach (var parser in _parsers.Values)
        {
            if (parser.CanParse(trimmed))
                return parser;
        }

        return null;
    }

    public bool TryParse(string rawUri, out ProxyNode? node, out string? errorMessage)
    {
        node = null;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(rawUri))
        {
            errorMessage = "URI is empty.";
            return false;
        }

        var trimmed = rawUri.Trim().TrimStart('\uFEFF');
        var parser = FindParser(trimmed);
        if (parser == null)
        {
            errorMessage = "No parser registered for this URI scheme.";
            return false;
        }

        return parser.TryParse(trimmed, out node, out errorMessage);
    }

    public IEnumerable<IProxyUriParser> GetAllParsers() => _parsers.Values;
}
