using GXBRIEL.VPN.Domain.Enums;

namespace GXBRIEL.VPN.Domain.Models;

/// <summary>
/// User and system core selection preferences.
/// Allows per-mode core configuration, per-protocol overrides, and fallback policies.
/// </summary>
public sealed class CorePreferences
{
    /// <summary>Preferred core for System Proxy mode (e.g. "xray").</summary>
    public string DefaultSystemProxyCoreId { get; set; } = "xray";

    /// <summary>Preferred core for TUN mode (e.g. "sing-box").</summary>
    public string DefaultTunCoreId { get; set; } = "sing-box";

    /// <summary>Preferred core for Speed Testing / latency evaluation.</summary>
    public string DefaultSpeedTestCoreId { get; set; } = "xray";

    /// <summary>
    /// Protocol-specific preferred core overrides.
    /// Example: Hysteria2 -> "sing-box" or "hysteria2", TUIC -> "sing-box" or "tuic".
    /// </summary>
    public Dictionary<ProxyProtocol, string> ProtocolCoreOverrides { get; set; } = new()
    {
        { ProxyProtocol.Vless, "xray" },
        { ProxyProtocol.Vmess, "xray" },
        { ProxyProtocol.Trojan, "xray" },
        { ProxyProtocol.Shadowsocks, "xray" },
        { ProxyProtocol.Hysteria2, "sing-box" },
        { ProxyProtocol.Hysteria, "hysteria" },
        { ProxyProtocol.Tuic, "sing-box" },
        { ProxyProtocol.Juicity, "juicity" },
        { ProxyProtocol.Naive, "naiveproxy" },
        { ProxyProtocol.Brook, "brook" },
        { ProxyProtocol.Mieru, "mieru" },
        { ProxyProtocol.OverTls, "overtls" },
        { ProxyProtocol.ShadowQuic, "shadowquic" },
        { ProxyProtocol.Wireguard, "sing-box" }
    };

    /// <summary>Whether to automatically fallback to an alternative compatible core if the primary core fails.</summary>
    public bool EnableAutoFallback { get; set; } = true;
}
