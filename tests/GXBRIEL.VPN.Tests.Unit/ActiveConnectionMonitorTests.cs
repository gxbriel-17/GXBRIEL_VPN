using System.Net;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Coordination;
using GXBRIEL.VPN.Domain.Enums;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class ActiveConnectionMonitorTests
{
    private static readonly HealthTarget[] Targets =
    [
        new() { Url = "https://first.invalid/204" },
        new() { Url = "https://second.invalid/204" }
    ];

    [Fact]
    public async Task FirstCheckRunsImmediatelyInsteadOfWaitingForPeriodicInterval()
    {
        var sampled = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var monitor = Create((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        monitor.LatencySampled += n => sampled.TrySetResult(n);
        monitor.StartMonitoring(12345, new FailoverOptions { HealthMonitorIntervalSeconds = 60 });

        Assert.True(await sampled.Task.WaitAsync(TimeSpan.FromSeconds(3)) > 0);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Redirect)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task WrongHttpStatusDoesNotConfirmInternetAccess(HttpStatusCode status)
    {
        await using var monitor = Create((_, _) => Task.FromResult(new HttpResponseMessage(status)));
        Assert.False(await monitor.ProbeCurrentConnectionAsync(12345, 2, raiseEvents: false));
    }

    [Fact]
    public async Task BlockedPrimaryDoesNotHideHealthyFallback()
    {
        var calls = 0;
        await using var monitor = Create((_, _) => ++calls == 1
            ? Task.FromException<HttpResponseMessage>(new HttpRequestException("blocked"))
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        Assert.True(await monitor.ProbeCurrentConnectionAsync(12345, 2, raiseEvents: false));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task DetailedProbePreservesProxyFailureCauseForConnectionDiagnostics()
    {
        await using var monitor = Create((_, _) => Task.FromException<HttpResponseMessage>(
            new HttpRequestException("request failed", new InvalidOperationException("connection refused"))));

        var result = await monitor.ProbeCurrentConnectionDetailedAsync(12345, 2);

        Assert.False(result.IsConnected);
        Assert.Contains("connection refused", result.FailureReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DetailedProbeReportsTheFallbackThatRejectedTheTunnel()
    {
        await using var monitor = Create((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)));

        var result = await monitor.ProbeCurrentConnectionDetailedAsync(12345, 2);

        Assert.False(result.IsConnected);
        Assert.Contains("HttpUnexpectedStatus", result.FailureReason, StringComparison.Ordinal);
        Assert.Contains("403", result.FailureReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PrimaryTimeoutLeavesTimeForFallbackWithinOneSharedBudget()
    {
        var calls = 0;
        await using var monitor = Create(async (_, ct) =>
        {
            if (Interlocked.Increment(ref calls) == 1) await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        var timer = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(await monitor.ProbeCurrentConnectionAsync(12345, 2, raiseEvents: false));
        Assert.InRange(timer.Elapsed.TotalSeconds, 0.8, 2.5);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task StopSuppressesDelayedResultAndIsSafeToRepeat()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = 0;
        await using var monitor = Create((_, _) => { started.TrySetResult(); return release.Task; });
        monitor.LatencySampled += _ => Interlocked.Increment(ref events);
        monitor.FailureDetected += (_, _) => Interlocked.Increment(ref events);
        monitor.StartMonitoring(12345, new FailoverOptions());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        monitor.StopMonitoring();
        monitor.StopMonitoring();
        release.SetResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        await monitor.DisposeAsync();
        Assert.False(monitor.IsMonitoring);
        Assert.Equal(0, events);
    }

    [Fact]
    public async Task ExternalCancellationPropagatesRatherThanReportingDeadServer()
    {
        await using var monitor = Create(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => monitor.ProbeCurrentConnectionAsync(12345, 5, false, cts.Token));
    }

    private static ActiveConnectionMonitor Create(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) =>
        new(handlerFactory: _ => new Handler(send), targets: Targets);

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct);
    }
}
