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
        return GetCompatibleDefinitions(node.Protocol, node.Transport, node.Security);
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
        return IsCompatible(coreId, node.Protocol, node.Transport, node.Security);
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
        return adapter?.Supports(protocol, transport, security) ?? definition.Supports(protocol, transport, security);
    }
}
