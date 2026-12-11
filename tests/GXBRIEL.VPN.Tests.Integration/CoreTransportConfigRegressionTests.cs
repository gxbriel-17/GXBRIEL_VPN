using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Integration;

public sealed class CoreTransportConfigRegressionTests
{
    [SkippableFact]
    public async Task UserDatabase_RealityAndXhttpNodesPassInstalledCoreConfigValidation()
    {
        var dbPath = Environment.GetEnvironmentVariable("GXBRIEL_TEST_PROFILE_DB");
        Skip.If(string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath),
            "Set GXBRIEL_TEST_PROFILE_DB to a disposable database copy for local node validation.");

        var bootstrap = new GXBRIEL.VPN.Infrastructure.Database.DatabaseBootstrap(dbPath!);
        await bootstrap.InitializeAsync();
        var repository = new GXBRIEL.VPN.Infrastructure.Database.SqliteSubscriptionRepository(bootstrap);
        var nodes = (await repository.GetAllNodesAsync())
            .Where(node => node.Security == SecurityType.Reality || node.Transport == TransportType.Xhttp)
            .ToArray();
        var adapters = new ICoreAdapter[] { new XrayCoreAdapter(), new SingBoxCoreAdapter() };
        var validated = 0;

        foreach (var node in nodes)
        {
            foreach (var adapter in adapters.Where(adapter => adapter.Supports(node)))
            {
                var version = adapter.CoreId == "xray" ? "26.7.28" : "1.13.19";
                var executableName = adapter.CoreId == "xray" ? "xray.exe" : "sing-box.exe";
                var binaryPath = FindInstalledCore(adapter.CoreId, version, executableName);
                Skip.If(string.IsNullOrWhiteSpace(binaryPath), $"{adapter.CoreId} core is not installed on this machine.");

                var (valid, output) = await ValidateAsync(adapter, binaryPath!, node);

                Assert.True(valid, $"Core {adapter.CoreId} rejected stored node {node.Id}: {output}");
                validated++;
            }
        }

        Assert.True(validated > 0, "The database copy contains no Reality or XHTTP nodes supported by an installed core.");
    }

    [Theory]
    [InlineData("26.7.28")]
    [InlineData("26.11.9")]
    public async Task Xray_AcceptsXhttpWithUnsetSubscriptionMode(string version)
    {
        var binaryPath = FindInstalledCore("xray", version, "xray.exe");
        Skip.If(string.IsNullOrWhiteSpace(binaryPath), "Xray core is not installed on this machine.");

        var adapter = new XrayCoreAdapter();
        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vless,
            Address = "example.com",
            Port = 8010,
            UserId = "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
            Security = SecurityType.Tls,
            Transport = TransportType.Xhttp,
            Sni = "example.com",
            Host = "example.com",
            HeaderType = "none"
        };

        var (valid, output) = await ValidateAsync(adapter, binaryPath!, node);

        Assert.True(valid, output);
    }

    [Theory]
    [InlineData("xray", "26.7.28")]
    [InlineData("xray", "26.11.9")]
    [InlineData("sing-box", "1.13.19")]
    [InlineData("sing-box", "1.14.8")]
    public async Task InstalledCore_AcceptsVlessRealityConfig(string coreId, string version)
    {
        var executableName = coreId == "xray" ? "xray.exe" : "sing-box.exe";
        var binaryPath = FindInstalledCore(coreId, version, executableName);
        Skip.If(string.IsNullOrWhiteSpace(binaryPath), $"{coreId} core is not installed on this machine.");

        var node = new ProxyNode
        {
            Protocol = ProxyProtocol.Vless,
            Address = "example.com",
            Port = 443,
            UserId = "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
            Security = SecurityType.Reality,
            Transport = TransportType.Tcp,
            Sni = "www.example.com",
            FingerprintTls = "firefox",
            PublicKey = "Z_y9o00L8lW1z6ZqL-_Yt5K8Z1jZgV-y71K1j1Z1j1Y",
            ShortId = "12345678",
            Flow = "xtls-rprx-vision"
        };

        ICoreAdapter adapter = coreId == "xray" ? new XrayCoreAdapter() : new SingBoxCoreAdapter();
        var (valid, output) = await ValidateAsync(adapter, binaryPath!, node);

        Assert.True(valid, output);
    }

    private static async Task<(bool Valid, string Output)> ValidateAsync(
        ICoreAdapter adapter,
        string binaryPath,
        ProxyNode node)
    {
        var configPath = Path.Combine(Path.GetTempPath(), $"gxbriel_core_config_{Guid.NewGuid():N}.json");
        try
        {
            var json = await adapter.GenerateClientConfigJsonAsync(node, 10808, 10809);
            await File.WriteAllTextAsync(configPath, json);
            return await adapter.ValidateConfigAsync(binaryPath, configPath);
        }
        finally
        {
            try { File.Delete(configPath); } catch { }
        }
    }

    private static string? FindInstalledCore(string coreId, string version, string executableName)
    {
        var candidates = new List<string?>
        {
            Environment.GetEnvironmentVariable($"GXBRIEL_{coreId.Replace('-', '_').ToUpperInvariant()}_PATH"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "GXBRIEL_VPN", "runtime", "cores", coreId, "versions", version, executableName)
        };

        var versionRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "GXBRIEL_VPN", "runtime", "cores", coreId, "versions");
        if (Directory.Exists(versionRoot))
        {
            candidates.AddRange(Directory.EnumerateDirectories(versionRoot, $"{version}*")
                .Select(directory => Path.Combine(directory, executableName)));
        }

        return candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path));
    }
}
