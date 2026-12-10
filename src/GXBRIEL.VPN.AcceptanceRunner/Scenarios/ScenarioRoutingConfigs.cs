using GXBRIEL.VPN.Application.Routing;
using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.AcceptanceRunner.Scenarios;

public static class ScenarioRoutingConfigs
{
    public static async Task<int> RunAsync(ArtifactWriter artifacts)
    {
        var store = new CuratedServiceStore();
        var profiles = new[] { RoutingProfileFactory.CreateSmartRussiaProfile(store),
            RoutingProfileFactory.CreateFullVpnProfile(store), RoutingProfileFactory.CreateSelectedAppsProfile(store) };
        var node = new ProxyNode { Protocol = ProxyProtocol.Vless, Address = "192.0.2.1", Port = 443,
            UserId = "b7449c23-7740-4286-905e-518f8e4e6f43", Transport = TransportType.Tcp,
            Security = SecurityType.Tls, Sni = "example.com" };
        try
        {
            foreach (var profile in profiles)
            {
                profile.Rules.Add(new() { IsUserCustom = true, Priority = 600,
                    MatchValue = "example.com", Target = RoutingTarget.Proxy });
                var xray = new XrayCoreAdapter();
                var sing = new SingBoxCoreAdapter();
                foreach (var tun in new[] { false, true })
                {
                    // Xray only supports system proxy; selected applications require sing-box TUN.
                    if (!tun && profile.PresetType != RoutingPresetType.SelectedApps)
                    {
                        var path = Path.Combine(artifacts.OutputDirectory, profile.Id + "-xray.json");
                        await File.WriteAllTextAsync(path, await xray.GenerateClientConfigJsonAsync(node, 19080, 19081, profile));
                        var result = await xray.ValidateConfigAsync(RequiredBinary("GXBRIEL_TEST_XRAY_BINARY"), path);
                        if (!result.IsValid) throw new InvalidOperationException(profile.Id + " Xray: " + result.Output);
                    }
                    if (!tun && profile.PresetType == RoutingPresetType.SelectedApps) continue;
                    var singPath = Path.Combine(artifacts.OutputDirectory, profile.Id + (tun ? "-tun" : "-proxy") + "-sing.json");
                    var config = tun ? await sing.GenerateTunConfigJsonAsync(node, new TunOptions(), profile)
                        : await sing.GenerateClientConfigJsonAsync(node, 19080, 19081, profile);
                    await File.WriteAllTextAsync(singPath, config);
                    var check = await sing.ValidateConfigAsync(RequiredBinary("GXBRIEL_TEST_SINGBOX_BINARY"), singPath);
                    if (!check.IsValid) throw new InvalidOperationException(profile.Id + " sing-box: " + check.Output);
                }
            }
            artifacts.Log("PASS: routing configurations accepted by real Xray and sing-box; no tunnel started.");
            return 0;
        }
        catch (Exception ex) { artifacts.Log("FAIL: " + ex.Message); return 1; }
    }

    private static string RequiredBinary(string variable)
    {
        var path = Environment.GetEnvironmentVariable(variable);
        return File.Exists(path) ? path! : throw new FileNotFoundException("Set " + variable + " to a real core binary.");
    }
}
