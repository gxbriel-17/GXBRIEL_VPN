using System.Text.Json.Nodes;
using GXBRIEL.VPN.Application.Routing;
using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Integration;

public class SingBoxCliValidationIntegrationTests : IDisposable
{
    private readonly CuratedServiceStore _serviceStore;
    private readonly string _tempDir;

    public SingBoxCliValidationIntegrationTests()
    {
        _serviceStore = new CuratedServiceStore();
        _tempDir = Path.Combine(Path.GetTempPath(), $"gxbriel_singbox_val_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }

    [Theory]
    [InlineData(RoutingPresetType.SmartRussia)]
    [InlineData(RoutingPresetType.FullVpn)]
    [InlineData(RoutingPresetType.SelectedApps)]
    [InlineData(RoutingPresetType.Advanced)]
    public async Task SingBoxAdapter_GeneratesValidConfig_ValidatedBySingBoxCli(RoutingPresetType presetType)
    {
        var dummyNode = new ProxyNode
        {
            Id = "singbox_test_node",
            Protocol = ProxyProtocol.Vless,
            Address = "1.2.3.4",
            Port = 443,
            UserId = Guid.NewGuid().ToString(),
            Security = SecurityType.Reality,
            FingerprintTls = "chrome",
            PublicKey = "Z_y9o00L8lW1z6ZqL-_Yt5K8Z1jZgV-y71K1j1Z1j1Y",
            ShortId = "1234abcd",
            Transport = TransportType.Tcp
        };

        var profile = presetType switch
        {
            RoutingPresetType.SmartRussia => RoutingProfileFactory.CreateSmartRussiaProfile(_serviceStore),
            RoutingPresetType.FullVpn => RoutingProfileFactory.CreateFullVpnProfile(_serviceStore),
            RoutingPresetType.SelectedApps => RoutingProfileFactory.CreateSelectedAppsProfile(_serviceStore),
            RoutingPresetType.Advanced => RoutingProfileFactory.CreateAdvancedProfile(_serviceStore),
            _ => throw new ArgumentOutOfRangeException()
        };

        var adapter = new SingBoxCoreAdapter();
        var configJson = await adapter.GenerateClientConfigJsonAsync(dummyNode, 10808, 10809, profile);

        Assert.NotNull(configJson);
        var parsed = JsonNode.Parse(configJson);
        Assert.NotNull(parsed);

        var singBoxBin = FindSingBoxBinary();
        if (File.Exists(singBoxBin))
        {
            var configPath = Path.Combine(_tempDir, $"singbox_config_{presetType}.json");
            await File.WriteAllTextAsync(configPath, configJson);

            var (isValid, output) = await adapter.ValidateConfigAsync(singBoxBin, configPath);
            Assert.True(isValid, $"sing-box check failed for preset {presetType}: {output}");
        }
    }

    private static string FindSingBoxBinary()
    {
        var candidatePaths = new[]
        {
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "runtime", "cores", "sing-box", "versions", "1.13.19", "sing-box.exe"),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "runtime", "cores", "sing-box", "versions", "1.13.19", "sing-box.exe"),
            @"G:\!VS_MY_PROJECT\!GXBRIEL_VPN\runtime\cores\sing-box\versions\1.13.19\sing-box.exe"
        };

        return candidatePaths.FirstOrDefault(File.Exists) ?? string.Empty;
    }
}
