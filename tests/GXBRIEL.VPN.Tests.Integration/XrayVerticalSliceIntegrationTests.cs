using System.Net.Sockets;
using FluentAssertions;
using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.CoreAdapters.ProcessManagement;
using GXBRIEL.VPN.Domain.Parsers;
using Xunit;

namespace GXBRIEL.VPN.Tests.Integration;

public class XrayVerticalSliceIntegrationTests
{
    [SkippableFact]
    public async Task ProbeNodeFallsBackToNextInstalledCompatibleCoreWhenFirstCoreExits()
    {
        Skip.IfNot(OperatingSystem.IsWindows());

        var cores = new[]
        {
            new GXBRIEL.VPN.Domain.Models.CoreDefinition
            {
                Id = "first-core", LaunchArgumentsTemplate = "/c exit 1",
                SupportedProtocols = [GXBRIEL.VPN.Domain.Enums.ProxyProtocol.Vless]
            },
            new GXBRIEL.VPN.Domain.Models.CoreDefinition
            {
                Id = "second-core", LaunchArgumentsTemplate = "/c exit 1",
                SupportedProtocols = [GXBRIEL.VPN.Domain.Enums.ProxyProtocol.Vless]
            }
        };
        var registry = System.Reflection.DispatchProxy.Create< GXBRIEL.VPN.Application.Contracts.ICoreRegistry, CoreFallbackRegistryProxy>();
        var registryState = (CoreFallbackRegistryProxy)(object)registry;
        registryState.Cores = cores;
        registryState.Adapters = cores.ToDictionary(core => core.Id, core => CreateFallbackAdapter(core.Id));

        var compatibility = System.Reflection.DispatchProxy.Create<GXBRIEL.VPN.Application.Contracts.IProtocolCoreCompatibilityService, CoreFallbackCompatibilityProxy>();
        ((CoreFallbackCompatibilityProxy)(object)compatibility).Cores = cores;

        var packageManager = System.Reflection.DispatchProxy.Create<GXBRIEL.VPN.Application.Contracts.ICorePackageManager, CoreFallbackPackageProxy>();
        ((CoreFallbackPackageProxy)(object)packageManager).ExecutablePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");

        var executor = new GXBRIEL.VPN.Infrastructure.Health.NodeProbeExecutor(
            registry, compatibility, packageManager,
            new GXBRIEL.VPN.Infrastructure.Health.SafePortAllocator(), null!);

        var result = await executor.ProbeNodeAsync(
            new GXBRIEL.VPN.Domain.Models.ProxyNode
            {
                Id = "fallback-node", Address = "127.0.0.1", Port = 1,
                Protocol = GXBRIEL.VPN.Domain.Enums.ProxyProtocol.Vless
            },
            new GXBRIEL.VPN.Application.Contracts.HealthTestOptions { TimeoutSeconds = 1 });

        Assert.False(result.IsSuccess);
        Assert.Equal("second-core", result.CoreId);
        Assert.Equal(GXBRIEL.VPN.Domain.Enums.ProbeFailureType.LocalInboundFailure, result.FailureType);
    }

    private static GXBRIEL.VPN.Application.Contracts.ICoreAdapter CreateFallbackAdapter(string id)
    {
        var adapter = System.Reflection.DispatchProxy.Create<GXBRIEL.VPN.Application.Contracts.ICoreAdapter, CoreFallbackAdapterProxy>();
        ((CoreFallbackAdapterProxy)(object)adapter).AdapterId = id;
        return adapter;
    }

    public class CoreFallbackRegistryProxy : System.Reflection.DispatchProxy
    {
        public IReadOnlyList<GXBRIEL.VPN.Domain.Models.CoreDefinition> Cores { get; set; } = [];
        public IReadOnlyDictionary<string, GXBRIEL.VPN.Application.Contracts.ICoreAdapter> Adapters { get; set; } = new Dictionary<string, GXBRIEL.VPN.Application.Contracts.ICoreAdapter>();
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) => method!.Name switch
        {
            "GetAdapter" => Adapters.GetValueOrDefault((string)args![0]!),
            "GetDefinition" => Cores.FirstOrDefault(core => core.Id == (string)args![0]!),
            "GetAllDefinitions" => Cores,
            _ => throw new InvalidOperationException(method.Name)
        };
    }

    public class CoreFallbackCompatibilityProxy : System.Reflection.DispatchProxy
    {
        public IReadOnlyList<GXBRIEL.VPN.Domain.Models.CoreDefinition> Cores { get; set; } = [];
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) => method!.Name switch
        {
            "GetCompatibleDefinitions" => Cores,
            _ => throw new InvalidOperationException(method.Name)
        };
    }

    public class CoreFallbackPackageProxy : System.Reflection.DispatchProxy
    {
        public string ExecutablePath { get; set; } = string.Empty;
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) => method!.Name switch
        {
            "GetCoreExecutablePath" => ExecutablePath,
            _ => throw new InvalidOperationException(method.Name)
        };
    }

    public class CoreFallbackAdapterProxy : System.Reflection.DispatchProxy
    {
        public string AdapterId { get; set; } = string.Empty;
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) => method!.Name switch
        {
            "get_CoreId" => AdapterId,
            "Supports" => true,
            "GenerateClientConfigJsonAsync" => Task.FromResult("{}"),
            "get_Definition" => new GXBRIEL.VPN.Domain.Models.CoreDefinition { Id = AdapterId },
            "get_DisplayName" => AdapterId,
            "get_Capabilities" => GXBRIEL.VPN.Domain.Enums.CoreCapabilities.None,
            _ => throw new InvalidOperationException(method.Name)
        };
    }

    [Fact]
    public async Task BatchRealPingHonorsRequestedConcurrency()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var server = new TcpListener(System.Net.IPAddress.Loopback, 0);
        server.Start();
        var targetPort = ((System.Net.IPEndPoint)server.LocalEndpoint).Port;
        var active = 0;
        var peak = 0;
        var requests = new System.Collections.Concurrent.ConcurrentBag<Task>();
        var serve = Task.Run(async () =>
        {
            try
            {
                while (!timeout.IsCancellationRequested)
                {
                    var connection = await server.AcceptTcpClientAsync(timeout.Token);
                    requests.Add(Task.Run(async () =>
                    {
                        using (connection)
                        {
                            await using var stream = connection.GetStream();
                            using var reader = new StreamReader(stream, leaveOpen: true);
                            while (!string.IsNullOrEmpty(await reader.ReadLineAsync(timeout.Token))) { }
                            var count = Interlocked.Increment(ref active);
                            int observed;
                            do { observed = Volatile.Read(ref peak); }
                            while (count > observed && Interlocked.CompareExchange(ref peak, count, observed) != observed);
                            try
                            {
                                await Task.Delay(150, timeout.Token);
                                await stream.WriteAsync("HTTP/1.1 204 No Content\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), timeout.Token);
                            }
                            finally { Interlocked.Decrement(ref active); }
                        }
                    }));
                }
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        });
        var adapter = System.Reflection.DispatchProxy.Create<GXBRIEL.VPN.Application.Contracts.ICoreAdapter, BatchAdapterProxy>();
        var allocator = new GXBRIEL.VPN.Infrastructure.Health.SafePortAllocator();
        var core = new GXBRIEL.VPN.Domain.Models.CoreDefinition { Id = "xray", LaunchArgumentsTemplate = "run -c {0}" };
        var executor = new GXBRIEL.VPN.Infrastructure.Health.NodeProbeExecutor(
            BatchDependency<GXBRIEL.VPN.Application.Contracts.ICoreRegistry>(core, adapter),
            BatchDependency<GXBRIEL.VPN.Application.Contracts.IProtocolCoreCompatibilityService>(core, adapter),
            BatchDependency<GXBRIEL.VPN.Application.Contracts.ICorePackageManager>(core, adapter), allocator, null!);
        var nodes = Enumerable.Range(0, 6).Select(i => new GXBRIEL.VPN.Domain.Models.ProxyNode { Id = "local-" + i, Address = "127.0.0.1", Port = targetPort }).ToList();
        var options = new GXBRIEL.VPN.Application.Contracts.HealthTestOptions
        {
            Concurrency = 2,
            TimeoutSeconds = 3,
            CustomTargets = [new() { Id = "local", Url = $"http://127.0.0.1:{targetPort}/204" }]
        };
        try
        {
            var results = await executor.ProbeNodesBatchAsync(nodes, options, ct: timeout.Token);
            Assert.Equal(6, results.Count);
            Assert.All(results.Values, result => Assert.True(result.IsSuccess));
            Assert.InRange(peak, 1, 2);
            Assert.InRange(((BatchAdapterProxy)(object)adapter).MaxBatchSize, 1, 4);
        }
        finally
        {
            timeout.Cancel();
            server.Stop();
            await serve;
            await Task.WhenAll(requests);
        }
    }

    public class BatchAdapterProxy : System.Reflection.DispatchProxy
    {
        public int MaxBatchSize { get; private set; }
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            if (method!.Name == "Supports") return true;
            if (method.Name == "get_CoreId") return "xray";
            if (method.Name == "get_DisplayName") return "Test Xray";
            if (method.Name == "get_Capabilities") return GXBRIEL.VPN.Domain.Enums.CoreCapabilities.None;
            if (method.Name == "get_Definition") return new GXBRIEL.VPN.Domain.Models.CoreDefinition { Id = "xray" };
            Assert.Equal("GenerateBatchClientConfigJsonAsync", method!.Name);
            var pairs = (IReadOnlyList<(GXBRIEL.VPN.Domain.Models.ProxyNode Node, int Port)>)args![0]!;
            MaxBatchSize = Math.Max(MaxBatchSize, pairs.Count);
            return Task.FromResult(System.Text.Json.JsonSerializer.Serialize(new
            {
                inbounds = pairs.Select(pair => new { listen = "127.0.0.1", port = pair.Port, protocol = "socks", settings = new { auth = "noauth" } }),
                outbounds = new[] { new { protocol = "freedom", settings = new { } } }
            }));
        }
    }

    private static T BatchDependency<T>(GXBRIEL.VPN.Domain.Models.CoreDefinition core, GXBRIEL.VPN.Application.Contracts.ICoreAdapter adapter) where T : class
    {
        var proxy = System.Reflection.DispatchProxy.Create<T, BatchDependencyProxy>();
        var state = (BatchDependencyProxy)(object)proxy;
        state.Core = core;
        state.Adapter = adapter;
        return proxy;
    }

    public class BatchDependencyProxy : System.Reflection.DispatchProxy
    {
        public GXBRIEL.VPN.Domain.Models.CoreDefinition Core { get; set; } = null!;
        public GXBRIEL.VPN.Application.Contracts.ICoreAdapter Adapter { get; set; } = null!;
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) => method!.Name switch
        {
            "GetDefinition" => Core,
            "GetAdapter" => Adapter,
            "GetCompatibleDefinitions" => new[] { Core },
            "GetCoreExecutablePath" => GetXrayBinaryPath(),
            _ => throw new InvalidOperationException(method.Name)
        };
    }

    private static string GetXrayBinaryPath()
    {
        var baseDir = AppDomain.CurrentDomain.BaseDirectory;
        // Search upward for runtime/cores/xray/versions/26.7.28/xray.exe
        var current = new DirectoryInfo(baseDir);
        while (current != null)
        {
            var candidate = Path.Combine(current.FullName, "runtime", "cores", "xray", "versions", "26.7.28", "xray.exe");
            if (File.Exists(candidate))
                return candidate;
            current = current.Parent;
        }

        // Direct fallback
        var fallback = @"G:\!VS_MY_PROJECT\!GXBRIEL_VPN\runtime\cores\xray\versions\26.7.28\xray.exe";
        if (File.Exists(fallback)) return fallback;

        throw new FileNotFoundException("xray.exe was not found in expected runtime paths.");
    }

    [Fact]
    public async Task RealPingMeasuresWarmSecondRequestAndRejectsUnexpectedHttpStatus()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var server = new TcpListener(System.Net.IPAddress.Loopback, 0);
        server.Start();
        var targetPort = ((System.Net.IPEndPoint)server.LocalEndpoint).Port;
        var requests = 0;
        var serve = Task.Run(async () =>
        {
            for (var i = 0; i < 2; i++)
            {
                using var connection = await server.AcceptTcpClientAsync(timeout.Token);
                await using var stream = connection.GetStream();
                using var reader = new StreamReader(stream, leaveOpen: true);
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(timeout.Token))) { }
                Interlocked.Increment(ref requests);
                await Task.Delay(i == 0 ? 350 : 15, timeout.Token);
                var bytes = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(bytes, timeout.Token);
            }
        });
        var socksPort = GetAvailablePort();
        var path = Path.Combine(Path.GetTempPath(), $"gxbriel_realping_{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, System.Text.Json.JsonSerializer.Serialize(new
        {
            inbounds = new[] { new { listen = "127.0.0.1", port = socksPort, protocol = "socks", settings = new { auth = "noauth" } } },
            outbounds = new[] { new { protocol = "freedom", settings = new { } } }
        }));
        try
        {
            await using var manager = new CoreProcessManager();
            Assert.True(await manager.StartAsync("xray", GetXrayBinaryPath(), $"run -c \"{path}\"", Path.GetTempPath()));
            Assert.True(await WaitForPortAsync("127.0.0.1", socksPort, TimeSpan.FromSeconds(3)));
            var method = typeof(GXBRIEL.VPN.Infrastructure.Health.NodeProbeExecutor).GetMethod("ExecuteHttpProbeAsync",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            var task = (Task<GXBRIEL.VPN.Domain.Models.NodeProbeResult>)method.Invoke(null,
                [new GXBRIEL.VPN.Domain.Models.ProxyNode { Id = "warm-ping" }, socksPort,
                    new[] { new GXBRIEL.VPN.Application.Contracts.HealthTarget { Id = "local", Url = $"http://127.0.0.1:{targetPort}/204" } },
                    3, 2, timeout.Token])!;
            var result = await task;
            await serve.WaitAsync(timeout.Token);
            Assert.Equal(2, requests);
            Assert.False(result.IsSuccess);
            Assert.NotEqual(GXBRIEL.VPN.Domain.Enums.ProbeFailureType.None, result.FailureType);
            Assert.Equal(-1, result.HttpLatencyMs);
        }
        finally
        {
            timeout.Cancel();
            server.Stop();
            try { await serve; } catch (OperationCanceledException) { }
            File.Delete(path);
        }
    }

    [Fact]
    public async Task VerticalSlice_Deterministic_ParseValidateLaunchAndCleanStop()
    {
        // 1. Arrange & Parse
        const string vlessUri = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com&fp=chrome&pbk=Z_y9o00L8lW1z6ZqL-_Yt5K8Z1jZgV-y71K1j1Z1j1Y&sid=12345678&type=tcp&flow=xtls-rprx-vision#Frankfurt-Reality";

        var parsed = VlessUriParser.TryParse(vlessUri, out var node, out var parseError);
        parsed.Should().BeTrue(because: parseError);
        node.Should().NotBeNull();

        var xrayBinary = GetXrayBinaryPath();
        File.Exists(xrayBinary).Should().BeTrue();

        var adapter = new XrayCoreAdapter();
        var tempConfigPath = Path.Combine(Path.GetTempPath(), $"gxbriel_xray_test_{Guid.NewGuid():N}.json");

        // Pick free ports for test
        var socksPort = GetAvailablePort();
        var httpPort = GetAvailablePort();

        try
        {
            // 2. Generate Config
            var configJson = await adapter.GenerateClientConfigJsonAsync(node!, socksPort, httpPort);
            await File.WriteAllTextAsync(tempConfigPath, configJson);

            // 3. Validate Config with Xray CLI (-test -c)
            var (isValid, validationOutput) = await adapter.ValidateConfigAsync(xrayBinary, tempConfigPath);
            isValid.Should().BeTrue(because: $"Xray validation failed: {validationOutput}");

            // 4. Launch Xray process via CoreProcessManager
            await using var processManager = new CoreProcessManager();
            var logs = new List<string>();
            processManager.LogReceived += log => logs.Add(log);

            var started = await processManager.StartAsync(
                coreId: "xray",
                binaryPath: xrayBinary,
                runArguments: $"run -c \"{tempConfigPath}\"",
                workingDirectory: Path.GetDirectoryName(xrayBinary) ?? string.Empty);

            started.Should().BeTrue();
            processManager.IsRunning.Should().BeTrue();
            processManager.ProcessId.Should().NotBeNull();
            var pid = processManager.ProcessId!.Value;

            // 5. Verify local SOCKS/HTTP port listening
            var portReady = await WaitForPortAsync("127.0.0.1", socksPort, TimeSpan.FromSeconds(3));
            portReady.Should().BeTrue(because: $"Xray should open SOCKS listening port {socksPort}. Logs: {string.Join("\n", logs)}");

            // 6. Graceful Stop
            await processManager.StopAsync(timeoutMs: 2000);
            processManager.IsRunning.Should().BeFalse();

            // 7. Verify process is gone
            Action checkProcess = () => System.Diagnostics.Process.GetProcessById(pid);
            checkProcess.Should().Throw<ArgumentException>(because: "Process should no longer exist after clean stop.");
        }
        finally
        {
            if (File.Exists(tempConfigPath))
            {
                try { File.Delete(tempConfigPath); } catch { }
            }
        }
    }

    [SkippableFact]
    public async Task VerticalSlice_RealNetwork_HttpsTrafficThroughVlessRealityNode()
    {
        // Check for real node provided via env or local test configuration
        var vlessUri = Environment.GetEnvironmentVariable("GXBRIEL_TEST_VLESS_URI");
        Skip.If(string.IsNullOrWhiteSpace(vlessUri), "SKIPPED — no test node / no network: Set GXBRIEL_TEST_VLESS_URI environment variable to run real-network end-to-end verification.");

        var parsed = VlessUriParser.TryParse(vlessUri, out var node, out var parseError);
        parsed.Should().BeTrue(because: $"Failed to parse test VLESS URI: {parseError}");
        node.Should().NotBeNull();

        var xrayBinary = GetXrayBinaryPath();
        File.Exists(xrayBinary).Should().BeTrue();

        var adapter = new XrayCoreAdapter();
        var tempConfigPath = Path.Combine(Path.GetTempPath(), $"gxbriel_xray_realnet_{Guid.NewGuid():N}.json");

        var socksPort = GetAvailablePort();
        var httpPort = GetAvailablePort();

        try
        {
            // 1. Generate & Validate config
            var configJson = await adapter.GenerateClientConfigJsonAsync(node!, socksPort, httpPort);
            await File.WriteAllTextAsync(tempConfigPath, configJson);

            var (isValid, validationOutput) = await adapter.ValidateConfigAsync(xrayBinary, tempConfigPath);
            isValid.Should().BeTrue(because: $"Xray validation failed: {validationOutput}");

            // 2. Launch process
            await using var processManager = new CoreProcessManager();
            var logs = new List<string>();
            processManager.LogReceived += log => logs.Add(log);

            var started = await processManager.StartAsync(
                coreId: "xray",
                binaryPath: xrayBinary,
                runArguments: $"run -c \"{tempConfigPath}\"",
                workingDirectory: Path.GetDirectoryName(xrayBinary) ?? string.Empty);

            started.Should().BeTrue();
            var pid = processManager.ProcessId!.Value;

            // 3. Wait for inbound port
            var httpReady = await WaitForPortAsync("127.0.0.1", httpPort, TimeSpan.FromSeconds(3));
            httpReady.Should().BeTrue(because: $"HTTP inbound port {httpPort} should be listening.");

            // 4. Perform real HTTPS request THROUGH the local HTTP proxy
            using var handler = new HttpClientHandler
            {
                Proxy = new System.Net.WebProxy($"http://127.0.0.1:{httpPort}"),
                UseProxy = true
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };

            var testEndpoints = new[]
            {
                "https://cp.cloudflare.com/generate_204",
                "https://www.gstatic.com/generate_204",
                "https://www.google.com/generate_204"
            };

            var requestSucceeded = false;
            System.Net.HttpStatusCode? lastStatus = null;
            string? lastError = null;

            foreach (var ep in testEndpoints)
            {
                try
                {
                    using var response = await client.GetAsync(ep);
                    lastStatus = response.StatusCode;
                    if ((int)response.StatusCode >= 200 && (int)response.StatusCode < 400)
                    {
                        requestSucceeded = true;
                        break;
                    }
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                }
            }

            requestSucceeded.Should().BeTrue(because: $"HTTPS traffic through proxy should succeed. Last status: {lastStatus}, Last error: {lastError}, Xray logs: {string.Join("\n", logs)}");

            // 5. Cleanly stop Xray
            await processManager.StopAsync(timeoutMs: 2000);
            processManager.IsRunning.Should().BeFalse();

            // 6. Verify process is gone
            Action checkProcess = () => System.Diagnostics.Process.GetProcessById(pid);
            checkProcess.Should().Throw<ArgumentException>(because: "Process should no longer exist after clean stop.");
        }
        finally
        {
            if (File.Exists(tempConfigPath))
            {
                try { File.Delete(tempConfigPath); } catch { }
            }
        }
    }

    [SkippableFact]
    public async Task TestLocalDatabaseRealNodes_ShouldProbeAndFindWorkingServers()
    {
        var dbPath = Environment.GetEnvironmentVariable("GXBRIEL_TEST_PROFILE_DB");
        Skip.If(string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath),
            "Live profile diagnostic is opt-in: set GXBRIEL_TEST_PROFILE_DB to a test profile database.");

        var bootstrap = new GXBRIEL.VPN.Infrastructure.Database.DatabaseBootstrap(dbPath);
        await bootstrap.InitializeAsync();
        var repo = new GXBRIEL.VPN.Infrastructure.Database.SqliteSubscriptionRepository(bootstrap);
        var nodes = await repo.GetAllNodesAsync();
        if (nodes.Count == 0) return;

        var registry = new GXBRIEL.VPN.CoreAdapters.Registry.CoreRegistry();
        var xray = new XrayCoreAdapter();
        registry.RegisterAdapter(xray);
        registry.RegisterAdapter(new SingBoxCoreAdapter());

        var compatService = new GXBRIEL.VPN.CoreAdapters.Compatibility.ProtocolCoreCompatibilityService(registry);
        var http = new HttpClient();
        var releaseProvider = new GXBRIEL.VPN.CoreAdapters.PackageManager.GitHubReleaseProvider(http);
        var assetResolver = new GXBRIEL.VPN.CoreAdapters.PackageManager.CoreAssetResolver();
        var coresDir = Path.Combine(AppContext.BaseDirectory, "runtime", "cores");
        if (!Directory.Exists(coresDir))
        {
            coresDir = @"G:\!VS_MY_PROJECT\!GXBRIEL_VPN\runtime\cores";
        }
        var packageManager = new GXBRIEL.VPN.CoreAdapters.PackageManager.CorePackageManager(coresDir, registry, releaseProvider, assetResolver, http, null!);
        var xrayPath = packageManager.GetCoreExecutablePath("xray");
        Console.WriteLine($"[DIAGNOSTIC] coresDir={coresDir}, exists={Directory.Exists(coresDir)}, xrayPath={xrayPath}");
        var portAllocator = new GXBRIEL.VPN.Infrastructure.Health.SafePortAllocator();
        var targetProvider = new GXBRIEL.VPN.Infrastructure.Health.HealthTargetProvider();

        var probeExecutor = new GXBRIEL.VPN.Infrastructure.Health.NodeProbeExecutor(registry, compatService, packageManager, portAllocator, targetProvider);

        var options = new GXBRIEL.VPN.Application.Contracts.HealthTestOptions
        {
            Mode = GXBRIEL.VPN.Domain.Enums.HealthTestMode.Quick,
            Concurrency = 12,
            TimeoutSeconds = 4,
            CustomTargets = [new GXBRIEL.VPN.Application.Contracts.HealthTarget { Id = "google_204", Url = "https://www.google.com/generate_204", ExpectedStatusCode = 204, TimeoutMs = 4000 }]
        };

        var workingNodes = new System.Collections.Concurrent.ConcurrentBag<string>();
        var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = 3 };

        await Parallel.ForEachAsync(nodes, parallelOptions, async (node, ct) =>
        {
            var (probe, speed) = await probeExecutor.ProbeThenMeasureAsync(
                node, options, "https://speed.cloudflare.com/__down?bytes=25000000", speedTimeoutSeconds: 12, ct);
            if (probe.IsSuccess)
            {
                var speedText = speed is { CalculatedMbps: > 0 }
                    ? $"{speed.CalculatedMbps:F2}Mbps ({speed.BytesReadExact} bytes, {speed.RawSource})"
                    : $"FAILED ({speed?.RawSource ?? "no result"})";
                var info = $"[WORKING NODE] {node.Remark}: Latency={probe.HttpLatencyMs}ms, Speed={speedText}, TotalRTT={probe.TotalLatencyMs}ms";
                workingNodes.Add(info);
                Console.WriteLine(info);
            }
            else
            {
                Console.WriteLine($"[FAILED NODE] {node.Remark}: {probe.FailureType}, {probe.ErrorMessage}");
            }
        });

        Console.WriteLine($"\n=======================================================");
        Console.WriteLine($"[FINAL SUMMARY] Tested {nodes.Count} nodes total. Found {workingNodes.Count} WORKING nodes:");
        foreach (var w in workingNodes)
        {
            Console.WriteLine(w);
        }
        Console.WriteLine($"=======================================================\n");
    }

    private static int GetAvailablePort()
    {
        using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<bool> WaitForPortAsync(string host, int port, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        while (!cts.Token.IsCancellationRequested)
        {
            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(host, port, cts.Token);
                return true;
            }
            catch
            {
                try
                {
                    await Task.Delay(100, cts.Token);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
            }
        }
        return false;
    }
}
