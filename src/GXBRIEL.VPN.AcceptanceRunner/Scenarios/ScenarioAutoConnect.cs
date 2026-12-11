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
        ConnectionCoordinator? coordinator = null;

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
        if (string.IsNullOrWhiteSpace(vlessUri))
        {
            result.Status = "NOT VERIFIED";
            result.Reason = "This scenario currently requires a single VLESS node URI; subscription values are not logged or imported by the runner.";
            artifacts.Log("[Scenario A] REAL_NETWORK: NOT VERIFIED (a single VLESS URI was not supplied; subscription value redacted).");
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
                if (!VlessUriParser.TryParse(vlessUri, out targetNode, out _) || targetNode == null)
                {
                    result.Status = "FAIL";
                    result.Reason = "Failed parsing the supplied VLESS node. The URI value was omitted from diagnostics.";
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
                artifacts.Log($"[Scenario A] Parsed tuple: {targetNode.Protocol}/{targetNode.Transport}/{targetNode.Security}; excluded={targetNode.IsExcluded}; parsed={targetNode.ParsedSuccessfully}; runnable={targetNode.IsRunnableByInstalledCore}.");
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
            coreRegistry.RegisterAdapter(new SingBoxCoreAdapter());
            coreRegistry.RegisterAdapter(new MihomoCoreAdapter());
            coreRegistry.RegisterAdapter(new V2FlyCoreAdapter());

            var compatService = new ProtocolCoreCompatibilityService(coreRegistry);
            var coreSelection = new CoreSelectionEngine(coreRegistry, compatService);
            var autoSelector = new AutoNodeSelector(compatService, coreSelection);
            var storedNodes = await subRepo.GetAllNodesAsync();
            var storedHealth = await healthRepo.GetAllNodeHealthAsync();
            var storedSubscriptions = (await subRepo.GetAllSubscriptionsAsync()).ToDictionary(s => s.Id, s => s);
            var preflight = autoSelector.SelectBestNode(storedNodes, storedHealth, storedSubscriptions,
                new AutoSelectionOptions(), ConnectionMode.SystemProxy);
            var rejected = string.Join("; ", preflight.RankedCandidates
                .Where(candidate => candidate.Eligibility is not (CandidateEligibility.Eligible or CandidateEligibility.EligibleUnknownFallback))
                .Select(candidate => $"{candidate.Eligibility}: {candidate.RejectedReason}"));
            artifacts.Log($"[Scenario A] AUTO preflight: nodes={storedNodes.Count}; selected={preflight.SelectedNode != null}; compatibleCore={preflight.SelectedCoreId ?? "none"}; rejected={rejected}");
            var baselineChecker = new BaselineNetworkChecker();
            var systemProxyManager = new SystemProxyManager();
            var modeController = new SystemProxyModeController(systemProxyManager);
            var monitor = new ActiveConnectionMonitor();

            var pkgManager = new MockAcceptancePackageManager();

            coordinator = new ConnectionCoordinator(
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
                result.Reason = $"ConnectionCoordinator failed to reach Connected state. Current state: {coordinator.CurrentStatus.State}. Details: {RedactSensitiveDiagnostic(coordinator.CurrentStatus.StatusDetails ?? string.Empty)}";
                artifacts.Log($"[Scenario A] {result.Reason}");
                return result;
            }

            var activePort = coordinator.CurrentStatus.LocalHttpPort;
            artifacts.Log($"[Scenario A] Active Connection established on local HTTP port {activePort}");

            // 5. Execute Real HTTPS request through proxy
            var verificationTargets = new[]
            {
                "https://cp.cloudflare.com/generate_204",
                "https://www.google.com/generate_204"
            };
            using var handler = new SocketsHttpHandler
            {
                Proxy = new WebProxy($"http://127.0.0.1:{activePort}"),
                UseProxy = true,
                ConnectTimeout = TimeSpan.FromSeconds(6)
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };

            HttpResponseMessage? response = null;
            string? verifiedTarget = null;
            string lastFailureType = "NoSuccessfulResponse";
            var reqSw = Stopwatch.StartNew();
            foreach (var target in verificationTargets)
            {
                try
                {
                    var candidateResponse = await client.GetAsync(target);
                    if (candidateResponse.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.OK)
                    {
                        response = candidateResponse;
                        verifiedTarget = target;
                        break;
                    }

                    lastFailureType = $"HttpStatus{(int)candidateResponse.StatusCode}";
                    candidateResponse.Dispose();
                }
                catch (HttpRequestException ex)
                {
                    lastFailureType = ex.GetType().Name;
                }
            }
            reqSw.Stop();

            if (response == null)
            {
                result.Status = "FAIL";
                result.Reason = $"No HTTPS verification target succeeded through the proxy ({lastFailureType}).";
                artifacts.Log($"[Scenario A] {result.Reason}");
                return result;
            }

            using (response)
            {
                artifacts.Log($"[Scenario A] HTTP Response: {response.StatusCode} in {reqSw.ElapsedMilliseconds} ms");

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
                result.Evidence["HttpTarget"] = verifiedTarget!;
                result.Evidence["HttpStatusCode"] = (int)response.StatusCode;
                result.Evidence["LatencyMs"] = reqSw.ElapsedMilliseconds;
                if (proxyEgressIp != null) result.Evidence["ProxyExitIp"] = proxyEgressIp;
            }

            // 6. Clean Disconnect
            artifacts.Log("[Scenario A] Disconnecting coordinator cleanly...");
            await coordinator.DisconnectAsync();
            artifacts.Log("[Scenario A] Core stopped, port released, state is Disconnected.");
        }
        catch (Exception ex)
        {
            result.Status = "FAIL";
            result.Reason = $"Exception during Scenario A execution ({ex.GetType().Name}); sensitive inputs are omitted.";
            artifacts.Log($"[Scenario A] ERROR: {ex.GetType().Name}; details redacted.");
        }
        finally
        {
            if (coordinator != null)
            {
                try
                {
                    try { await coordinator.DisconnectAsync(); }
                    finally { await coordinator.DisposeAsync(); }
                }
                catch (Exception cleanupError)
                {
                    result.Status = "FAIL";
                    result.Reason = $"Could not cleanly restore the VPN after the real-network scenario ({cleanupError.GetType().Name}).";
                    artifacts.Log($"[Scenario A] CRITICAL CLEANUP ERROR: {cleanupError.GetType().Name}; details redacted.");
                }
            }
            sw.Stop();
            result.DurationMs = sw.ElapsedMilliseconds;
        }

        return result;
    }

    private static string RedactSensitiveDiagnostic(string value)
    {
        var redacted = System.Text.RegularExpressions.Regex.Replace(value,
            @"(?i)(?:vless|vmess|trojan|ss|hysteria2|tuic)://[^\s'\""<>]+", "[node URI redacted]");
        redacted = System.Text.RegularExpressions.Regex.Replace(redacted,
            @"\b[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}\b", "[credential redacted]");
        redacted = System.Text.RegularExpressions.Regex.Replace(redacted,
            @"(?i)(password|passwd|secret|token|uuid)\s*[:=]\s*[^\s,;]+", "$1=[redacted]");
        return redacted;
    }

    private sealed class MockAcceptancePackageManager : ICorePackageManager
    {
        public string RuntimeCoresDirectory => Environment.GetEnvironmentVariable("GXBRIEL_ACCEPTANCE_CORE_DIR") is { Length: > 0 } configuredDirectory
            ? Path.GetFullPath(configuredDirectory)
            : Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "..", "runtime", "cores"));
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
            var coreDirectory = Path.Combine(RuntimeCoresDirectory, coreId);
            var legacyPath = Path.Combine(coreDirectory, $"{coreId}.exe");
            if (File.Exists(legacyPath)) return legacyPath;

            var metadataPath = Path.Combine(coreDirectory, "current.json");
            if (File.Exists(metadataPath))
            {
                try
                {
                    using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(metadataPath));
                    var root = document.RootElement;
                    if (root.TryGetProperty("CurrentVersion", out var versionElement) && versionElement.GetString() is { Length: > 0 } version)
                    {
                        var versionedPath = Path.Combine(coreDirectory, "versions", version, $"{coreId}.exe");
                        if (File.Exists(versionedPath)) return versionedPath;
                    }
                    if (root.TryGetProperty("CurrentExecutablePath", out var executableElement) && executableElement.GetString() is { Length: > 0 } executablePath && File.Exists(executablePath))
                        return executablePath;
                }
                catch
                {
                    // A malformed package pointer is treated as an unavailable core; URI and metadata are never logged.
                }
            }

            return null;
        }
        public bool IsCoreInstalled(string coreId) => File.Exists(GetCoreExecutablePath(coreId));
    }
}
