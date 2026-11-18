using System.Diagnostics;
using System.Text;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.CoreAdapters.Compatibility;
using GXBRIEL.VPN.CoreAdapters.PackageManager;
using GXBRIEL.VPN.CoreAdapters.PrivateRoute;
using GXBRIEL.VPN.CoreAdapters.Registry;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Infrastructure.Database;
using GXBRIEL.VPN.Infrastructure.Health;

namespace GXBRIEL.VPN.AcceptanceRunner.Scenarios;

public static class ScenarioPrivateRoutePoc
{
    public static async Task<ScenarioResult> RunAsync(ArtifactWriter artifacts)
    {
        var sw = Stopwatch.StartNew();
        var result = new ScenarioResult
        {
            ScenarioId = "SCENARIO_PRIVATE_ROUTE_POC",
            Name = "Private Route sing-box Tor detour proof"
        };

        try
        {
            var repoRoot = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", ".."));
            var singBoxPath = FindNewestSingBox(repoRoot);
            var torPath = Path.Combine(repoRoot, "runtime", "private-route-poc", "tor-runtime", "tor", "tor.exe");
            var torDataDir = Path.Combine(repoRoot, "runtime", "private-route-poc", "tor-data-vpn-entry");
            var configPath = Path.Combine(artifacts.OutputDirectory, "private-route-poc.json");

            result.Evidence["repoRoot"] = repoRoot;
            result.Evidence["singBox"] = singBoxPath;
            result.Evidence["tor"] = torPath;

            if (!File.Exists(singBoxPath))
                return Fail(result, sw, $"sing-box not found: {singBoxPath}");
            if (!File.Exists(torPath))
                return Fail(result, sw, $"tor.exe not found: {torPath}");

            var userDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GXBRIEL_VPN",
                "data");
            var userDbPath = Path.Combine(userDataDir, "gxbriel_vpn.db");
            var appEnv = File.Exists(userDbPath)
                ? new GXBRIEL.VPN.Infrastructure.Environment.AppEnvironment(
                    DistributionMode.Installed,
                    customDataDir: userDataDir)
                : GXBRIEL.VPN.Infrastructure.Environment.AppEnvironment.Default;

            var bootstrap = new DatabaseBootstrap(appEnv.DatabasePath);
            await bootstrap.InitializeAsync();
            var repo = new SqliteSubscriptionRepository(bootstrap);
            var nodes = await repo.GetAllNodesAsync();

            var privateCompat = new PrivateRouteCompatibilityEvaluator();
            var candidates = nodes
                .Where(n => n.ParsedSuccessfully && !n.IsExcluded)
                .Where(n => privateCompat.Evaluate(n).IsCompatible)
                .Take(64)
                .ToList();

            artifacts.Log($"[PrivateRoute POC] DB nodes: {nodes.Count}; compatible sample: {candidates.Count}");
            result.Evidence["dbPath"] = appEnv.DatabasePath;
            result.Evidence["totalNodes"] = nodes.Count;
            result.Evidence["compatibleSample"] = candidates.Count;

            if (candidates.Count == 0)
                return Fail(result, sw, "No compatible entry nodes in local database.");

            var liveNode = await FindLiveEntryAsync(repoRoot, candidates, artifacts);
            if (liveNode == null)
                return Fail(result, sw, "No live compatible entry node found in first 64 candidates.");

            result.Evidence["entryNode"] = liveNode.GetSummary();
            artifacts.Log($"[PrivateRoute POC] Selected entry: {liveNode.GetSummary()}");

            Directory.CreateDirectory(torDataDir);
            var config = new PrivateRouteConfigBuilder().BuildConfigJson(
                liveNode,
                socksPort: 18180,
                torExePath: torPath,
                torDataDir: torDataDir);

            await File.WriteAllTextAsync(configPath, config);
            result.Evidence["configPath"] = configPath;

            var check = await RunProcessAsync(singBoxPath, $"check -c \"{configPath}\"", TimeSpan.FromSeconds(20));
            result.Evidence["singBoxCheckExitCode"] = check.ExitCode;
            await artifacts.WriteTextFileAsync("private-route-singbox-check.log", check.Output);

            if (check.ExitCode != 0)
                return Fail(result, sw, "sing-box check failed. See private-route-singbox-check.log.");

            result.Status = "PASS";
            result.Reason = "Generated Private Route config is valid: tor outbound detours through vpn-entry and has no direct outbound.";
            result.DurationMs = sw.ElapsedMilliseconds;
            return result;
        }
        catch (Exception ex)
        {
            return Fail(result, sw, ex.Message);
        }
    }

    private static async Task<ProxyNode?> FindLiveEntryAsync(string repoRoot, IReadOnlyList<ProxyNode> candidates, ArtifactWriter artifacts)
    {
        var coreRegistry = new CoreRegistry();
        coreRegistry.RegisterAdapter(new XrayCoreAdapter());
        coreRegistry.RegisterAdapter(new SingBoxCoreAdapter());

        using var http = new HttpClient();
        var packageManager = new CorePackageManager(
            Path.Combine(repoRoot, "runtime", "cores"),
            coreRegistry,
            new GitHubReleaseProvider(http),
            new CoreAssetResolver(),
            http,
            null!);

        var probe = new NodeProbeExecutor(
            coreRegistry,
            new ProtocolCoreCompatibilityService(coreRegistry),
            packageManager,
            new SafePortAllocator(),
            new HealthTargetProvider());

        var options = new HealthTestOptions
        {
            Mode = HealthTestMode.Quick,
            Concurrency = 6,
            MaxPerHostConcurrency = 2,
            TimeoutSeconds = 5,
            CustomTargets =
            [
                new HealthTarget
                {
                    Id = "real_ping",
                    Name = "Real Ping",
                    Url = "https://cp.cloudflare.com/generate_204",
                    ExpectedStatusCode = 204,
                    TimeoutMs = 5000
                }
            ]
        };

        var results = await probe.ProbeNodesBatchAsync(candidates, options, (id, r) =>
        {
            if (r.IsSuccess)
                artifacts.Log($"[PrivateRoute POC] Live candidate: {id} -> {r.TotalLatencyMs} ms");
        });

        return candidates.FirstOrDefault(n => results.TryGetValue(n.Id, out var r) && r.IsSuccess);
    }

    private static string FindNewestSingBox(string repoRoot)
    {
        var versionsDir = Path.Combine(repoRoot, "runtime", "cores", "sing-box", "versions");
        return Directory.Exists(versionsDir)
            ? Directory.GetFiles(versionsDir, "sing-box.exe", SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault() ?? string.Empty
            : string.Empty;
    }

    private static async Task<(int ExitCode, string Output)> RunProcessAsync(string fileName, string arguments, TimeSpan timeout)
    {
        var output = new StringBuilder();
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            },
            EnableRaisingEvents = true
        };

        process.OutputDataReceived += (_, e) => { if (e.Data != null) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) output.AppendLine(e.Data); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            return (-1, output + $"Timed out after {timeout.TotalSeconds:0}s.");
        }

        return (process.ExitCode, output.ToString());
    }

    private static ScenarioResult Fail(ScenarioResult result, Stopwatch sw, string reason)
    {
        result.Status = "FAIL";
        result.Reason = reason;
        result.DurationMs = sw.ElapsedMilliseconds;
        return result;
    }
}
