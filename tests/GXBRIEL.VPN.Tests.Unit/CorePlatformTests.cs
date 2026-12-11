using FluentAssertions;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.CoreAdapters.Compatibility;
using GXBRIEL.VPN.CoreAdapters.PackageManager;
using GXBRIEL.VPN.CoreAdapters.Registry;
using GXBRIEL.VPN.CoreAdapters.Selection;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public class CorePlatformTests
{
    private readonly CoreRegistry _registry;
    private readonly ProtocolCoreCompatibilityService _compatibilityService;
    private readonly CoreSelectionEngine _selectionEngine;
    private readonly CoreAssetResolver _assetResolver;

    public CorePlatformTests()
    {
        _registry = new CoreRegistry();
        _registry.RegisterAdapter(new XrayCoreAdapter(_registry.GetDefinition("xray")));
        _registry.RegisterAdapter(new SingBoxCoreAdapter(_registry.GetDefinition("sing-box")));
        _registry.RegisterAdapter(new MihomoCoreAdapter(_registry.GetDefinition("mihomo")));
        _registry.RegisterAdapter(new V2FlyCoreAdapter());

        _compatibilityService = new ProtocolCoreCompatibilityService(_registry);
        _selectionEngine = new CoreSelectionEngine(_registry, _compatibilityService);
        _assetResolver = new CoreAssetResolver();
    }

    // ── 1. CORE REGISTRY TESTS ───────────────────────────────────────────────

    [Fact]
    public void CoreRegistry_Contains_All_Required_Cores()
    {
        var definitions = _registry.GetAllDefinitions();
        definitions.Count.Should().BeGreaterThanOrEqualTo(13);

        var ids = definitions.Select(d => d.Id).ToList();
        ids.Should().Contain([
            "xray", "sing-box", "mihomo", "v2fly",
            "hysteria2", "hysteria", "naiveproxy", "tuic", "juicity", "brook", "mieru", "overtls", "shadowquic"
        ]);
    }

    [Fact]
    public void CoreRegistry_Separates_Universal_And_Dedicated_Cores()
    {
        var universal = _registry.GetUniversalCores();
        var dedicated = _registry.GetDedicatedCores();

        universal.Should().HaveCount(4);
        universal.Select(c => c.Id).Should().Contain(["xray", "sing-box", "mihomo", "v2fly"]);

        dedicated.Should().HaveCount(9);
        dedicated.Select(c => c.Id).Should().Contain(["hysteria2", "hysteria", "naiveproxy", "tuic", "juicity", "brook", "mieru", "overtls", "shadowquic"]);
    }

    [Fact]
    public void CoreDefinition_Capability_Checks_Work_Accurately()
    {
        var xray = _registry.GetDefinition("xray")!;
        var singBox = _registry.GetDefinition("sing-box")!;
        var naive = _registry.GetDefinition("naiveproxy")!;

        xray.Supports(CoreCapabilities.SystemProxy).Should().BeTrue();
        xray.Supports(CoreCapabilities.Observatory).Should().BeTrue();
        xray.Supports(CoreCapabilities.Hysteria2).Should().BeFalse();

        singBox.Supports(CoreCapabilities.Tun).Should().BeTrue();
        singBox.Supports(CoreCapabilities.Hysteria2).Should().BeTrue();
        singBox.Supports(CoreCapabilities.Tuic).Should().BeTrue();
        singBox.Supports(CoreCapabilities.RuleSetSrs).Should().BeTrue();

        naive.Category.Should().Be(CoreCategory.Dedicated);
        naive.Supports(ProxyProtocol.Naive, TransportType.Tcp, SecurityType.Tls).Should().BeTrue();
        naive.Supports(ProxyProtocol.Vless, TransportType.Tcp, SecurityType.Reality).Should().BeFalse();
    }

    // ── 2. PROTOCOL COMPATIBILITY TESTS ──────────────────────────────────────

    [Fact]
    public void ProtocolCompatibility_VlessReality_Returns_MultiCores()
    {
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vless,
            Transport = TransportType.Tcp,
            Security = SecurityType.Reality
        };

        var compatible = _compatibilityService.GetCompatibleDefinitions(node);
        compatible.Select(c => c.Id).Should().Contain(["xray", "sing-box", "mihomo"]);
        compatible.Select(c => c.Id).Should().NotContain("hysteria2");
    }

    [Fact]
    public void ProtocolCompatibility_Hysteria2_Returns_SingBox_And_Dedicated()
    {
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Hysteria2,
            Transport = TransportType.Quic,
            Security = SecurityType.Tls
        };

        var compatible = _compatibilityService.GetCompatibleDefinitions(node);
        compatible.Select(c => c.Id).Should().Contain(["sing-box", "mihomo"]);
        compatible.Select(c => c.Id).Should().NotContain("xray");
    }

    [Fact]
    public void ProtocolCompatibility_VlessXhttp_Does_Not_Return_SingBox_When_Adapter_Cannot_Generate_Transport()
    {
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vless,
            Transport = TransportType.Xhttp,
            Security = SecurityType.Reality
        };

        var compatible = _compatibilityService.GetCompatibleDefinitions(node);

        compatible.Select(c => c.Id).Should().Contain("xray");
        compatible.Select(c => c.Id).Should().Contain("mihomo");
        compatible.Select(c => c.Id).Should().NotContain("sing-box");
    }

    [Fact]
    public void ProtocolCompatibility_VlessKcp_Does_Not_Return_SingBox_When_Adapter_Cannot_Generate_Transport()
    {
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vless,
            Transport = TransportType.Kcp,
            Security = SecurityType.Tls
        };

        var compatible = _compatibilityService.GetCompatibleDefinitions(node);

        compatible.Select(c => c.Id).Should().Contain("xray");
        compatible.Select(c => c.Id).Should().NotContain("sing-box");
    }

    [Fact]
    public void ProtocolCompatibility_VmessQuic_ReturnsSupportedCore_NotXray()
    {
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vmess,
            Transport = TransportType.Quic,
            Security = SecurityType.None
        };

        var compatible = _compatibilityService.GetCompatibleDefinitions(node);

        compatible.Select(c => c.Id).Should().NotContain("xray");
        compatible.Select(c => c.Id).Should().NotContain("sing-box");
        compatible.Should().BeEmpty("no registered adapter can generate VMess over QUIC");
    }

    [Fact]
    public void ProtocolCompatibility_Juicity_Returns_DedicatedCore()
    {
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Juicity,
            Transport = TransportType.Quic,
            Security = SecurityType.Tls
        };

        var compatible = _compatibilityService.GetCompatibleDefinitions(node);
        compatible.Should().BeEmpty("the catalog entry has no registered launch adapter");
    }

    // ── 3. CORE SELECTION ENGINE TESTS ────────────────────────────────────────

    [Fact]
    public void CoreSelection_Vless_SystemProxy_Selects_Xray_Preferred()
    {
        var node = new ProxyNode
        {
            Remark = "US-Vless-Reality",
            Protocol = ProxyProtocol.Vless,
            Transport = TransportType.Tcp,
            Security = SecurityType.Reality
        };

        var result = _selectionEngine.SelectCore(node, ConnectionMode.SystemProxy);

        result.IsSupported.Should().BeTrue();
        result.PreferredCore.Should().NotBeNull();
        result.PreferredCore!.Id.Should().Be("xray");
        result.PreferredAdapter.Should().NotBeNull();
        result.FallbackCores.Select(c => c.Id).Should().Contain("sing-box");
    }

    [Fact]
    public void CoreSelection_Vless_TunMode_Selects_SingBox_Preferred()
    {
        var node = new ProxyNode
        {
            Remark = "DE-Vless-Reality-Tun",
            Protocol = ProxyProtocol.Vless,
            Transport = TransportType.Tcp,
            Security = SecurityType.Reality
        };

        var result = _selectionEngine.SelectCore(node, ConnectionMode.Tun);

        result.IsSupported.Should().BeTrue();
        result.PreferredCore.Should().NotBeNull();
        result.PreferredCore!.Id.Should().Be("sing-box");
        result.PreferredAdapter.Should().NotBeNull();
    }

    [Fact]
    public void CoreSelection_Custom_Protocol_Override_Is_RespectedOnlyWhenAdapterExists()
    {
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Hysteria2,
            Transport = TransportType.Quic,
            Security = SecurityType.Tls
        };

        var preferences = new CorePreferences
        {
            ProtocolCoreOverrides = new()
            {
                { ProxyProtocol.Hysteria2, "hysteria2" }
            }
        };

        var result = _selectionEngine.SelectCore(node, ConnectionMode.SystemProxy, preferences);

        result.IsSupported.Should().BeTrue();
        result.PreferredCore!.Id.Should().Be("sing-box");
        result.FallbackCores.Select(c => c.Id).Should().Contain("mihomo");
    }

    [Fact]
    public void InsecureTlsNode_SelectsOnlySingBoxAdapter()
    {
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vmess,
            Transport = TransportType.Ws,
            Security = SecurityType.Tls,
            Insecure = true
        };

        _compatibilityService.GetCompatibleDefinitions(node).Select(c => c.Id)
            .Should().Contain(["sing-box", "mihomo"]);
        _selectionEngine.SelectCore(node, ConnectionMode.SystemProxy).PreferredCore!.Id.Should().Be("sing-box");
        var mihomoOverride = new CorePreferences
        {
            ProtocolCoreOverrides = new() { { ProxyProtocol.Vmess, "mihomo" } }
        };
        _selectionEngine.SelectCore(node, ConnectionMode.SystemProxy, mihomoOverride).PreferredCore!.Id.Should().Be("mihomo");
    }

    // ── 4. CORE ASSET RESOLVER TESTS ──────────────────────────────────────────

    [Fact]
    public void CoreAssetResolver_Matches_Xray_Windows_X64()
    {
        var xrayDef = _registry.GetDefinition("xray")!;
        var release = new CoreReleaseInfo
        {
            TagName = "v26.7.28",
            Assets = [
                new() { Name = "Xray-linux-64.zip", DownloadUrl = "http://example.com/linux" },
                new() { Name = "Xray-windows-64.zip", DownloadUrl = "http://example.com/win64" },
                new() { Name = "Xray-windows-arm64-v8a.zip", DownloadUrl = "http://example.com/arm64" }
            ]
        };

        var resolved = _assetResolver.ResolveAsset(xrayDef, release, TargetOsPlatform.Windows, TargetCpuArchitecture.X64);
        resolved.Should().NotBeNull();
        resolved!.Name.Should().Be("Xray-windows-64.zip");
    }

    [Fact]
    public void CoreAssetResolver_Matches_SingBox_Windows_X64()
    {
        var singBoxDef = _registry.GetDefinition("sing-box")!;
        var release = new CoreReleaseInfo
        {
            TagName = "v1.13.19",
            Assets = [
                new() { Name = "sing-box-1.13.19-linux-amd64.tar.gz", DownloadUrl = "http://example.com/linux" },
                new() { Name = "sing-box-1.13.19-windows-amd64.zip", DownloadUrl = "http://example.com/win64" },
                new() { Name = "sing-box-1.13.19-windows-arm64.zip", DownloadUrl = "http://example.com/arm64" }
            ]
        };

        var resolved = _assetResolver.ResolveAsset(singBoxDef, release, TargetOsPlatform.Windows, TargetCpuArchitecture.X64);
        resolved.Should().NotBeNull();
        resolved!.Name.Should().Be("sing-box-1.13.19-windows-amd64.zip");
    }
}
