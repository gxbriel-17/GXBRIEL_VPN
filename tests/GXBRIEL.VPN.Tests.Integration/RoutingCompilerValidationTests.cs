using System.Text.Json.Nodes;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Routing;
using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.CoreAdapters.Routing;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Infrastructure.Database;
using Xunit;

namespace GXBRIEL.VPN.Tests.Integration;

public class RoutingCompilerValidationTests : IDisposable
{
    private readonly string _testDbPath;
    private readonly DatabaseBootstrap _bootstrap;
    private readonly ICuratedServiceStore _serviceStore;
    private readonly SqliteRoutingRepository _repository;
    private readonly string _tempDir;

    public RoutingCompilerValidationTests()
    {
        _testDbPath = Path.Combine(Path.GetTempPath(), $"gxbriel_routing_test_{Guid.NewGuid():N}.db");
        _bootstrap = new DatabaseBootstrap(_testDbPath);
        _bootstrap.InitializeAsync().GetAwaiter().GetResult();

        _serviceStore = new CuratedServiceStore();
        _repository = new SqliteRoutingRepository(_bootstrap, _serviceStore);

        _tempDir = Path.Combine(Path.GetTempPath(), $"gxbriel_routing_cfgs_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (File.Exists(_testDbPath)) File.Delete(_testDbPath); } catch { }
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }

    [Fact]
    public async Task SqliteRoutingRepository_AutoSeedsDefaultPresets()
    {
        var profiles = await _repository.GetAllProfilesAsync();

        Assert.NotEmpty(profiles);
        Assert.Contains(profiles, p => p.PresetType == RoutingPresetType.SmartRussia);
        Assert.Contains(profiles, p => p.PresetType == RoutingPresetType.FullVpn);
        Assert.Contains(profiles, p => p.PresetType == RoutingPresetType.SelectedApps);
        Assert.Contains(profiles, p => p.PresetType == RoutingPresetType.Advanced);

        var defaultProfile = await _repository.GetDefaultProfileAsync();
        Assert.NotNull(defaultProfile);
        Assert.Equal(RoutingPresetType.SmartRussia, defaultProfile.PresetType);
        Assert.True(defaultProfile.Rules.Count > 20, "SmartRussia profile must have curated rules");
    }

    [Theory]
    [InlineData(RoutingPresetType.SmartRussia)]
    [InlineData(RoutingPresetType.FullVpn)]
    [InlineData(RoutingPresetType.SelectedApps)]
    [InlineData(RoutingPresetType.Advanced)]
    public async Task XrayRoutingCompiler_GeneratesValidXrayConfig_ValidatedByXrayCore(RoutingPresetType presetType)
    {
        var dummyNode = new ProxyNode
        {
            Id = "test_node_1",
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

        var xrayAdapter = new XrayCoreAdapter();
        var configJson = await xrayAdapter.GenerateClientConfigJsonAsync(dummyNode, 10808, 10809, profile);

        Assert.NotNull(configJson);
        var parsed = JsonNode.Parse(configJson);
        Assert.NotNull(parsed);
        Assert.NotNull(parsed["routing"]);
        Assert.NotNull(parsed["routing"]!["rules"]);

        // Validate using local xray.exe if present
        var xrayBin = FindLocalXrayBinary();
        if (File.Exists(xrayBin))
        {
            var configPath = Path.Combine(_tempDir, $"xray_config_{presetType}.json");
            await File.WriteAllTextAsync(configPath, configJson);

            var (isValid, output) = await xrayAdapter.ValidateConfigAsync(xrayBin, configPath);
            Assert.True(isValid, $"Xray config validation failed for preset {presetType}: {output}");
        }
    }

    [Theory]
    [InlineData(RoutingPresetType.SmartRussia)]
    [InlineData(RoutingPresetType.FullVpn)]
    [InlineData(RoutingPresetType.SelectedApps)]
    [InlineData(RoutingPresetType.Advanced)]
    public void SingBoxRoutingCompiler_GeneratesValidSingBoxRouteSection(RoutingPresetType presetType)
    {
        var profile = presetType switch
        {
            RoutingPresetType.SmartRussia => RoutingProfileFactory.CreateSmartRussiaProfile(_serviceStore),
            RoutingPresetType.FullVpn => RoutingProfileFactory.CreateFullVpnProfile(_serviceStore),
            RoutingPresetType.SelectedApps => RoutingProfileFactory.CreateSelectedAppsProfile(_serviceStore),
            RoutingPresetType.Advanced => RoutingProfileFactory.CreateAdvancedProfile(_serviceStore),
            _ => throw new ArgumentOutOfRangeException()
        };

        var compiled = SingBoxRoutingCompiler.Compile(profile, ConnectionMode.SystemProxy);

        Assert.NotNull(compiled);
        Assert.NotEmpty(compiled.ConfigJson);
        Assert.True(compiled.AppliedRuleCount > 0);

        var parsed = JsonNode.Parse(compiled.ConfigJson);
        Assert.NotNull(parsed);
        Assert.NotNull(parsed["rules"]);
        Assert.NotNull(parsed["final"]);
    }

    private static string FindLocalXrayBinary()
    {
        var candidatePaths = new[]
        {
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "runtime", "cores", "xray", "versions", "26.7.28", "xray.exe"),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "runtime", "cores", "xray", "versions", "26.7.28", "xray.exe"),
            @"G:\!VS_MY_PROJECT\!GXBRIEL_VPN\runtime\cores\xray\versions\26.7.28\xray.exe"
        };

        return candidatePaths.FirstOrDefault(File.Exists) ?? string.Empty;
    }
}
