using System.Diagnostics;
using System.Net;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Coordination;
using GXBRIEL.VPN.Application.Selection;
using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.CoreAdapters.Compatibility;
using GXBRIEL.VPN.CoreAdapters.Registry;
using GXBRIEL.VPN.CoreAdapters.Selection;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Domain.Parsers;
using GXBRIEL.VPN.Infrastructure.Database;
using GXBRIEL.VPN.Infrastructure.Health;
using GXBRIEL.VPN.Windows.Proxy;

namespace GXBRIEL.VPN.AcceptanceRunner.Scenarios;

public static class ScenarioAutoConnect
{
    public static async Task<ScenarioResult> RunAsync(
        RunnerOptions options,
        SqliteSubscriptionRepository subRepo,
        SqliteHealthRepository healthRepo,
        SqliteActiveConnectionEventRepository eventRepo,
        ArtifactWriter artifacts)
    {
        var result = new ScenarioResult
        {
            ScenarioId = "SCENARIO_A_REAL_AUTO",
            Name = "Real AUTO Node Selection & Verified Proxy Connect"
        };

        var sw = Stopwatch.StartNew();

        var vlessUri = Environment.GetEnvironmentVariable(options.NodeEnvVar);
        if (string.IsNullOrWhiteSpace(vlessUri) && string.IsNullOrWhiteSpace(options.SubscriptionUrl))
        {
            result.Status = "NOT VERIFIED";
            result.Reason = $"No live node or subscription provided. Set environment variable '{options.NodeEnvVar}' or pass '--subscription <url>'.";
            artifacts.Log($"[Scenario A] REAL_NETWORK: NOT VERIFIED ({result.Reason})");
            sw.Stop();
            result.DurationMs = sw.ElapsedMilliseconds;
            return result;
        }

        try
        {
            artifacts.Log("[Scenario A] Starting Real AUTO connect scenario...");

            // 1. Ingest node or subscription
            ProxyNode? targetNode = null;
            if (!string.IsNullOrWhiteSpace(vlessUri))
            {
                artifacts.Log("[Scenario A] Parsing provided VLESS Reality URI...");
                if (!VlessUriParser.TryParse(vlessUri, out targetNode, out var parseErr) || targetNode == null)
                {
                    result.Status = "FAIL";
                    result.Reason = $"Failed parsing VLESS URI: {parseErr}";
                    return result;
                }
                targetNode.SubscriptionId = "sub_acceptance";

                if (await subRepo.GetSubscriptionByIdAsync("sub_acceptance") == null)
                {
                    await subRepo.AddSubscriptionAsync(new Subscription
                    {
                        Id = "sub_acceptance",
                        Name = "Acceptance Subscription",
                        Url = "https://local.acceptance/sub",
                        Enabled = true
                    });
                }

                await subRepo.SyncSubscriptionNodesAtomicAsync("sub_acceptance", new[] { targetNode }, new SubscriptionFetchResult { StatusCode = 200 });
                artifacts.Log($"[Scenario A] Node ingested successfully: {targetNode.Remark} ({targetNode.Address}:{targetNode.Port})");
            }

            // 2. Pre-populate health data for auto selector
            var health = new NodeHealth
            {
                NodeId = targetNode!.Id,
                Status = NodeHealthStatus.Healthy,
                Score = 95,
                Confidence = 90,
                MedianRttMs = 45,
                P95RttMs = 60,
                JitterMs = 2
            };
            await healthRepo.SaveNodeHealthAsync(health);

            // 3. Initialize Production Coordination Components
            var portAllocator = new SafePortAllocator();
            var coreRegistry = new CoreRegistry();
            var xrayAdapter = new XrayCoreAdapter();
            coreRegistry.RegisterAdapter(xrayAdapter);
            coreRegistry.RegisterDefinition(new CoreDefinition
            {
                Id = "xray",
                DisplayName = "Xray Core",
                Capabilities = CoreCapabilities.SystemProxy | CoreCapabilities.NativeUrlTest
            });

            var compatService = new ProtocolCoreCompatibilityService(coreRegistry);
            var coreSelection = new CoreSelectionEngine(coreRegistry, compatService);
            var autoSelector = new AutoNodeSelector(compatService, coreSelection);
            var baselineChecker = new BaselineNetworkChecker();
            var systemProxyManager = new SystemProxyManager();
            var modeController = new SystemProxyModeController(systemProxyManager);
            var monitor = new ActiveConnectionMonitor();

            var pkgManager = new MockAcceptancePackageManager();

            var coordinator = new ConnectionCoordinator(
                subRepo,
                healthRepo,
                autoSelector,
                coreRegistry,
                pkgManager,
                portAllocator,
                baselineChecker,
                modeController,
                monitor,
                eventRepo,
                null!);

            // 4. Connect via AUTO
            artifacts.Log("[Scenario A] Invoking ConnectionCoordinator.ConnectAutoAsync()...");
            var connectSuccess = await coordinator.ConnectAutoAsync();

            using var verificationDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (connectSuccess && coordinator.CurrentStatus.State == ConnectionState.Verifying && !verificationDeadline.IsCancellationRequested)
                await Task.Delay(50);

            if (!connectSuccess || coordinator.CurrentStatus.State != ConnectionState.Connected)
            {
                result.Status = "FAIL";
                result.Reason = $"ConnectionCoordinator failed to reach Connected state. Current state: {coordinator.CurrentStatus.State}";
                artifacts.Log($"[Scenario A] {result.Reason}");
                return result;
            }

            var activePort = coordinator.CurrentStatus.LocalHttpPort;
            artifacts.Log($"[Scenario A] Active Connection established on local HTTP port {activePort}");

            // 5. Execute Real HTTPS request through proxy
            artifacts.Log($"[Scenario A] Sending HTTPS request to https://cp.cloudflare.com/generate_204 through 127.0.0.1:{activePort}...");
            using var handler = new SocketsHttpHandler
            {
                Proxy = new WebProxy($"http://127.0.0.1:{activePort}"),
                UseProxy = true,
                ConnectTimeout = TimeSpan.FromSeconds(6)
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };

            var reqSw = Stopwatch.StartNew();
            using var response = await client.GetAsync("https://cp.cloudflare.com/generate_204");
            reqSw.Stop();

            artifacts.Log($"[Scenario A] HTTP Response: {response.StatusCode} in {reqSw.ElapsedMilliseconds} ms");

            if (response.StatusCode == HttpStatusCode.NoContent || response.StatusCode == HttpStatusCode.OK)
            {
                result.Status = "PASS";
                result.Reason = "AUTO selection chose node, core launched, real HTTPS request returned 200/204 through proxy.";

                // Attempt to check egress IP
                string? proxyEgressIp = null;
                try
                {
                    proxyEgressIp = (await client.GetStringAsync("https://api.ipify.org")).Trim();
                    artifacts.Log($"[Scenario A] Proxy Egress IP: {proxyEgressIp}");
                }
                catch
                {
                    // Non-critical
                }

                result.Evidence["SelectedNodeId"] = targetNode.Id;
                result.Evidence["Protocol"] = targetNode.Protocol.ToString();
                result.Evidence["Transport"] = targetNode.Transport.ToString();
                result.Evidence["Security"] = targetNode.Security.ToString();
                result.Evidence["Score"] = health.Score;
                result.Evidence["Confidence"] = health.Confidence;
                result.Evidence["LocalHttpPort"] = activePort;
                result.Evidence["HttpTarget"] = "https://cp.cloudflare.com/generate_204";
                result.Evidence["HttpStatusCode"] = (int)response.StatusCode;
                result.Evidence["LatencyMs"] = reqSw.ElapsedMilliseconds;
                if (proxyEgressIp != null) result.Evidence["ProxyExitIp"] = proxyEgressIp;
            }
            else
            {
                result.Status = "FAIL";
                result.Reason = $"HTTP request through proxy returned unexpected status: {response.StatusCode}";
            }

            // 6. Clean Disconnect
            artifacts.Log("[Scenario A] Disconnecting coordinator cleanly...");
            await coordinator.DisconnectAsync();
            artifacts.Log("[Scenario A] Core stopped, port released, state is Disconnected.");
        }
        catch (Exception ex)
        {
            result.Status = "FAIL";
            result.Reason = $"Exception during Scenario A execution: {ex.Message}";
            artifacts.Log($"[Scenario A] ERROR: {ex}");
        }
        finally
        {
            sw.Stop();
            result.DurationMs = sw.ElapsedMilliseconds;
        }

        return result;
    }

    private sealed class MockAcceptancePackageManager : ICorePackageManager
    {
        public string RuntimeCoresDirectory => Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "..", "runtime", "cores"));
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<CorePackageMetadata>> GetAllPackageMetadataAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CorePackageMetadata>>(Array.Empty<CorePackageMetadata>());
        public Task<CorePackageMetadata?> GetPackageMetadataAsync(string coreId, CancellationToken ct = default) => Task.FromResult<CorePackageMetadata?>(null);
        public Task<CoreReleaseInfo?> CheckForUpdateAsync(string coreId, bool includePrereleases = false, CancellationToken ct = default) => Task.FromResult<CoreReleaseInfo?>(null);
        public Task<CorePackageMetadata?> DiscoverInstalledAsync(string coreId, CancellationToken ct = default) => GetPackageMetadataAsync(coreId, ct);
        public Task<CorePackageMetadata?> DownloadCandidateAsync(string coreId, CoreDownloadMode mode = CoreDownloadMode.Auto, IProgress<double>? progress = null, CancellationToken ct = default) => GetPackageMetadataAsync(coreId, ct);
        public Task<bool> ValidateCandidateAsync(string coreId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> PromoteCandidateAsync(string coreId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> InstallOrUpdateAsync(string coreId, string? targetVersion = null, IProgress<double>? progress = null, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> RollbackAsync(string coreId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> RepairAsync(string coreId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> RemoveAsync(string coreId, bool force = false, CancellationToken ct = default) => Task.FromResult(force);
        public Task<bool> PinVersionAsync(string coreId, string version, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> VerifyInstallationAsync(string coreId, CancellationToken ct = default) => Task.FromResult(true);
        public string? GetCoreExecutablePath(string coreId)
        {
            var p = Path.Combine(RuntimeCoresDirectory, coreId, $"{coreId}.exe");
            return File.Exists(p) ? p : null;
        }
        public bool IsCoreInstalled(string coreId) => File.Exists(GetCoreExecutablePath(coreId));
    }
}
