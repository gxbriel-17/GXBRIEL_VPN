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
        var result = new ScenarioResult { ScenarioId = "CORE_DOWNLOADS", Name = "VerifiedUniversalCoreInstallations" };
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        try
        {
            var registry = new CoreRegistry();
            var v2fly = new V2FlyCoreAdapter();
            var mihomo = new MihomoCoreAdapter();
            var singBox = new SingBoxCoreAdapter(registry.GetDefinition("sing-box"));
            registry.RegisterAdapter(v2fly);
            registry.RegisterAdapter(mihomo);
            registry.RegisterAdapter(singBox);
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            var manager = new CorePackageManager(Path.Combine(artifacts.OutputDirectory, "cores"), registry,
                new GitHubReleaseProvider(http), new CoreAssetResolver(), http);
            var installed = await manager.InstallOrUpdateAsync("v2fly", ct: deadline.Token);
            var v2flyMetadata = await manager.GetPackageMetadataAsync("v2fly", deadline.Token);
            if (!installed) throw new InvalidOperationException(v2flyMetadata?.Events.LastOrDefault()?.Message ?? "V2Fly installation failed.");
            var v2flyBinary = manager.GetCoreExecutablePath("v2fly")!;
            int v2flyConfigs = 0;
            foreach (var protocol in new[] { ProxyProtocol.Vless, ProxyProtocol.Vmess, ProxyProtocol.Trojan, ProxyProtocol.Shadowsocks })
            {
                var node = new ProxyNode { Protocol = protocol, Address = "192.0.2.1", Port = 443,
                    UserId = "b7449c23-7740-4286-905e-518f8e4e6f43", Password = "acceptance-only-password",
                    SsMethod = protocol == ProxyProtocol.Shadowsocks ? "aes-128-gcm" : null };
                var path = Path.Combine(artifacts.OutputDirectory, $"{protocol}-config.json");
                await File.WriteAllTextAsync(path, await v2fly.GenerateClientConfigJsonAsync(node, 19080, 19081, deadline.Token), deadline.Token);
                var check = await v2fly.ValidateConfigAsync(v2flyBinary, path, deadline.Token);
                if (!check.IsValid) throw new InvalidOperationException(protocol + ": " + check.Output);
                v2flyConfigs++;
            }

            installed = await manager.InstallOrUpdateAsync("mihomo", ct: deadline.Token);
            var mihomoMetadata = await manager.GetPackageMetadataAsync("mihomo", deadline.Token);
            if (!installed) throw new InvalidOperationException(mihomoMetadata?.Events.LastOrDefault()?.Message ?? "Mihomo installation failed.");
            var mihomoBinary = manager.GetCoreExecutablePath("mihomo")!;
            var mihomoConfigs = 0;
            var mihomoNodes = new[]
            {
                new ProxyNode { Protocol = ProxyProtocol.Vless, Security = SecurityType.Reality, Transport = TransportType.Tcp,
                    Address = "192.0.2.1", Port = 443, UserId = "b7449c23-7740-4286-905e-518f8e4e6f43", Sni = "example.com",
                    Flow = "xtls-rprx-vision", PublicKey = "Z_y9o00L8lW1z6ZqL-_Yt5K8Z1jZgV-y71K1j1Z1j1Y", ShortId = "12345678" },
                new ProxyNode { Protocol = ProxyProtocol.Vless, Security = SecurityType.Tls, Transport = TransportType.Xhttp,
                    Address = "192.0.2.1", Port = 443, UserId = "b7449c23-7740-4286-905e-518f8e4e6f43", Sni = "example.com",
                    Host = "example.com", Path = "/xhttp", HeaderType = "auto" },
                new ProxyNode { Protocol = ProxyProtocol.Vmess, Security = SecurityType.Tls, Transport = TransportType.Ws,
                    Address = "192.0.2.1", Port = 443, UserId = "b7449c23-7740-4286-905e-518f8e4e6f43", Host = "example.com", Path = "/ws" },
                new ProxyNode { Protocol = ProxyProtocol.Hysteria2, Security = SecurityType.Tls, Transport = TransportType.Quic,
                    Address = "192.0.2.1", Port = 443, Password = "acceptance-only-password", Sni = "example.com", UpMbps = 10, DownMbps = 50 },
                new ProxyNode { Protocol = ProxyProtocol.Tuic, Security = SecurityType.Tls, Transport = TransportType.Quic,
                    Address = "192.0.2.1", Port = 443, UserId = "b7449c23-7740-4286-905e-518f8e4e6f43",
                    Password = "acceptance-only-password", Sni = "example.com" },
                new ProxyNode { Protocol = ProxyProtocol.Shadowsocks, Security = SecurityType.None, Transport = TransportType.Tcp,
                    Address = "192.0.2.1", Port = 8388, Password = "acceptance-only-password", SsMethod = "aes-128-gcm" }
            };
            foreach (var node in mihomoNodes)
            {
                var path = Path.Combine(artifacts.OutputDirectory, $"mihomo-{node.Protocol}-{node.Transport}-config.json");
                await File.WriteAllTextAsync(path, await mihomo.GenerateClientConfigJsonAsync(node, 19080, 19081, deadline.Token), deadline.Token);
                var check = await mihomo.ValidateConfigAsync(mihomoBinary, path, deadline.Token);
                if (!check.IsValid) throw new InvalidOperationException($"Mihomo {node.Protocol}/{node.Transport}: {check.Output}");
                mihomoConfigs++;
            }

            var batchPath = Path.Combine(artifacts.OutputDirectory, "mihomo-batch-config.json");
            await File.WriteAllTextAsync(batchPath,
                await mihomo.GenerateBatchClientConfigJsonAsync([(mihomoNodes[0], 19080), (mihomoNodes[1], 19081)], deadline.Token), deadline.Token);
            var batchCheck = await mihomo.ValidateConfigAsync(mihomoBinary, batchPath, deadline.Token);
            if (!batchCheck.IsValid) throw new InvalidOperationException($"Mihomo batch listeners: {batchCheck.Output}");
            mihomoConfigs++;

            var tunPath = Path.Combine(artifacts.OutputDirectory, "mihomo-tun-config.json");
            await File.WriteAllTextAsync(tunPath,
                await mihomo.GenerateTunConfigJsonAsync(mihomoNodes[0], new TunOptions(), ct: deadline.Token), deadline.Token);
            var tunCheck = await mihomo.ValidateConfigAsync(mihomoBinary, tunPath, deadline.Token);
            if (!tunCheck.IsValid) throw new InvalidOperationException($"Mihomo TUN config: {tunCheck.Output}");
            mihomoConfigs++;

            installed = await manager.InstallOrUpdateAsync("sing-box", ct: deadline.Token);
            var singBoxMetadata = await manager.GetPackageMetadataAsync("sing-box", deadline.Token);
            if (!installed) throw new InvalidOperationException(singBoxMetadata?.Events.LastOrDefault()?.Message ?? "sing-box installation failed.");
            var singBoxBinary = manager.GetCoreExecutablePath("sing-box")!;
            var singBoxNodes = new[]
            {
                new ProxyNode { Protocol = ProxyProtocol.Hysteria, Security = SecurityType.Tls, Transport = TransportType.Quic,
                    Address = "192.0.2.1", Port = 443, Password = "acceptance-only-password", Sni = "example.com", UpMbps = 10, DownMbps = 50 },
                new ProxyNode { Protocol = ProxyProtocol.Naive, Security = SecurityType.Tls, Transport = TransportType.Tcp,
                    Address = "192.0.2.1", Port = 443, UserId = "acceptance-user", Password = "acceptance-only-password", Sni = "example.com" },
                new ProxyNode { Protocol = ProxyProtocol.Naive, Security = SecurityType.Tls, Transport = TransportType.Quic,
                    Address = "192.0.2.1", Port = 443, UserId = "acceptance-user", Password = "acceptance-only-password", Sni = "example.com" }
            };
            var singBoxConfigs = 0;
            foreach (var node in singBoxNodes)
            {
                var path = Path.Combine(artifacts.OutputDirectory, $"sing-box-{node.Protocol}-{node.Transport}-config.json");
                await File.WriteAllTextAsync(path, await singBox.GenerateClientConfigJsonAsync(node, 19080, 19081, deadline.Token), deadline.Token);
                var check = await singBox.ValidateConfigAsync(singBoxBinary, path, deadline.Token);
                if (!check.IsValid) throw new InvalidOperationException($"sing-box {node.Protocol}/{node.Transport}: {check.Output}");
                singBoxConfigs++;
            }

            result.Status = "PASS";
            result.Reason = "Official V2Fly, Mihomo, and sing-box downloads, archive SHA-256, version command, generated config validation and promotion verified.";
            result.Evidence["V2FlyVersion"] = v2flyMetadata!.CurrentVersion!;
            result.Evidence["V2FlyExecutableSha256"] = v2flyMetadata.CurrentExecutableSha256!;
            result.Evidence["V2FlyValidatedConfigs"] = v2flyConfigs;
            result.Evidence["MihomoVersion"] = mihomoMetadata!.CurrentVersion!;
            result.Evidence["MihomoExecutableSha256"] = mihomoMetadata.CurrentExecutableSha256!;
            result.Evidence["MihomoValidatedConfigs"] = mihomoConfigs;
            result.Evidence["SingBoxVersion"] = singBoxMetadata!.CurrentVersion!;
            result.Evidence["SingBoxExecutableSha256"] = singBoxMetadata.CurrentExecutableSha256!;
            result.Evidence["SingBoxValidatedConfigs"] = singBoxConfigs;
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
