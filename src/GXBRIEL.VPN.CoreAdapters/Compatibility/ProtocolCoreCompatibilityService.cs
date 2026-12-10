using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.CoreAdapters.Compatibility;

public sealed class ProtocolCoreCompatibilityService : IProtocolCoreCompatibilityService
{
    private readonly ICoreRegistry _registry;

    public ProtocolCoreCompatibilityService(ICoreRegistry registry)
    {
        _registry = registry;
    }

    public IReadOnlyList<CoreDefinition> GetCompatibleDefinitions(ProxyNode node)
    {
        return _registry.GetAllDefinitions()
            .Where(d => d.Enabled && _registry.GetAdapter(d.Id) is { } adapter && adapter.Supports(node))
            .OrderBy(d => d.PriorityOrder)
            .ToList();
    }

    public IReadOnlyList<CoreDefinition> GetCompatibleDefinitions(ProxyProtocol protocol, TransportType transport, SecurityType security)
    {
        var all = _registry.GetAllDefinitions();
        return all.Where(d => d.Enabled && SupportsDefinition(d, protocol, transport, security))
                  .OrderBy(d => d.PriorityOrder)
                  .ToList();
    }

    public bool IsCompatible(string coreId, ProxyNode node)
    {
        var def = _registry.GetDefinition(coreId);
        var adapter = _registry.GetAdapter(coreId);
        return def is { Enabled: true } && adapter is not null && adapter.Supports(node);
    }

    public bool IsCompatible(string coreId, ProxyProtocol protocol, TransportType transport, SecurityType security)
    {
        var def = _registry.GetDefinition(coreId);
        if (def == null || !def.Enabled)
            return false;

        return SupportsDefinition(def, protocol, transport, security);
    }

    private bool SupportsDefinition(CoreDefinition definition, ProxyProtocol protocol, TransportType transport, SecurityType security)
    {
        var adapter = _registry.GetAdapter(definition.Id);
        // A catalog entry describes downloadable metadata, not an executable
        // integration. Treating a definition as runnable without a registered
        // adapter made selection choose cores that cannot generate or launch a
        // config, which surfaced to users as a generic "core error".
        return adapter != null && adapter.Supports(protocol, transport, security);
    }
}
