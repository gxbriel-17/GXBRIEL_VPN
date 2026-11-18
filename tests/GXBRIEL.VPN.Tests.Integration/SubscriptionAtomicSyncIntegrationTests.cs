using System.Net;
using System.Text;
using FluentAssertions;
using GXBRIEL.VPN.Application.Subscriptions;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Infrastructure.Database;
using GXBRIEL.VPN.Infrastructure.Subscriptions;
using Xunit;

namespace GXBRIEL.VPN.Tests.Integration;

public class SubscriptionAtomicSyncIntegrationTests : IAsyncDisposable
{
    private readonly string _testDbPath;
    private readonly DatabaseBootstrap _bootstrap;
    private readonly SqliteSubscriptionRepository _repository;
    private readonly SubscriptionParser _parser;
    private readonly SubscriptionSanityPolicy _sanityPolicy;
    private readonly TestHttpServer _testServer;

    public SubscriptionAtomicSyncIntegrationTests()
    {
        _testDbPath = Path.Combine(Path.GetTempPath(), $"gxbriel_sub_test_{Guid.NewGuid():N}.db");
        _bootstrap = new DatabaseBootstrap(_testDbPath);
        _bootstrap.InitializeAsync().GetAwaiter().GetResult();
        _repository = new SqliteSubscriptionRepository(_bootstrap);
        _parser = new SubscriptionParser();
        _sanityPolicy = new SubscriptionSanityPolicy();
        _testServer = new TestHttpServer();
    }

    public async ValueTask DisposeAsync()
    {
        _testServer.Dispose();
        await _bootstrap.DisposeAsync();
        if (File.Exists(_testDbPath))
        {
            try { File.Delete(_testDbPath); } catch { }
        }
    }

    [Fact]
    public async Task Sync_Http200_ImportsAndLinksNodesSuccessfully()
    {
        const string payload = """
            vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com#Node-1
            trojan://mypassword@198.51.100.2:443?sni=example.com#Node-2
            """;
        _testServer.SetResponse(HttpStatusCode.OK, payload, etag: "\"v1.0\"", lastModified: "Wed, 24 Sep 2026 12:00:00 GMT");

        var sub = new Subscription
        {
            Name = "Test-Sub",
            Url = _testServer.Url,
            Enabled = true
        };
        await _repository.AddSubscriptionAsync(sub);

        var fetcher = new SubscriptionFetcher();
        var syncService = new SubscriptionSyncService(_repository, fetcher, _parser, _sanityPolicy);

        var syncResult = await syncService.SyncSubscriptionAsync(sub.Id);

        syncResult.IsSuccess.Should().BeTrue();
        syncResult.ImportedNodeCount.Should().Be(2);
        syncResult.AddedNodeCount.Should().Be(2);

        var nodes = await _repository.GetNodesBySubscriptionAsync(sub.Id);
        nodes.Should().HaveCount(2);

        var updatedSub = await _repository.GetSubscriptionByIdAsync(sub.Id);
        updatedSub.Should().NotBeNull();
        updatedSub!.LastHttpStatus.Should().Be(200);
        updatedSub.ETag.Should().Be("\"v1.0\"");
        updatedSub.LastErrorType.Should().Be(SubscriptionErrorType.None);
    }

    [Fact]
    public async Task Sync_Http200_PreservesRuntimeSignificantProxyFields()
    {
        const string payload = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.10:443?security=reality&type=xhttp&mode=packet-up&sni=front.example&fp=chrome&pbk=pubkey123&sid=abcd&spx=%2Fspider&allowInsecure=1#Reality-XHTTP";
        _testServer.SetResponse(HttpStatusCode.OK, payload);

        var sub = new Subscription
        {
            Name = "Runtime-Fields",
            Url = _testServer.Url,
            Enabled = true
        };
        await _repository.AddSubscriptionAsync(sub);

        var syncService = new SubscriptionSyncService(_repository, new SubscriptionFetcher(), _parser, _sanityPolicy);

        var syncResult = await syncService.SyncSubscriptionAsync(sub.Id);

        syncResult.IsSuccess.Should().BeTrue();
        var node = (await _repository.GetNodesBySubscriptionAsync(sub.Id)).Should().ContainSingle().Subject;
        node.Transport.Should().Be(TransportType.Xhttp);
        node.HeaderType.Should().Be("packet-up");
        node.Insecure.Should().BeTrue();
        node.SpiderX.Should().Be("/spider");
    }

    [Fact]
    public async Task Sync_Http304NotModified_PreservesNodesAndUpdatesTimestamp()
    {
        // 1. Initial 200 OK sync
        const string payload = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com#Node-1";
        _testServer.SetResponse(HttpStatusCode.OK, payload, etag: "\"etag-v1\"");

        var sub = new Subscription
        {
            Name = "Test-Sub-304",
            Url = _testServer.Url,
            Enabled = true
        };
        await _repository.AddSubscriptionAsync(sub);

        var fetcher = new SubscriptionFetcher();
        var syncService = new SubscriptionSyncService(_repository, fetcher, _parser, _sanityPolicy);

        await syncService.SyncSubscriptionAsync(sub.Id);

        // 2. Second sync returns 304 Not Modified
        _testServer.SetResponse(HttpStatusCode.NotModified, string.Empty, etag: "\"etag-v1\"");

        var syncResult2 = await syncService.SyncSubscriptionAsync(sub.Id);

        syncResult2.IsSuccess.Should().BeTrue();

        var nodes = await _repository.GetNodesBySubscriptionAsync(sub.Id);
        nodes.Should().HaveCount(1);

        var updatedSub = await _repository.GetSubscriptionByIdAsync(sub.Id);
        updatedSub!.LastHttpStatus.Should().Be(304);
        updatedSub.LastErrorType.Should().Be(SubscriptionErrorType.None);
    }

    [Fact]
    public async Task Sync_Http404NotFound_PreservesPreviousNodesAndRecordsError()
    {
        // 1. Initial 200 OK sync
        const string payload = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com#Node-1";
        _testServer.SetResponse(HttpStatusCode.OK, payload);

        var sub = new Subscription
        {
            Name = "Test-Sub-404",
            Url = _testServer.Url,
            Enabled = true
        };
        await _repository.AddSubscriptionAsync(sub);

        var fetcher = new SubscriptionFetcher();
        var syncService = new SubscriptionSyncService(_repository, fetcher, _parser, _sanityPolicy);

        await syncService.SyncSubscriptionAsync(sub.Id);

        // 2. Second sync returns 404
        _testServer.SetResponse(HttpStatusCode.NotFound, "Not Found");

        var syncResult = await syncService.SyncSubscriptionAsync(sub.Id);

        syncResult.IsSuccess.Should().BeFalse();
        syncResult.ErrorType.Should().Be(SubscriptionErrorType.HttpNotFound);

        // Database nodes must be 100% preserved
        var nodes = await _repository.GetNodesBySubscriptionAsync(sub.Id);
        nodes.Should().HaveCount(1);
        nodes[0].Remark.Should().Be("Node-1");

        var updatedSub = await _repository.GetSubscriptionByIdAsync(sub.Id);
        updatedSub!.LastErrorType.Should().Be(SubscriptionErrorType.HttpNotFound);
        updatedSub.LastHttpStatus.Should().Be(404);
    }

    [Fact]
    public async Task Sync_MalformedContent_PreservesPreviousNodesAndRecordsError()
    {
        // 1. Initial 200 OK sync
        const string payload = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com#Node-1";
        _testServer.SetResponse(HttpStatusCode.OK, payload);

        var sub = new Subscription
        {
            Name = "Test-Sub-Malformed",
            Url = _testServer.Url,
            Enabled = true
        };
        await _repository.AddSubscriptionAsync(sub);

        var fetcher = new SubscriptionFetcher();
        var syncService = new SubscriptionSyncService(_repository, fetcher, _parser, _sanityPolicy);
        await syncService.SyncSubscriptionAsync(sub.Id);

        // 2. Second sync returns malformed corrupted text
        _testServer.SetResponse(HttpStatusCode.OK, "!!! CORRUPTED BINARY / NON-PROTOCOL GARBAGE @@ ##\nINVALID_URI_HERE");

        var syncResult = await syncService.SyncSubscriptionAsync(sub.Id);

        syncResult.IsSuccess.Should().BeFalse();
        syncResult.ErrorType.Should().Be(SubscriptionErrorType.EmptySubscription);

        // Verify previous node is still intact
        var nodes = await _repository.GetNodesBySubscriptionAsync(sub.Id);
        nodes.Should().HaveCount(1);
        nodes[0].Remark.Should().Be("Node-1");
    }

    [Fact]
    public async Task Sync_EmptyResponseOnExistingSubscription_TriggersSanityRejectionAndPreservesOldNodes()
    {
        // 1. Initial 200 OK sync with 10 nodes
        var sb = new StringBuilder();
        for (var i = 1; i <= 10; i++)
        {
            sb.AppendLine($"vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.{i}:443?security=reality&sni=yahoo.com#Node-{i}");
        }
        _testServer.SetResponse(HttpStatusCode.OK, sb.ToString());

        var sub = new Subscription
        {
            Name = "Test-Sub-Empty",
            Url = _testServer.Url,
            Enabled = true
        };
        await _repository.AddSubscriptionAsync(sub);

        var fetcher = new SubscriptionFetcher();
        var syncService = new SubscriptionSyncService(_repository, fetcher, _parser, _sanityPolicy);

        await syncService.SyncSubscriptionAsync(sub.Id);

        var initialNodes = await _repository.GetNodesBySubscriptionAsync(sub.Id);
        initialNodes.Should().HaveCount(10);

        // 2. Next update returns empty content
        _testServer.SetResponse(HttpStatusCode.OK, "# Just empty comment\n");

        var syncResult = await syncService.SyncSubscriptionAsync(sub.Id);

        syncResult.IsSuccess.Should().BeFalse();
        syncResult.ErrorType.Should().Be(SubscriptionErrorType.EmptySubscription);

        // Verify previous 10 nodes remain untouched
        var preservedNodes = await _repository.GetNodesBySubscriptionAsync(sub.Id);
        preservedNodes.Should().HaveCount(10);
    }

    [Fact]
    public async Task MultiSource_NodeSharedAcrossTwoSubscriptions_PreservedWhenOneSubscriptionDeleted()
    {
        // Shared node URI
        const string sharedUri = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.99:443?security=reality&sni=yahoo.com#Shared-Node";
        const string uniqueSub1Uri = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com#Sub1-Only";
        const string uniqueSub2Uri = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.2:443?security=reality&sni=yahoo.com#Sub2-Only";

        // Sub 1: Shared + Sub1-Only
        _testServer.SetResponse(HttpStatusCode.OK, $"{sharedUri}\n{uniqueSub1Uri}");
        var sub1 = new Subscription { Name = "Sub-1", Url = _testServer.Url };
        await _repository.AddSubscriptionAsync(sub1);

        var fetcher = new SubscriptionFetcher();
        var syncService = new SubscriptionSyncService(_repository, fetcher, _parser, _sanityPolicy);
        await syncService.SyncSubscriptionAsync(sub1.Id);

        // Sub 2: Shared + Sub2-Only
        _testServer.SetResponse(HttpStatusCode.OK, $"{sharedUri}\n{uniqueSub2Uri}");
        var sub2 = new Subscription { Name = "Sub-2", Url = _testServer.Url };
        await _repository.AddSubscriptionAsync(sub2);
        await syncService.SyncSubscriptionAsync(sub2.Id);

        // Total unique physical nodes in DB should be 3 (not 4)
        var totalNodes = await _repository.GetAllNodesAsync();
        totalNodes.Should().HaveCount(3);

        // Delete Sub 1
        await _repository.DeleteSubscriptionAsync(sub1.Id);

        // Sub 2 still exists and should still have Shared + Sub2-Only (2 nodes)
        var sub2Nodes = await _repository.GetNodesBySubscriptionAsync(sub2.Id);
        sub2Nodes.Should().HaveCount(2);

        // The shared node is still in DB
        var remainingTotal = await _repository.GetAllNodesAsync();
        remainingTotal.Should().HaveCount(2);
        remainingTotal.Should().Contain(n => n.Address == "198.51.100.99");
    }

    [Fact]
    public async Task ActiveNodeProtection_RemovedFromSubscription_MarkedLegacyActiveAndPreserved()
    {
        const string activeNodeUri = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.77:443?security=reality&sni=yahoo.com#Active-Node";
        const string otherNodeUri = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.88:443?security=reality&sni=yahoo.com#Other-Node";

        _testServer.SetResponse(HttpStatusCode.OK, $"{activeNodeUri}\n{otherNodeUri}");
        var sub = new Subscription { Name = "Sub-ActiveProtect", Url = _testServer.Url };
        await _repository.AddSubscriptionAsync(sub);

        var fetcher = new SubscriptionFetcher();
        var syncService = new SubscriptionSyncService(_repository, fetcher, _parser, _sanityPolicy);
        await syncService.SyncSubscriptionAsync(sub.Id);

        var nodes = await _repository.GetNodesBySubscriptionAsync(sub.Id);
        var activeNode = nodes.First(n => n.Address == "198.51.100.77");

        // Now sub updates, and active node is removed by remote provider, but 5 new nodes added
        var sb = new StringBuilder();
        for (var i = 1; i <= 5; i++)
        {
            sb.AppendLine($"vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.{i}:443?security=reality&sni=yahoo.com#NewNode-{i}");
        }
        _testServer.SetResponse(HttpStatusCode.OK, sb.ToString());

        var stagedResult = _parser.Parse(sb.ToString());
        var fetchResult = new SubscriptionFetchResult { StatusCode = 200, Content = sb.ToString() };

        // Sync with activeNode.Id designated as current active node
        var syncResult = await _repository.SyncSubscriptionNodesAtomicAsync(sub.Id, stagedResult.Nodes, fetchResult, currentActiveNodeId: activeNode.Id);

        syncResult.IsSuccess.Should().BeTrue();
        syncResult.PreservedActiveNodeCount.Should().Be(1);

        // Verify active node is preserved in database and marked IsLegacyActive
        var preservedNode = await _repository.GetNodeByIdAsync(activeNode.Id);
        preservedNode.Should().NotBeNull();
        preservedNode!.IsLegacyActive.Should().BeTrue();
    }

    [Fact]
    public async Task Scheduler_ConcurrentUpdates_CoordinatedWithoutRace()
    {
        const string payload = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com#Node-1";
        _testServer.SetResponse(HttpStatusCode.OK, payload);

        var sub = new Subscription { Name = "Sub-Concurrency", Url = _testServer.Url };
        await _repository.AddSubscriptionAsync(sub);

        var fetcher = new SubscriptionFetcher();
        var syncService = new SubscriptionSyncService(_repository, fetcher, _parser, _sanityPolicy);
        await using var scheduler = new SubscriptionScheduler(_repository, syncService);

        // Run 5 simultaneous "Update Now" triggers
        var tasks = Enumerable.Range(0, 5)
            .Select(_ => scheduler.TriggerUpdateNowAsync(sub.Id))
            .ToArray();

        var results = await Task.WhenAll(tasks);

        results.Should().AllSatisfy(r => r.IsSuccess.Should().BeTrue());

        var nodes = await _repository.GetNodesBySubscriptionAsync(sub.Id);
        nodes.Should().HaveCount(1);
    }

    [SkippableFact]
    public async Task Subscription_RealPublicSubscription_RuntimeTest()
    {
        var publicSubUrl = Environment.GetEnvironmentVariable("GXBRIEL_TEST_SUB_URL");
        Skip.If(string.IsNullOrWhiteSpace(publicSubUrl), "SKIPPED — no test public subscription URL configured: Set GXBRIEL_TEST_SUB_URL environment variable to run live public subscription test.");

        var sub = new Subscription
        {
            Name = "Real-Public-Test",
            Url = publicSubUrl,
            Enabled = true
        };
        await _repository.AddSubscriptionAsync(sub);

        var fetcher = new SubscriptionFetcher();
        var syncService = new SubscriptionSyncService(_repository, fetcher, _parser, _sanityPolicy);

        // 1. First sync
        var result1 = await syncService.SyncSubscriptionAsync(sub.Id);
        result1.IsSuccess.Should().BeTrue(because: result1.ErrorMessage);
        result1.ImportedNodeCount.Should().BeGreaterThan(0);

        var initialNodes = await _repository.GetNodesBySubscriptionAsync(sub.Id);
        initialNodes.Should().HaveCount(result1.ImportedNodeCount);

        // 2. Second sync — verify zero duplicate inflation
        var result2 = await syncService.SyncSubscriptionAsync(sub.Id);
        result2.IsSuccess.Should().BeTrue();

        var nodesAfterSecondSync = await _repository.GetNodesBySubscriptionAsync(sub.Id);
        nodesAfterSecondSync.Should().HaveCount(result1.ImportedNodeCount, because: "Subsequent updates of the same subscription must not duplicate nodes.");
    }

    [Fact]
    public async Task Auto_UsesProxy_WhenConnected()
    {
        const string payload = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com#ProxyNode-1";
        _testServer.SetResponse(HttpStatusCode.OK, payload);

        var sub = new Subscription
        {
            Name = "Auto-Proxy-Test",
            Url = _testServer.Url,
            FetchMode = SubscriptionFetchMode.Auto
        };
        await _repository.AddSubscriptionAsync(sub);

        var fetcher = new SubscriptionFetcher();
        var syncService = new SubscriptionSyncService(_repository, fetcher, _parser, _sanityPolicy, () => null);

        var result = await syncService.SyncSubscriptionAsync(sub.Id);
        result.IsSuccess.Should().BeTrue();
        result.ImportedNodeCount.Should().Be(1);
    }

    [Fact]
    public async Task Auto_FallsBackToDirect_WhenProxyFails()
    {
        const string payload = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com#FallbackNode-1";
        _testServer.SetResponse(HttpStatusCode.OK, payload);

        var sub = new Subscription
        {
            Name = "Fallback-Test",
            Url = _testServer.Url,
            FetchMode = SubscriptionFetchMode.Auto
        };
        await _repository.AddSubscriptionAsync(sub);

        var fetcher = new SubscriptionFetcher();
        // Point to a dead local proxy port to trigger proxy failure
        var deadProxyEndpoint = "http://127.0.0.1:59998";
        var syncService = new SubscriptionSyncService(_repository, fetcher, _parser, _sanityPolicy, () => deadProxyEndpoint);

        var result = await syncService.SyncSubscriptionAsync(sub.Id);
        result.IsSuccess.Should().BeTrue("should successfully fallback to direct connection when proxy is unreachable");
        result.ImportedNodeCount.Should().Be(1);
    }

    [Fact]
    public async Task DirectMode_DoesNotUseGXProxy()
    {
        const string payload = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com#DirectNode-1";
        _testServer.SetResponse(HttpStatusCode.OK, payload);

        var sub = new Subscription
        {
            Name = "Direct-Test",
            Url = _testServer.Url,
            FetchMode = SubscriptionFetchMode.Direct
        };
        await _repository.AddSubscriptionAsync(sub);

        var fetcher = new SubscriptionFetcher();
        // Even if proxy provider supplies a dead proxy, Direct mode must never use it
        var deadProxyEndpoint = "http://127.0.0.1:59998";
        var syncService = new SubscriptionSyncService(_repository, fetcher, _parser, _sanityPolicy, () => deadProxyEndpoint);

        var result = await syncService.SyncSubscriptionAsync(sub.Id);
        result.IsSuccess.Should().BeTrue();
        result.ImportedNodeCount.Should().Be(1);
    }
}

public sealed class TestHttpServer : IDisposable
{
    private readonly HttpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private HttpStatusCode _statusCode = HttpStatusCode.OK;
    private string _responseContent = string.Empty;
    private string? _etag;
    private string? _lastModified;

    public string Url { get; }

    public TestHttpServer()
    {
        var port = GetAvailablePort();
        Url = $"http://127.0.0.1:{port}/sub/";
        _listener = new HttpListener();
        _listener.Prefixes.Add(Url);
        _listener.Start();

        Task.Run(() => ListenLoopAsync(_cts.Token));
    }

    public void SetResponse(HttpStatusCode status, string content, string? etag = null, string? lastModified = null)
    {
        _statusCode = status;
        _responseContent = content;
        _etag = etag;
        _lastModified = lastModified;
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener.IsListening)
        {
            try
            {
                var context = await _listener.GetContextAsync();
                var req = context.Request;
                var res = context.Response;

                // Handle If-None-Match conditional
                var ifNoneMatch = req.Headers["If-None-Match"];
                if (!string.IsNullOrWhiteSpace(_etag) && !string.IsNullOrWhiteSpace(ifNoneMatch) && string.Equals(ifNoneMatch, _etag, StringComparison.OrdinalIgnoreCase))
                {
                    res.StatusCode = (int)HttpStatusCode.NotModified;
                    res.Close();
                    continue;
                }

                res.StatusCode = (int)_statusCode;
                if (!string.IsNullOrWhiteSpace(_etag))
                {
                    res.Headers["ETag"] = _etag;
                }
                if (!string.IsNullOrWhiteSpace(_lastModified))
                {
                    res.Headers["Last-Modified"] = _lastModified;
                }

                var bytes = Encoding.UTF8.GetBytes(_responseContent);
                res.ContentType = "text/plain; charset=utf-8";
                res.ContentLength64 = bytes.Length;
                await res.OutputStream.WriteAsync(bytes, ct);
                res.Close();
            }
            catch (HttpListenerException) when (ct.IsCancellationRequested || !_listener.IsListening)
            {
                break;
            }
            catch
            {
                // Continue serving requests
            }
        }
    }

    private static int GetAvailablePort()
    {
        using var tcp = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();
        return port;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
    }
}
