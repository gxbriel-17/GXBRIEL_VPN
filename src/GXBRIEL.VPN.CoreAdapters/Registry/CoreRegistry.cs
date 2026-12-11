using System.Collections.Concurrent;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.CoreAdapters.Registry;

public sealed class CoreRegistry : ICoreRegistry
{
    private readonly ConcurrentDictionary<string, CoreDefinition> _definitions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ICoreAdapter> _adapters = new(StringComparer.OrdinalIgnoreCase);

    public CoreRegistry()
    {
        RegisterBuiltInDefinitions();
    }

    public void RegisterDefinition(CoreDefinition definition)
    {
        _definitions[definition.Id] = definition;
    }

    public void RegisterAdapter(ICoreAdapter adapter)
    {
        _adapters[adapter.CoreId] = adapter;
        if (!_definitions.ContainsKey(adapter.CoreId))
        {
            _definitions[adapter.CoreId] = adapter.Definition;
        }
    }

    public CoreDefinition? GetDefinition(string coreId)
    {
        _definitions.TryGetValue(coreId, out var def);
        return def;
    }

    public IReadOnlyList<CoreDefinition> GetAllDefinitions()
    {
        return _definitions.Values.OrderBy(d => d.PriorityOrder).ToList();
    }

    public ICoreAdapter? GetAdapter(string coreId)
    {
        _adapters.TryGetValue(coreId, out var adapter);
        return adapter;
    }

    public IReadOnlyList<ICoreAdapter> GetAllAdapters()
    {
        return _adapters.Values.ToList();
    }

    public IReadOnlyList<CoreDefinition> GetUniversalCores()
    {
        return _definitions.Values
            .Where(d => d.Category == CoreCategory.Universal)
            .OrderBy(d => d.PriorityOrder)
            .ToList();
    }

    public IReadOnlyList<CoreDefinition> GetDedicatedCores()
    {
        return _definitions.Values
            .Where(d => d.Category == CoreCategory.Dedicated)
            .OrderBy(d => d.PriorityOrder)
            .ToList();
    }

    private void RegisterBuiltInDefinitions()
    {
        // ── 1. XRAY-CORE (Universal) ───────────────────────────────────────────
        RegisterDefinition(new CoreDefinition
        {
            Id = "xray",
            DisplayName = "Xray-core",
            Category = CoreCategory.Universal,
            RepositoryOwner = "XTLS",
            RepositoryName = "Xray-core",
            ReleaseProvider = ReleaseProviderType.GitHub,
            License = "MPL-2.0",
            ReleaseApiUrl = "https://api.github.com/repos/XTLS/Xray-core/releases",
            WebUrl = "https://github.com/XTLS/Xray-core",
            ExecutableNames = ["xray.exe", "xray"],
            SupportedPlatforms = [TargetOsPlatform.Windows, TargetOsPlatform.Linux, TargetOsPlatform.MacOS],
            SupportedArchitectures = [TargetCpuArchitecture.X64, TargetCpuArchitecture.Arm64],
            Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.Routing |
                           CoreCapabilities.DnsServer | CoreCapabilities.TrafficStatsApi |
                           CoreCapabilities.GeoIpRouting | CoreCapabilities.GeoSiteRouting | CoreCapabilities.UdpFullCone |
                           CoreCapabilities.IPv6 | CoreCapabilities.VlessReality | CoreCapabilities.Observatory |
                           CoreCapabilities.Multiprotocol,
            SupportedProtocols = [ProxyProtocol.Vless, ProxyProtocol.Vmess, ProxyProtocol.Trojan, ProxyProtocol.Shadowsocks, ProxyProtocol.Socks, ProxyProtocol.Http, ProxyProtocol.Wireguard],
            SupportedTransports = [TransportType.Tcp, TransportType.Kcp, TransportType.Ws, TransportType.Grpc, TransportType.HttpUpgrade, TransportType.Xhttp],
            SupportedSecurities = [SecurityType.None, SecurityType.Tls, SecurityType.Reality],
            ConfigFormat = ConfigFormat.Json,
            VersionCommand = "version",
            VersionRegex = @"Xray\s+(\d+\.\d+\.\d+)",
            LaunchArgumentsTemplate = "run -c {0}",
            TestConfigArgumentsTemplate = "run -test -c {0}",
            AssetPatternWindowsX64 = "Xray-windows-64.zip",
            AssetPatternWindowsArm64 = "Xray-windows-arm64-v8a.zip",
            IsPrimary = true,
            InstallMode = PackageInstallMode.Bundled,
            PriorityOrder = 10
        });

        // ── 2. SING-BOX (Universal) ────────────────────────────────────────────
        RegisterDefinition(new CoreDefinition
        {
            Id = "sing-box",
            DisplayName = "sing-box",
            Category = CoreCategory.Universal,
            RepositoryOwner = "SagerNet",
            RepositoryName = "sing-box",
            ReleaseProvider = ReleaseProviderType.GitHub,
            License = "GPL-3.0-or-later",
            ReleaseApiUrl = "https://api.github.com/repos/SagerNet/sing-box/releases",
            WebUrl = "https://github.com/SagerNet/sing-box",
            ExecutableNames = ["sing-box.exe", "sing-box-client.exe", "sing-box"],
            SupportedPlatforms = [TargetOsPlatform.Windows, TargetOsPlatform.Linux, TargetOsPlatform.MacOS],
            SupportedArchitectures = [TargetCpuArchitecture.X64, TargetCpuArchitecture.Arm64],
            Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.Tun | CoreCapabilities.Routing |
                           CoreCapabilities.DnsServer | CoreCapabilities.ProcessRouting | CoreCapabilities.TrafficStatsApi |
                           CoreCapabilities.NativeUrlTest | CoreCapabilities.GeoIpRouting | CoreCapabilities.GeoSiteRouting |
                           CoreCapabilities.RuleSetSrs | CoreCapabilities.UdpFullCone | CoreCapabilities.IPv6 |
                           CoreCapabilities.VlessReality | CoreCapabilities.Hysteria2 | CoreCapabilities.Tuic |
                           CoreCapabilities.Wireguard | CoreCapabilities.ClashApi | CoreCapabilities.Multiprotocol |
                           CoreCapabilities.InsecureTls,
            SupportedProtocols = [ProxyProtocol.Vless, ProxyProtocol.Vmess, ProxyProtocol.Trojan, ProxyProtocol.Shadowsocks, ProxyProtocol.Hysteria, ProxyProtocol.Hysteria2, ProxyProtocol.Tuic, ProxyProtocol.Wireguard, ProxyProtocol.Socks, ProxyProtocol.Http, ProxyProtocol.Naive],
            SupportedTransports = [TransportType.Tcp, TransportType.Ws, TransportType.Grpc, TransportType.HttpUpgrade, TransportType.Quic, TransportType.Xhttp, TransportType.Kcp],
            SupportedSecurities = [SecurityType.None, SecurityType.Tls, SecurityType.Reality],
            ConfigFormat = ConfigFormat.Json,
            VersionCommand = "version",
            VersionRegex = @"sing-box\s+version\s+(\d+\.\d+\.\d+)",
            LaunchArgumentsTemplate = "run -c {0} --disable-color",
            TestConfigArgumentsTemplate = "check -c {0}",
            AssetPatternWindowsX64 = "windows-amd64.zip",
            AssetPatternWindowsArm64 = "windows-arm64.zip",
            IsPrimary = true,
            InstallMode = PackageInstallMode.Bundled,
            PriorityOrder = 20
        });

        // ── 3. MIHOMO (Universal) ──────────────────────────────────────────────
        RegisterDefinition(new CoreDefinition
        {
            Id = "mihomo",
            DisplayName = "Mihomo (Clash Meta)",
            Category = CoreCategory.Universal,
            RepositoryOwner = "MetaCubeX",
            RepositoryName = "mihomo",
            ReleaseProvider = ReleaseProviderType.GitHub,
            License = "GPL-3.0",
            ReleaseApiUrl = "https://api.github.com/repos/MetaCubeX/mihomo/releases",
            WebUrl = "https://github.com/MetaCubeX/mihomo",
            ExecutableNames = ["mihomo-windows-amd64.exe", "mihomo-windows-amd64-compatible.exe", "mihomo-windows-amd64-v1.exe", "mihomo.exe", "clash.exe", "mihomo"],
            SupportedPlatforms = [TargetOsPlatform.Windows, TargetOsPlatform.Linux, TargetOsPlatform.MacOS],
            SupportedArchitectures = [TargetCpuArchitecture.X64, TargetCpuArchitecture.Arm64],
            Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.Tun | CoreCapabilities.Routing |
                           CoreCapabilities.DnsServer | CoreCapabilities.ProcessRouting | CoreCapabilities.TrafficStatsApi |
                           CoreCapabilities.NativeUrlTest | CoreCapabilities.GeoIpRouting | CoreCapabilities.GeoSiteRouting |
                           CoreCapabilities.UdpFullCone | CoreCapabilities.IPv6 | CoreCapabilities.VlessReality |
                           CoreCapabilities.Hysteria2 | CoreCapabilities.Tuic | CoreCapabilities.Wireguard |
                           CoreCapabilities.ClashApi | CoreCapabilities.Multiprotocol,
            SupportedProtocols = [ProxyProtocol.Vless, ProxyProtocol.Vmess, ProxyProtocol.Trojan, ProxyProtocol.Shadowsocks, ProxyProtocol.Hysteria2, ProxyProtocol.Tuic, ProxyProtocol.Wireguard, ProxyProtocol.Socks, ProxyProtocol.Http],
            SupportedTransports = [TransportType.Tcp, TransportType.Ws, TransportType.Grpc, TransportType.HttpUpgrade, TransportType.Quic, TransportType.Xhttp],
            SupportedSecurities = [SecurityType.None, SecurityType.Tls, SecurityType.Reality],
            ConfigFormat = ConfigFormat.Yaml,
            VersionCommand = "-v",
            VersionRegex = @"Mihomo\s+Meta\s+v?(\d+\.\d+\.\d+)",
            LaunchArgumentsTemplate = "-f {0} -d .",
            TestConfigArgumentsTemplate = "-t -f {0} -d .",
            AssetPatternWindowsX64 = "mihomo-windows-amd64",
            AssetPatternWindowsArm64 = "mihomo-windows-arm64",
            IsPrimary = false,
            PriorityOrder = 30
        });

        // ── 4. V2FLY (Universal) ───────────────────────────────────────────────
        RegisterDefinition(new CoreDefinition
        {
            Id = "v2fly",
            DisplayName = "V2Ray (V2Fly)",
            Category = CoreCategory.Universal,
            RepositoryOwner = "v2fly",
            RepositoryName = "v2ray-core",
            ReleaseProvider = ReleaseProviderType.GitHub,
            License = "MIT",
            ReleaseApiUrl = "https://api.github.com/repos/v2fly/v2ray-core/releases",
            WebUrl = "https://github.com/v2fly/v2ray-core",
            ExecutableNames = ["v2ray.exe", "v2ray"],
            SupportedPlatforms = [TargetOsPlatform.Windows, TargetOsPlatform.Linux, TargetOsPlatform.MacOS],
            SupportedArchitectures = [TargetCpuArchitecture.X64, TargetCpuArchitecture.Arm64],
            Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.Routing | CoreCapabilities.DnsServer |
                           CoreCapabilities.TrafficStatsApi | CoreCapabilities.GeoIpRouting | CoreCapabilities.GeoSiteRouting |
                           CoreCapabilities.UdpFullCone | CoreCapabilities.IPv6 | CoreCapabilities.Multiprotocol,
            SupportedProtocols = [ProxyProtocol.Vmess, ProxyProtocol.Vless, ProxyProtocol.Trojan, ProxyProtocol.Shadowsocks, ProxyProtocol.Socks, ProxyProtocol.Http],
            SupportedTransports = [TransportType.Tcp, TransportType.Kcp, TransportType.Ws, TransportType.Grpc, TransportType.HttpUpgrade],
            SupportedSecurities = [SecurityType.None, SecurityType.Tls],
            ConfigFormat = ConfigFormat.Json,
            VersionCommand = "version",
            VersionRegex = @"V2Ray\s+(\d+\.\d+\.\d+)",
            LaunchArgumentsTemplate = "run -c {0}",
            TestConfigArgumentsTemplate = "test -c {0}",
            AssetPatternWindowsX64 = "v2ray-windows-64.zip",
            AssetPatternWindowsArm64 = "v2ray-windows-arm64-v8a.zip",
            IsPrimary = false,
            PriorityOrder = 40
        });

        // ── 5. HYSTERIA 2 (Dedicated) ──────────────────────────────────────────
        RegisterDefinition(new CoreDefinition
        {
            Id = "hysteria2",
            DisplayName = "Hysteria 2",
            Category = CoreCategory.Dedicated,
            RepositoryOwner = "apernet",
            RepositoryName = "hysteria",
            ReleaseProvider = ReleaseProviderType.GitHub,
            License = "MIT",
            ReleaseApiUrl = "https://api.github.com/repos/apernet/hysteria/releases",
            WebUrl = "https://github.com/apernet/hysteria",
            ExecutableNames = ["hysteria-windows-amd64.exe", "hysteria.exe", "hysteria"],
            SupportedPlatforms = [TargetOsPlatform.Windows, TargetOsPlatform.Linux, TargetOsPlatform.MacOS],
            SupportedArchitectures = [TargetCpuArchitecture.X64, TargetCpuArchitecture.Arm64],
            Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.Tun | CoreCapabilities.Hysteria2 |
                           CoreCapabilities.UdpFullCone | CoreCapabilities.IPv6,
            SupportedProtocols = [ProxyProtocol.Hysteria2],
            SupportedTransports = [TransportType.Quic, TransportType.Tcp],
            SupportedSecurities = [SecurityType.Tls],
            ConfigFormat = ConfigFormat.Yaml,
            VersionCommand = "version",
            VersionRegex = @"version\s+v?(\d+\.\d+\.\d+)",
            LaunchArgumentsTemplate = "client -c {0}",
            AssetPatternWindowsX64 = "hysteria-windows-amd64",
            AssetPatternWindowsArm64 = "hysteria-windows-arm64",
            PriorityOrder = 50
        });

        // ── 6. HYSTERIA Legacy v1 (Dedicated) ──────────────────────────────────
        RegisterDefinition(new CoreDefinition
        {
            Id = "hysteria",
            DisplayName = "Hysteria (Legacy)",
            Category = CoreCategory.Dedicated,
            RepositoryOwner = "apernet",
            RepositoryName = "hysteria",
            ReleaseProvider = ReleaseProviderType.GitHub,
            License = "MIT",
            ReleaseApiUrl = "https://api.github.com/repos/apernet/hysteria/releases",
            WebUrl = "https://github.com/apernet/hysteria",
            ExecutableNames = ["hysteria-windows-amd64.exe", "hysteria.exe", "hysteria"],
            SupportedPlatforms = [TargetOsPlatform.Windows, TargetOsPlatform.Linux, TargetOsPlatform.MacOS],
            SupportedArchitectures = [TargetCpuArchitecture.X64],
            Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.UdpFullCone | CoreCapabilities.IPv6,
            SupportedProtocols = [ProxyProtocol.Hysteria],
            SupportedTransports = [TransportType.Quic],
            SupportedSecurities = [SecurityType.Tls],
            ConfigFormat = ConfigFormat.Json,
            VersionCommand = "version",
            LaunchArgumentsTemplate = "client -c {0}",
            PriorityOrder = 55
        });

        // ── 7. NAIVEPROXY (Dedicated) ──────────────────────────────────────────
        RegisterDefinition(new CoreDefinition
        {
            Id = "naiveproxy",
            DisplayName = "NaiveProxy",
            Category = CoreCategory.Dedicated,
            RepositoryOwner = "klzgrad",
            RepositoryName = "naiveproxy",
            ReleaseProvider = ReleaseProviderType.GitHub,
            License = "BSD-3-Clause",
            ReleaseApiUrl = "https://api.github.com/repos/klzgrad/naiveproxy/releases",
            WebUrl = "https://github.com/klzgrad/naiveproxy",
            ExecutableNames = ["naive.exe", "naiveproxy.exe", "naive"],
            SupportedPlatforms = [TargetOsPlatform.Windows, TargetOsPlatform.Linux, TargetOsPlatform.MacOS],
            SupportedArchitectures = [TargetCpuArchitecture.X64, TargetCpuArchitecture.Arm64],
            Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.IPv6,
            SupportedProtocols = [ProxyProtocol.Naive],
            SupportedTransports = [TransportType.Tcp, TransportType.Quic],
            SupportedSecurities = [SecurityType.Tls],
            ConfigFormat = ConfigFormat.Json,
            VersionCommand = "--version",
            LaunchArgumentsTemplate = "{0}",
            AssetPatternWindowsX64 = "naiveproxy-v",
            PriorityOrder = 60
        });

        // ── 8. TUIC (Dedicated) ────────────────────────────────────────────────
        RegisterDefinition(new CoreDefinition
        {
            Id = "tuic",
            DisplayName = "TUIC Client",
            Category = CoreCategory.Dedicated,
            RepositoryOwner = "EAimTY",
            RepositoryName = "tuic",
            ReleaseProvider = ReleaseProviderType.GitHub,
            License = "GPL-3.0",
            ReleaseApiUrl = "https://api.github.com/repos/EAimTY/tuic/releases",
            WebUrl = "https://github.com/EAimTY/tuic",
            ExecutableNames = ["tuic-client.exe", "tuic.exe", "tuic-client"],
            SupportedPlatforms = [TargetOsPlatform.Windows, TargetOsPlatform.Linux, TargetOsPlatform.MacOS],
            SupportedArchitectures = [TargetCpuArchitecture.X64, TargetCpuArchitecture.Arm64],
            Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.Tuic | CoreCapabilities.UdpFullCone | CoreCapabilities.IPv6,
            SupportedProtocols = [ProxyProtocol.Tuic],
            SupportedTransports = [TransportType.Quic],
            SupportedSecurities = [SecurityType.Tls],
            ConfigFormat = ConfigFormat.Json,
            VersionCommand = "-v",
            LaunchArgumentsTemplate = "-c {0}",
            AssetPatternWindowsX64 = "tuic-client-",
            PriorityOrder = 70
        });

        // ── 9. JUICITY (Dedicated) ─────────────────────────────────────────────
        RegisterDefinition(new CoreDefinition
        {
            Id = "juicity",
            DisplayName = "Juicity",
            Category = CoreCategory.Dedicated,
            RepositoryOwner = "juicity",
            RepositoryName = "juicity",
            ReleaseProvider = ReleaseProviderType.GitHub,
            License = "AGPL-3.0",
            ReleaseApiUrl = "https://api.github.com/repos/juicity/juicity/releases",
            WebUrl = "https://github.com/juicity/juicity",
            ExecutableNames = ["juicity-client.exe", "juicity.exe", "juicity-client"],
            SupportedPlatforms = [TargetOsPlatform.Windows, TargetOsPlatform.Linux, TargetOsPlatform.MacOS],
            SupportedArchitectures = [TargetCpuArchitecture.X64, TargetCpuArchitecture.Arm64],
            Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.UdpFullCone | CoreCapabilities.IPv6,
            SupportedProtocols = [ProxyProtocol.Juicity],
            SupportedTransports = [TransportType.Quic],
            SupportedSecurities = [SecurityType.Tls],
            ConfigFormat = ConfigFormat.Json,
            VersionCommand = "version",
            LaunchArgumentsTemplate = "run -c {0}",
            AssetPatternWindowsX64 = "juicity-windows-x86_64",
            PriorityOrder = 80
        });

        // ── 10. BROOK (Dedicated) ──────────────────────────────────────────────
        RegisterDefinition(new CoreDefinition
        {
            Id = "brook",
            DisplayName = "Brook",
            Category = CoreCategory.Dedicated,
            RepositoryOwner = "txthinking",
            RepositoryName = "brook",
            ReleaseProvider = ReleaseProviderType.GitHub,
            License = "GPL-3.0",
            ReleaseApiUrl = "https://api.github.com/repos/txthinking/brook/releases",
            WebUrl = "https://github.com/txthinking/brook",
            ExecutableNames = ["brook_windows_amd64.exe", "brook.exe", "brook"],
            SupportedPlatforms = [TargetOsPlatform.Windows, TargetOsPlatform.Linux, TargetOsPlatform.MacOS],
            SupportedArchitectures = [TargetCpuArchitecture.X64, TargetCpuArchitecture.Arm64],
            Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.UdpFullCone | CoreCapabilities.IPv6,
            SupportedProtocols = [ProxyProtocol.Brook],
            SupportedTransports = [TransportType.Tcp, TransportType.Quic],
            SupportedSecurities = [SecurityType.None, SecurityType.Tls],
            ConfigFormat = ConfigFormat.CustomCli,
            VersionCommand = "--version",
            LaunchArgumentsTemplate = "client {0}",
            AssetPatternWindowsX64 = "brook_windows_amd64.exe",
            DefaultExtractionType = ExtractionType.DirectExecutable,
            PriorityOrder = 90
        });

        // ── 11. MIERU (Dedicated) ──────────────────────────────────────────────
        RegisterDefinition(new CoreDefinition
        {
            Id = "mieru",
            DisplayName = "Mieru",
            Category = CoreCategory.Dedicated,
            RepositoryOwner = "enfein",
            RepositoryName = "mieru",
            ReleaseProvider = ReleaseProviderType.GitHub,
            License = "GPL-3.0",
            ReleaseApiUrl = "https://api.github.com/repos/enfein/mieru/releases",
            WebUrl = "https://github.com/enfein/mieru",
            ExecutableNames = ["mieru.exe", "mieru"],
            SupportedPlatforms = [TargetOsPlatform.Windows, TargetOsPlatform.Linux, TargetOsPlatform.MacOS],
            SupportedArchitectures = [TargetCpuArchitecture.X64],
            Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.UdpFullCone | CoreCapabilities.IPv6,
            SupportedProtocols = [ProxyProtocol.Mieru],
            SupportedTransports = [TransportType.Tcp, TransportType.Quic],
            SupportedSecurities = [SecurityType.None],
            ConfigFormat = ConfigFormat.Json,
            VersionCommand = "version",
            LaunchArgumentsTemplate = "run",
            EnvironmentVariables = new() { { "MIERU_CONFIG_JSON_FILE", "{0}" } },
            AssetPatternWindowsX64 = "mieru_windows_amd64",
            PriorityOrder = 100
        });

        // ── 12. OVERTLS (Dedicated) ────────────────────────────────────────────
        RegisterDefinition(new CoreDefinition
        {
            Id = "overtls",
            DisplayName = "OverTLS",
            Category = CoreCategory.Dedicated,
            RepositoryOwner = "ShadowsocksR-Live",
            RepositoryName = "overtls",
            ReleaseProvider = ReleaseProviderType.GitHub,
            License = "GPL-3.0",
            ReleaseApiUrl = "https://api.github.com/repos/ShadowsocksR-Live/overtls/releases",
            WebUrl = "https://github.com/ShadowsocksR-Live/overtls",
            ExecutableNames = ["overtls-bin.exe", "overtls.exe", "overtls"],
            SupportedPlatforms = [TargetOsPlatform.Windows, TargetOsPlatform.Linux, TargetOsPlatform.MacOS],
            SupportedArchitectures = [TargetCpuArchitecture.X64],
            Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.IPv6,
            SupportedProtocols = [ProxyProtocol.OverTls],
            SupportedTransports = [TransportType.Tcp],
            SupportedSecurities = [SecurityType.Tls],
            ConfigFormat = ConfigFormat.Json,
            VersionCommand = "-V",
            LaunchArgumentsTemplate = "-r client -c {0}",
            AssetPatternWindowsX64 = "overtls-x86_64-pc-windows-msvc",
            PriorityOrder = 110
        });

        // ── 13. SHADOWQUIC (Dedicated) ─────────────────────────────────────────
        RegisterDefinition(new CoreDefinition
        {
            Id = "shadowquic",
            DisplayName = "ShadowQUIC",
            Category = CoreCategory.Dedicated,
            RepositoryOwner = "spongebob888",
            RepositoryName = "shadowquic",
            ReleaseProvider = ReleaseProviderType.GitHub,
            License = "MIT",
            ReleaseApiUrl = "https://api.github.com/repos/spongebob888/shadowquic/releases",
            WebUrl = "https://github.com/spongebob888/shadowquic",
            ExecutableNames = ["shadowquic.exe", "shadowquic"],
            SupportedPlatforms = [TargetOsPlatform.Windows, TargetOsPlatform.Linux, TargetOsPlatform.MacOS],
            SupportedArchitectures = [TargetCpuArchitecture.X64],
            Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.UdpFullCone | CoreCapabilities.IPv6,
            SupportedProtocols = [ProxyProtocol.ShadowQuic],
            SupportedTransports = [TransportType.Quic],
            SupportedSecurities = [SecurityType.Tls],
            ConfigFormat = ConfigFormat.Json,
            VersionCommand = "-v",
            LaunchArgumentsTemplate = "-c {0}",
            AssetPatternWindowsX64 = "shadowquic-windows-amd64",
            PriorityOrder = 120
        });
    }
}
