using System.Diagnostics;
using System.Net;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.Application.Coordination;

public sealed class ActiveConnectionMonitor : IActiveConnectionMonitor
{
    private readonly ILogger<ActiveConnectionMonitor>? _logger;
    private readonly Func<int, HttpMessageHandler> _handlerFactory;
    private readonly IReadOnlyList<HealthTarget> _targets;
    private CancellationTokenSource? _cts;
    private Task? _monitorLoopTask;
    private int _localHttpPort;
    private int _generation;
    private bool _disposed;

    public event Action<int>? LatencySampled;
    public event Action<ProbeFailureType, string>? FailureDetected;

    public bool IsMonitoring => _cts is { IsCancellationRequested: false };

    public ActiveConnectionMonitor(ILogger<ActiveConnectionMonitor>? logger = null,
        Func<int, HttpMessageHandler>? handlerFactory = null, IReadOnlyList<HealthTarget>? targets = null)
    {
        _logger = logger;
        _handlerFactory = handlerFactory ?? (port => new SocketsHttpHandler
        {
            Proxy = new WebProxy($"http://127.0.0.1:{port}"),
            UseProxy = true,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(4)
        });
        _targets = targets ?? new[]
        {
            new HealthTarget { Url = "https://cp.cloudflare.com/generate_204", ExpectedStatusCode = 204 },
            new HealthTarget { Url = "https://www.google.com/generate_204", ExpectedStatusCode = 204 }
        };
        if (_targets.Count == 0) throw new ArgumentException("At least one verification target is required.", nameof(targets));
    }

    public void StartMonitoring(int localHttpPort, FailoverOptions options)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        StopMonitoring();

        _localHttpPort = localHttpPort;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _monitorLoopTask = Task.Run(() => RunMonitorLoopAsync(localHttpPort, options, token));
    }

    public void StopMonitoring()
    {
        Interlocked.Increment(ref _generation);
        var cts = Interlocked.Exchange(ref _cts, null);
        if (cts != null)
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    public async Task<bool> ProbeCurrentConnectionAsync(int localHttpPort, int timeoutSeconds, bool raiseEvents = true, CancellationToken ct = default)
        => (await ProbeConnectionCoreAsync(localHttpPort, timeoutSeconds, raiseEvents, ct).ConfigureAwait(false)).IsConnected;

    public Task<ConnectionProbeResult> ProbeCurrentConnectionDetailedAsync(int localHttpPort, int timeoutSeconds, CancellationToken ct = default)
        => ProbeConnectionCoreAsync(localHttpPort, timeoutSeconds, raiseEvents: false, ct);

    private async Task<ConnectionProbeResult> ProbeConnectionCoreAsync(int localHttpPort, int timeoutSeconds, bool raiseEvents, CancellationToken ct)
    {
        var generation = Volatile.Read(ref _generation);
        using var client = new HttpClient(_handlerFactory(localHttpPort)) { Timeout = Timeout.InfiniteTimeSpan };
        var failure = ProbeFailureType.HttpTimeout;
        var error = "HTTP verification through active proxy timed out.";
        // Fallback targets share one deadline; one blocked endpoint cannot double connection time.
        var totalTimeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 10));
        var perTargetTimeout = TimeSpan.FromTicks(Math.Max(TimeSpan.FromMilliseconds(250).Ticks, totalTimeout.Ticks / _targets.Count));
        foreach (var target in _targets)
        {
            ct.ThrowIfCancellationRequested();
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(perTargetTimeout);
            try
            {
                var sw = Stopwatch.StartNew();
                using var response = await client.GetAsync(target.Url, HttpCompletionOption.ResponseHeadersRead, attempt.Token).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if ((int)response.StatusCode == target.ExpectedStatusCode)
                {
                    if (ShouldPublish(raiseEvents, generation, localHttpPort, ct))
                        LatencySampled?.Invoke((int)Math.Max(1, sw.ElapsedMilliseconds));
                    return ConnectionProbeResult.ConnectedIn((int)Math.Max(1, sw.ElapsedMilliseconds));
                }
                failure = ProbeFailureType.HttpUnexpectedStatus;
                error = $"HTTP {(int)response.StatusCode}; expected {target.ExpectedStatusCode}.";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (OperationCanceledException)
            {
                failure = ProbeFailureType.HttpTimeout;
                error = "HTTP verification through active proxy timed out.";
            }
            catch (HttpRequestException ex)
            {
                failure = ProbeFailureType.ProxyConnectTimeout;
                error = $"Proxy verification failed ({ex.GetType().Name}): {SafeExceptionMessage(ex)}";
            }
        }
        ct.ThrowIfCancellationRequested();
        if (ShouldPublish(raiseEvents, generation, localHttpPort, ct)) FailureDetected?.Invoke(failure, error);
        return ConnectionProbeResult.Failed($"{failure}: {error}");
    }

    private static string SafeExceptionMessage(HttpRequestException exception)
    {
        var message = exception.InnerException?.Message ?? exception.Message;
        message = System.Text.RegularExpressions.Regex.Replace(message,
            @"(?i)(?:vless|vmess|trojan|ss|hysteria2|tuic)://[^\s'\""<>]+", "[node URI redacted]");
        return message.Length <= 240 ? message : message[..240];
    }

    private bool ShouldPublish(bool raiseEvents, int generation, int port, CancellationToken ct) =>
        raiseEvents && !ct.IsCancellationRequested && generation == Volatile.Read(ref _generation) &&
        port == _localHttpPort && IsMonitoring;

    private async Task RunMonitorLoopAsync(int localHttpPort, FailoverOptions options, CancellationToken ct)
    {
        var attempts = 0;
        var verified = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                verified |= await ProbeCurrentConnectionAsync(localHttpPort, options.CandidateVerificationTimeoutSeconds, raiseEvents: true, ct).ConfigureAwait(false);
                attempts++;
                var seconds = !verified && attempts < 3 ? 4 : Math.Max(5, options.HealthMonitorIntervalSeconds);
                await Task.Delay(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Active connection health monitor error: {Message}", ex.Message);
                try { await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopMonitoring();
    }

    public async ValueTask DisposeAsync()
    {
        Dispose();
        if (_monitorLoopTask != null) await _monitorLoopTask.ConfigureAwait(false);
    }
}
