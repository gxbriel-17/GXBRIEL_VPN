namespace GXBRIEL.VPN.Domain.Models;

public static class RoutingRuleOrder
{
    // Personal overrides precede curated services; LAN safety rules (990) stay first.
    public static int Priority(RoutingRule rule) => rule.IsUserCustom
        ? Math.Max(900, rule.Priority) : rule.Priority;
}
