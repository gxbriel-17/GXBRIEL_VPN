using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.PrivateRoute;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class PrivateRouteRecoveryTests
{
    [Fact]
    public async Task AutomaticRetryDoesNotCancelItsOwnConnectionToken()
    {
        var observedCancellation = new List<bool>();
        var candidates = Enumerable.Range(0, 20).Select(i => new ProxyNode { Id = $"closed-{i}", Address = "127.0.0.1", Port = 0 }).ToList();
        // An invalid hostname fails locally, without sending DNS requests or starting a tunnel.
        candidates.Add(new ProxyNode { Id = "invalid-host", Address = new string('x', 256), Port = 443 });
        var calls = 0;
        var repository = Stub<ISubscriptionRepository>((method, args) =>
        {
            Assert.Equal("GetAllNodesAsync", method.Name);
            var ct = (CancellationToken)args[0]!;
            observedCancellation.Add(ct.IsCancellationRequested);
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<ProxyNode>>(++calls == 1 ? candidates : Array.Empty<ProxyNode>());
        });
        var torMarker = Path.GetTempFileName();
        var route = CreateIsolated(repository, new FakePrivacyLock(), torMarker);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await route.StartAsync(ct: timeout.Token);
            Assert.True(observedCancellation.Count == 2, $"State={route.CurrentStatus.State}, error={route.CurrentStatus.LastError}, message={route.CurrentStatus.StatusMessage}");
            Assert.Equal(new[] { false, false }, observedCancellation);
            Assert.Equal(PrivateRouteState.Failed, route.CurrentStatus.State);
            Assert.Equal(PrivateRouteErrorCategory.UnsupportedNode, route.CurrentStatus.LastError);
            Assert.Equal(1, route.CurrentStatus.RecoveryAttempt);
        }
        finally { await route.DisposeAsync(); File.Delete(torMarker); }
    }

    [Fact]
    public async Task EntrySelectionUnderPrivacyLockDoesNotProbeOutsideAllowedRoute()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var candidate = new ProxyNode { Id = "next-entry", Address = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port };
        var repository = Stub<ISubscriptionRepository>((_, _) => Task.FromResult<IReadOnlyList<ProxyNode>>(new[] { candidate }));
        var privacy = new FakePrivacyLock { Active = true };
        var route = CreateIsolated(repository, privacy, "unused");
        try
        {
            var method = typeof(PrivateRouteOrchestrator).GetMethod("ResolveEntryNodeAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var selected = await (Task<ProxyNode?>)method.Invoke(route, new object?[] { null, CancellationToken.None })!;
            Assert.Same(candidate, selected);
            Assert.False(listener.Server.Poll(1000, SelectMode.SelectRead), "Selection must not open a direct TCP probe while Privacy Lock is active.");
            Assert.Equal(0, privacy.DisengageCalls);
        }
        finally { await route.DisposeAsync(); listener.Stop(); }
    }

    [Fact]
    public async Task BootstrapWaitDoesNotAbortDescriptorDownloadsAfter25Seconds()
    {
        var repository = Stub<ISubscriptionRepository>((_, _) => Task.FromResult<IReadOnlyList<ProxyNode>>(Array.Empty<ProxyNode>()));
        var route = CreateIsolated(repository, new FakePrivacyLock(), "unused");
        typeof(PrivateRouteOrchestrator).GetField("_status", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(route, new PrivateRouteStatus { TorBootstrapPercent = 50 });
        try
        {
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(27));
            var method = typeof(PrivateRouteOrchestrator).GetMethod("WaitForBootstrapAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var wait = (Task<bool>)method.Invoke(route, new object[] { cancellation.Token })!;
            // A cancellation at 27s must end this wait, rather than a false failure at 25s.
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await wait);
        }
        finally { await route.DisposeAsync(); }
    }

    private static PrivateRouteOrchestrator CreateIsolated(ISubscriptionRepository repository, FakePrivacyLock privacy, string torMarker)
    {
        // Skip the production constructor's global temp cleanup and OS event subscriptions.
        // All state and services belong to this test; no firewall, registry, or user data are touched.
        var route = (PrivateRouteOrchestrator)RuntimeHelpers.GetUninitializedObject(typeof(PrivateRouteOrchestrator));
        void Set(string name, object value) => typeof(PrivateRouteOrchestrator).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(route, value);
        Set("_stateLock", new object());
        Set("_status", new PrivateRouteStatus());
        Set("_failedNodeIds", new HashSet<string>());
        Set("_options", new PrivateRouteOptions { MaxRecoveryAttempts = 1 });
        Set("_subscriptionRepo", repository);
        Set("_privacyLockService", privacy);
        Set("_compatibilityEvaluator", Stub<IPrivateRouteCompatibilityEvaluator>((method, args) => method.Name == "FilterAndRank" ? ((IEnumerable<ProxyNode>)args[0]!).ToList() : throw new NotSupportedException(method.Name)));
        Set("_torManager", Stub<ITorRuntimeManager>((method, _) => method.Name switch
        {
            "LocateExecutable" => torMarker,
            "GetDataDirectory" => Path.GetTempPath(),
            "LocateGeoIpFiles" => ((string?)null, (string?)null),
            "CleanStaleState" => null,
            _ => throw new NotSupportedException(method.Name)
        }));
        Set("_dnsLeakGuard", Stub<IDnsLeakGuard>((method, _) => method.Name == "get_IsActive" ? false : Task.CompletedTask));
        Set("_healthService", Stub<IPrivateRouteHealthService>((_, _) => Task.FromResult(new PrivateRouteHealthReport())));
        typeof(PrivateRouteOrchestrator).GetField("_entryAddressCache", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(route, new ConcurrentDictionary<string, IPAddress>(StringComparer.OrdinalIgnoreCase));
        return route;
    }

    private static T Stub<T>(Func<MethodInfo, object?[], object?> handler) where T : class
    {
        var value = DispatchProxy.Create<T, RecoveryStub>();
        ((RecoveryStub)(object)value).Handler = handler;
        return value;
    }

    public class RecoveryStub : DispatchProxy
    {
        public Func<MethodInfo, object?[], object?> Handler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args!);
    }

    private sealed class FakePrivacyLock : IPrivacyLockService
    {
        public bool Active { get; set; }
        public bool IsActive => Active;
        public int DisengageCalls { get; private set; }
        public Task EngageAsync(string ip, bool allowLan = true, CancellationToken ct = default) { Active = true; return Task.CompletedTask; }
        public Task UpdateEntryServerAsync(string ip, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisengageAsync(CancellationToken ct = default) { Active = false; DisengageCalls++; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
