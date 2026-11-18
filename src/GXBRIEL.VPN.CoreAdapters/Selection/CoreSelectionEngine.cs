using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.CoreAdapters.Selection;

public sealed class CoreSelectionEngine : ICoreSelectionEngine
{
    private readonly ICoreRegistry _registry;
    private readonly IProtocolCoreCompatibilityService _compatibilityService;

    public CoreSelectionEngine(
        ICoreRegistry registry,
        IProtocolCoreCompatibilityService compatibilityService)
    {
        _registry = registry;
        _compatibilityService = compatibilityService;
    }

    public CoreSelectionResult SelectCore(ProxyNode node, ConnectionMode mode, CorePreferences? preferences = null)
    {
        preferences ??= new CorePreferences();

        var compatibleDefs = _compatibilityService.GetCompatibleDefinitions(node);
        if (compatibleDefs.Count == 0)
        {
            return new CoreSelectionResult
            {
                Reason = $"No registered core supports protocol {node.Protocol} with transport {node.Transport} and security {node.Security}."
            };
        }

        // Filter compatible definitions by mode capabilities if required
        var modeCompatibleDefs = compatibleDefs.Where(d =>
        {
            if (mode == ConnectionMode.Tun)
                return d.SupportsTun;
            if (mode == ConnectionMode.SystemProxy)
                return d.SupportsSystemProxy;
            return true;
        }).ToList();

        if (modeCompatibleDefs.Count == 0)
        {
            return new CoreSelectionResult
            {
                CompatibleCores = [.. compatibleDefs],
                Reason = $"No compatible core supports mode {mode} for node {node.Remark} ({node.Protocol})."
            };
        }

        CoreDefinition? preferred = null;

        // 1. If in TUN mode, prefer DefaultTunCoreId if compatible
        if (mode == ConnectionMode.Tun)
        {
            preferred = modeCompatibleDefs.FirstOrDefault(d => string.Equals(d.Id, preferences.DefaultTunCoreId, StringComparison.OrdinalIgnoreCase));
        }

        // 2. Check protocol-specific overrides
        if (preferred == null && preferences.ProtocolCoreOverrides.TryGetValue(node.Protocol, out var overrideCoreId))
        {
            preferred = modeCompatibleDefs.FirstOrDefault(d => string.Equals(d.Id, overrideCoreId, StringComparison.OrdinalIgnoreCase));
        }

        // 3. Check SystemProxy default
        if (preferred == null && mode == ConnectionMode.SystemProxy)
        {
            preferred = modeCompatibleDefs.FirstOrDefault(d => string.Equals(d.Id, preferences.DefaultSystemProxyCoreId, StringComparison.OrdinalIgnoreCase));
        }

        // 4. Fallback to top priority mode-compatible core
        preferred ??= modeCompatibleDefs.First();

        var fallbacks = modeCompatibleDefs.Where(d => !string.Equals(d.Id, preferred.Id, StringComparison.OrdinalIgnoreCase)).ToList();

        var adapter = _registry.GetAdapter(preferred.Id);

        return new CoreSelectionResult
        {
            PreferredCore = preferred,
            PreferredAdapter = adapter,
            FallbackCores = fallbacks,
            CompatibleCores = modeCompatibleDefs
        };
    }
}
