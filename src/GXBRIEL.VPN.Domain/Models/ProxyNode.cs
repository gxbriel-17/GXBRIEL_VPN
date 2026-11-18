using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Security;

namespace GXBRIEL.VPN.Domain.Models;

public sealed class ProxyNode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string? SubscriptionId { get; set; }
    public string Fingerprint { get; set; } = string.Empty;
    public ProxyProtocol Protocol { get; set; } = ProxyProtocol.Vless;
    public string Address { get; set; } = string.Empty;
    public int Port { get; set; } = 443;
    public string? UserId { get; set; }
    public string? Password { get; set; }
    public SecurityType Security { get; set; } = SecurityType.None;
    public string? Flow { get; set; }
    public TransportType Transport { get; set; } = TransportType.Tcp;
    public string? Host { get; set; }
    public string? Sni { get; set; }
    public string? FingerprintTls { get; set; }
    public string? PublicKey { get; set; }
    public string? ShortId { get; set; }
    public string? SpiderX { get; set; }
    public string? Path { get; set; }
    public string? ServiceName { get; set; }
    public string? Alpn { get; set; }
    public int AlterId { get; set; }
    public string? SsMethod { get; set; }
    public string? Plugin { get; set; }
    public string? PluginOpts { get; set; }
    public string? ObfsType { get; set; }
    public string? ObfsPassword { get; set; }
    public string? HeaderType { get; set; }
    public string? CongestionControl { get; set; }
    public string? UdpRelayMode { get; set; }
    public bool Insecure { get; set; }
    public string? Ports { get; set; }
    public int? HopInterval { get; set; }
    public int? UpMbps { get; set; }
    public int? DownMbps { get; set; }
    public string Remark { get; set; } = string.Empty;
    public string? CustomRemark { get; set; }
    private string _countryCode = "XX";
    public string CountryCode
    {
        get => _countryCode != "XX" && !string.IsNullOrEmpty(_countryCode)
            ? _countryCode
            : GXBRIEL.VPN.Domain.Helpers.CountryFlagResolver.ResolveCountryCode(DisplayName, Address);
        set => _countryCode = value;
    }
    public bool ParsedSuccessfully { get; set; } = true;
    public bool IsRunnableByInstalledCore { get; set; } = true;
    public bool IsManual { get; set; }
    public bool IsFavorite { get; set; }
    public bool IsExcluded { get; set; }
    public bool IsLegacyActive { get; set; }
    public string? SourceUri { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;
    public DateTime? OrphanedAt { get; set; }

    public string DisplayName => !string.IsNullOrWhiteSpace(CustomRemark) ? CustomRemark : (!string.IsNullOrWhiteSpace(Remark) ? Remark : $"{Address}:{Port}");

    public void UpdateFingerprint()
    {
        var auth = (!string.IsNullOrEmpty(UserId) && !string.IsNullOrEmpty(Password))
            ? $"{UserId}:{Password}"
            : (UserId ?? Password);

        Fingerprint = FingerprintCalculator.ComputeFingerprint(
            Protocol.ToString(),
            Address,
            Port,
            auth,
            Transport.ToString(),
            Security.ToString(),
            Sni,
            Flow,
            PublicKey,
            ShortId,
            Path ?? ServiceName,
            Host,
            Alpn,
            FingerprintTls,
            AlterId,
            SsMethod,
            Plugin,
            ObfsType,
            ObfsPassword,
            HeaderType,
            CongestionControl,
            UdpRelayMode,
            Insecure,
            Ports,
            SpiderX,
            HopInterval,
            UpMbps,
            DownMbps);
    }

    public string GetSummary()
    {
        var secStr = Security != SecurityType.None ? $" · {Security}" : string.Empty;
        var transStr = Transport != TransportType.Tcp ? $" ({Transport})" : string.Empty;
        return $"{DisplayName} [{Protocol}{secStr}{transStr} -> {Address}:{Port}]";
    }

    public string ToDisplayString(bool redacted = true)
    {
        var authDisplay = redacted ? SecretMasker.MaskSecret(UserId ?? Password) : (UserId ?? Password);
        return $"{Protocol.ToString().ToLowerInvariant()}://{authDisplay}@{Address}:{Port}?security={Security}&sni={Sni}#{DisplayName}";
    }

    public ProxyNode Clone() => (ProxyNode)MemberwiseClone();
}
