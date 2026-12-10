using System.Diagnostics;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Health;
using GXBRIEL.VPN.Application.Scoring;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Infrastructure.Database;
using GXBRIEL.VPN.Infrastructure.Health;
using GXBRIEL.VPN.Infrastructure.Subscriptions;
using Microsoft.Data.Sqlite;
using Xunit;

namespace GXBRIEL.VPN.Tests.Integration;

public sealed class NodeHealthEngineIntegrationTests : IAsyncDisposable
{
    private readonly string _tempDbFile;
    private readonly DatabaseBootstrap _bootstrap;
    private readonly SqliteHealthRepository _healthRepo;
    private readonly HealthAggregator _aggregator;
    private readonly NodeScoringEngine _scoringEngine;

    public NodeHealthEngineIntegrationTests()
    {
        _tempDbFile = Path.Combine(Path.GetTempPath(), $"gxbriel_health_test_{Guid.NewGuid():N}.db");
        _bootstrap = new DatabaseBootstrap(_tempDbFile);
        _bootstrap.InitializeAsync().GetAwaiter().GetResult();
        _healthRepo = new SqliteHealthRepository(_bootstrap);
        _aggregator = new HealthAggregator();
        _scoringEngine = new NodeScoringEngine();
    }

    public async ValueTask DisposeAsync()
    {
        await _bootstrap.DisposeAsync();
        try
        {
            if (File.Exists(_tempDbFile))
                File.Delete(_tempDbFile);
        }
        catch
        {
            // Best effort
        }
    }

    [Fact]
    public async Task NodeHealthRoundTrip_PreservesFailureTypeAndSpeed()
    {
        await InsertProxyNodeAsync("node-health-roundtrip");

        var health = new NodeHealth
        {
            NodeId = "node-health-roundtrip",
            Status = NodeHealthStatus.Dead,
            LastFailureType = ProbeFailureType.HttpTimeout,
            LastFailureReason = "HTTP probe through proxy timed out",
            LastRttMs = 118,
            MedianRttMs = 118,
            P95RttMs = 140,
            JitterMs = 6,
            Score = 52,
            Confidence = 70,
            SampleCount = 3,
            LastTestedAt = DateTime.UtcNow,
            SpeedMbps = 12.34
        };

        await _healthRepo.SaveNodeHealthAsync(health);

        var loaded = await _healthRepo.GetNodeHealthAsync(health.NodeId);

        Assert.NotNull(loaded);
        Assert.Equal(ProbeFailureType.HttpTimeout, loaded!.LastFailureType);
        Assert.Equal(12.34, loaded.SpeedMbps, 2);
        Assert.Equal(118, loaded.LastRttMs);
    }

    [Fact]
    public async Task SaveNodeHealth_ZeroSpeedUpdate_DoesNotErasePreviousMeasuredSpeed()
    {
        await InsertProxyNodeAsync("node-speed-preserve");

        await _healthRepo.SaveNodeHealthAsync(new NodeHealth
        {
            NodeId = "node-speed-preserve",
            Status = NodeHealthStatus.Healthy,
            LastRttMs = 80,
            MedianRttMs = 80,
            SpeedMbps = 22.5
        });

        await _healthRepo.SaveNodeHealthAsync(new NodeHealth
        {
            NodeId = "node-speed-preserve",
            Status = NodeHealthStatus.Healthy,
            LastRttMs = 82,
            MedianRttMs = 82,
            SpeedMbps = 0
        });

        var loaded = await _healthRepo.GetNodeHealthAsync("node-speed-preserve");

        Assert.NotNull(loaded);
        Assert.Equal(22.5, loaded!.SpeedMbps, 2);
        Assert.Equal(82, loaded.LastRttMs);
    }

    private async Task InsertProxyNodeAsync(string id)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ProxyNode (
                Id, Protocol, Address, Port, Security, Transport, Remark,
                FingerprintHash, CreatedAt, UpdatedAt
            ) VALUES (
                $Id, 'Vless', '127.0.0.1', 443, 'Tls', 'Tcp', $Remark,
                $FingerprintHash, $Now, $Now
            );
            """;
        cmd.Parameters.AddWithValue("$Id", id);
        cmd.Parameters.AddWithValue("$Remark", id);
        cmd.Parameters.AddWithValue("$FingerprintHash", id);
        cmd.Parameters.AddWithValue("$Now", DateTime.UtcNow.ToString("o"));
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task RunTestAsync_BaselineOffline_StillTestsProxyNodesSuccessfully()
    {
        var offlineChecker = new FakeBaselineChecker(isAvailable: false);
        var fakeProbe = new FakeProbeExecutor(delayMs: 10);
        var engine = new NodeHealthEngine(offlineChecker, fakeProbe, _aggregator, _scoringEngine, _healthRepo);

        var nodes = new List<ProxyNode>
        {
            new() { Id = "node_1", Remark = "Server 1", Address = "1.1.1.1", Port = 443 },
            new() { Id = "node_2", Remark = "Server 2", Address = "2.2.2.2", Port = 443 }
        };

        await InsertNodesAsync(nodes);

        var session = await engine.RunTestAsync(nodes, new HealthTestOptions());

        Assert.Equal(2, session.TotalNodes);
        Assert.Equal(2, session.CompletedNodes);
        Assert.Equal(2, session.HealthyNodes);
        Assert.Equal(0, session.FailedNodes);
    }

    [Fact]
    public async Task RunTestAsync_MassExecution_SavesSamplesAndComputesAggregatesAndScores()
    {
        var onlineChecker = new FakeBaselineChecker(isAvailable: true);
        var fakeProbe = new FakeProbeExecutor(delayMs: 10, failMultiplesOfThree: true);
        var engine = new NodeHealthEngine(onlineChecker, fakeProbe, _aggregator, _scoringEngine, _healthRepo);

        var nodes = Enumerable.Range(1, 9).Select(i => new ProxyNode
        {
            Id = $"node_{i}",
            Remark = $"Server {i}",
            Address = $"10.0.0.{i % 3}", // Tests per-host grouping
            Port = 443,
            Protocol = ProxyProtocol.Vless
        }).ToList();

        await InsertNodesAsync(nodes);

        var progressEvents = new List<HealthProgress>();
        engine.ProgressChanged += p => progressEvents.Add(p);

        var session = await engine.RunTestAsync(nodes, new HealthTestOptions
        {
            Concurrency = 4,
            MaxPerHostConcurrency = 2
        });

        Assert.Equal(9, session.TotalNodes);
        Assert.Equal(9, session.CompletedNodes);
        Assert.Equal(6, session.HealthyNodes); // 6 passed
        Assert.Equal(3, session.FailedNodes);  // 3 failed

        // Check SQLite persistence
        var allHealth = await _healthRepo.GetAllNodeHealthAsync();
        Assert.Equal(9, allHealth.Count);

        // Check that healthy nodes received high score
        var healthy = allHealth["node_1"];
        Assert.Equal(NodeHealthStatus.Healthy, healthy.Status);
        Assert.True(healthy.Score > 70, $"Score should be > 70, got {healthy.Score}");

        // Check that failed nodes have failure details
        var failed = allHealth["node_3"];
        Assert.True(failed.Status is NodeHealthStatus.Unhealthy or NodeHealthStatus.Dead);
        Assert.Equal(0, failed.Score);
        Assert.False(string.IsNullOrWhiteSpace(failed.LastFailureReason));
    }

    [Fact]
    public async Task RunTestAsync_Cancellation_HaltsExecutionCleanly()
    {
        var onlineChecker = new FakeBaselineChecker(isAvailable: true);
        var fakeProbe = new FakeProbeExecutor(delayMs: 200);
        var engine = new NodeHealthEngine(onlineChecker, fakeProbe, _aggregator, _scoringEngine, _healthRepo);

        var nodes = Enumerable.Range(1, 20).Select(i => new ProxyNode
        {
            Id = $"node_{i}",
            Remark = $"Server {i}",
            Address = $"10.0.0.{i}",
            Port = 443
        }).ToList();

        await InsertNodesAsync(nodes);

        using var cts = new CancellationTokenSource();
        cts.CancelAfter(150); // Cancel while running

        var session = await engine.RunTestAsync(nodes, new HealthTestOptions { Concurrency = 2 }, cts.Token);

        Assert.True(session.IsCancelled);
        Assert.True(session.SkippedNodes > 0 || session.CompletedNodes < 20);
        Assert.False(engine.IsTesting);
    }

    [Fact]
    public async Task TestRealVlessNodeThroughXray()
    {
        var registry = new CoreAdapters.Registry.CoreRegistry();
        var xrayAdapter = new CoreAdapters.Adapters.XrayCoreAdapter();
        registry.RegisterAdapter(xrayAdapter);
        var singboxAdapter = new CoreAdapters.Adapters.SingBoxCoreAdapter();
        registry.RegisterAdapter(singboxAdapter);

        var compat = new CoreAdapters.Compatibility.ProtocolCoreCompatibilityService(registry);
        var http = new HttpClient();
        var coresDir = Path.Combine(AppContext.BaseDirectory, "runtime", "cores");
        var pm = new CoreAdapters.PackageManager.CorePackageManager(
            coresDir,
            registry,
            new CoreAdapters.PackageManager.GitHubReleaseProvider(http),
            new CoreAdapters.PackageManager.CoreAssetResolver(),
            http,
            null!);
        await pm.InitializeAsync();

        var xrayExe = pm.GetCoreExecutablePath("xray");
        if (xrayExe == null || !File.Exists(xrayExe)) return;

        var tempDir = Path.Combine(Path.GetTempPath(), $"xray_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        Process? proc = null;

        try
        {
            var node = new ProxyNode
            {
                Id = "test_node_live",
                Remark = "Live Test Node",
                Address = "127.0.0.1",
                Port = 443,
                Protocol = ProxyProtocol.Vless,
                UserId = "04e22546-96b6-4d43-8301-c098d822789b",
                Security = SecurityType.Tls,
                Transport = TransportType.Tcp,
                Sni = "cloudflare.com"
            };

            var configJson = await xrayAdapter.GenerateClientConfigJsonAsync(node, 10870, 10871);
            var cfgPath = Path.Combine(tempDir, "config.json");
            await File.WriteAllTextAsync(cfgPath, configJson);

            var psi = new ProcessStartInfo
            {
                FileName = xrayExe,
                Arguments = $"run -c \"{cfgPath}\"",
                WorkingDirectory = tempDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            proc = Process.Start(psi)!;
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();

            var listening = false;
            var startupDeadline = System.Diagnostics.Stopwatch.StartNew();
            while (startupDeadline.Elapsed < TimeSpan.FromSeconds(5) && !proc.HasExited)
            {
                using var tcp = new System.Net.Sockets.TcpClient();
                try
                {
                    await tcp.ConnectAsync("127.0.0.1", 10871);
                    listening = tcp.Connected;
                    if (listening) break;
                }
                catch (System.Net.Sockets.SocketException)
                {
                    await Task.Delay(50);
                }
            }

            if (!listening)
            {
                if (!proc.HasExited)
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    try { await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
                }
                var output = string.Join(Environment.NewLine, await Task.WhenAll(stdoutTask, stderrTask));
                Assert.Fail($"Xray failed to start its local inbound: {output}");
            }
        }
        finally
        {
            if (proc is { HasExited: false })
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                try { await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
            }
            proc?.Dispose();
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch {}
            }
        }
    }

    private async Task InsertNodesAsync(IEnumerable<ProxyNode> nodes)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync();
        const string sql = """
            INSERT INTO ProxyNode (
                Id, Protocol, Address, Port, Remark, FingerprintHash, CreatedAt, UpdatedAt
            ) VALUES (
                $Id, $Protocol, $Address, $Port, $Remark, $FingerprintHash, $CreatedAt, $UpdatedAt
            );
            """;

        foreach (var n in nodes)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$Id", n.Id);
            cmd.Parameters.AddWithValue("$Protocol", n.Protocol.ToString());
            cmd.Parameters.AddWithValue("$Address", n.Address);
            cmd.Parameters.AddWithValue("$Port", n.Port);
            cmd.Parameters.AddWithValue("$Remark", n.Remark);
            cmd.Parameters.AddWithValue("$FingerprintHash", Guid.NewGuid().ToString("N"));
            cmd.Parameters.AddWithValue("$CreatedAt", DateTime.UtcNow.ToString("o"));
            cmd.Parameters.AddWithValue("$UpdatedAt", DateTime.UtcNow.ToString("o"));
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private sealed class FakeBaselineChecker(bool isAvailable) : IBaselineNetworkChecker
    {
        public Task<bool> IsNetworkAvailableAsync(CancellationToken ct = default) => Task.FromResult(isAvailable);
        public Task<(bool IsOk, int LatencyMs, string? Error)> ProbeBaselineAsync(CancellationToken ct = default) =>
            Task.FromResult((isAvailable, isAvailable ? 25 : -1, isAvailable ? null : "Simulated offline network"));
    }

    private sealed class FakeProbeExecutor(int delayMs, bool failMultiplesOfThree = false) : INodeProbeExecutor
    {
        public async Task<NodeProbeResult> ProbeNodeAsync(ProxyNode node, HealthTestOptions options, CancellationToken ct = default)
        {
            await Task.Delay(delayMs, ct);

            if (failMultiplesOfThree && (node.Id.EndsWith("3") || node.Id.EndsWith("6") || node.Id.EndsWith("9")))
            {
                return new NodeProbeResult
                {
                    NodeId = node.Id,
                    IsSuccess = false,
                    ResultStatus = NodeHealthStatus.Dead,
                    LevelReached = ProbeLevel.HttpThroughProxy,
                    FailureType = ProbeFailureType.HttpTimeout,
                    ErrorMessage = "Simulated connection timeout"
                };
            }

            return new NodeProbeResult
            {
                NodeId = node.Id,
                IsSuccess = true,
                ResultStatus = NodeHealthStatus.Healthy,
                LevelReached = ProbeLevel.StabilitySamples,
                EndpointLatencyMs = 30,
                ProxyHandshakeLatencyMs = 45,
                HttpLatencyMs = 75,
                TotalLatencyMs = 105
            };
        }

        public Task<double> MeasureSpeedAsync(ProxyNode node, string speedTestUrl, int timeoutSeconds = 6, CancellationToken ct = default)
        {
            return Task.FromResult(45.5);
        }

        public Task<SpeedMeasurementDetails> MeasureSpeedDetailedAsync(ProxyNode node, string speedTestUrl, int timeoutSeconds = 6, CancellationToken ct = default)
        {
            return Task.FromResult(new SpeedMeasurementDetails(5_000_000L, 800L, 0.8, 40_000_000.0, 45.5, DateTime.UtcNow, "Fake"));
        }

        public async Task<(NodeProbeResult Probe, SpeedMeasurementDetails? Speed)> ProbeThenMeasureAsync(
            ProxyNode node, HealthTestOptions options, string speedTestUrl, int speedTimeoutSeconds = 12, CancellationToken ct = default)
        {
            var probe = await ProbeNodeAsync(node, options, ct);
            var speed = probe.IsSuccess ? await MeasureSpeedDetailedAsync(node, speedTestUrl, speedTimeoutSeconds, ct) : null;
            return (probe, speed);
        }

        public async Task<IReadOnlyDictionary<string, NodeProbeResult>> ProbeNodesBatchAsync(
            IReadOnlyList<ProxyNode> nodes, HealthTestOptions options, Action<string, NodeProbeResult>? onNodeUpdated = null, CancellationToken ct = default)
        {
            var dict = new Dictionary<string, NodeProbeResult>();
            foreach (var node in nodes)
            {
                var res = await ProbeNodeAsync(node, options, ct);
                dict[node.Id] = res;
                onNodeUpdated?.Invoke(node.Id, res);
            }
            return dict;
        }
    }
}
