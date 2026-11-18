using System.IO;
using System.Text.Json;
using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.CoreAdapters.PackageManager;
using GXBRIEL.VPN.CoreAdapters.Registry;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.AcceptanceRunner.Scenarios;

public static class ScenarioCoreDownloads
{
    public static async Task<int> RunAsync(ArtifactWriter artifacts)
    {
        var result = new ScenarioResult { ScenarioId = "CORE_DOWNLOADS", Name = "VerifiedV2FlyInstallation" };
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        try
        {
            var registry = new CoreRegistry();
            var adapter = new V2FlyCoreAdapter();
            registry.RegisterAdapter(adapter);
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            var manager = new CorePackageManager(Path.Combine(artifacts.OutputDirectory, "cores"), registry,
                new GitHubReleaseProvider(http), new CoreAssetResolver(), http);
            var installed = await manager.InstallOrUpdateAsync("v2fly", ct: deadline.Token);
            var metadata = await manager.GetPackageMetadataAsync("v2fly", deadline.Token);
            if (!installed) throw new InvalidOperationException(metadata?.Events.LastOrDefault()?.Message ?? "Installation failed.");

            var binary = manager.GetCoreExecutablePath("v2fly")!;
            int checkedConfigs = 0;
            foreach (var protocol in new[] { ProxyProtocol.Vless, ProxyProtocol.Vmess, ProxyProtocol.Trojan, ProxyProtocol.Shadowsocks })
            {
                var node = new ProxyNode { Protocol = protocol, Address = "192.0.2.1", Port = 443,
                    UserId = "b7449c23-7740-4286-905e-518f8e4e6f43", Password = "acceptance-only-password",
                    SsMethod = protocol == ProxyProtocol.Shadowsocks ? "aes-128-gcm" : null };
                var path = Path.Combine(artifacts.OutputDirectory, $"{protocol}-config.json");
                await File.WriteAllTextAsync(path, await adapter.GenerateClientConfigJsonAsync(node, 19080, 19081, deadline.Token), deadline.Token);
                var check = await adapter.ValidateConfigAsync(binary, path, deadline.Token);
                if (!check.IsValid) throw new InvalidOperationException(protocol + ": " + check.Output);
                checkedConfigs++;
            }
            result.Status = "PASS";
            result.Reason = "Official download, archive SHA-256, version command, generated configuration smoke test and promotion verified.";
            result.Evidence["Version"] = metadata!.CurrentVersion!;
            result.Evidence["ExecutableSha256"] = metadata.CurrentExecutableSha256!;
            result.Evidence["ValidatedConfigs"] = checkedConfigs;
        }
        catch (Exception error)
        {
            result.Status = "FAIL";
            result.Reason = error.Message;
        }
        artifacts.Log(result.Status + ": " + result.Reason);
        await File.WriteAllTextAsync(Path.Combine(artifacts.OutputDirectory, "core-download-acceptance.json"),
            JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
        return result.Status == "PASS" ? 0 : 1;
    }
}
