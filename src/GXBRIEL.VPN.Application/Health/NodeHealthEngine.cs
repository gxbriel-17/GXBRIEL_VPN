using System.Collections.Concurrent;
using System.Diagnostics;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.Application.Health;

public sealed class NodeHealthEngine : INodeHealthEngine
{
    private readonly IBaselineNetworkChecker _baselineChecker;
    private readonly INodeProbeExecutor _probeExecutor;
    private readonly IHealthAggregator _healthAggregator;
    private readonly INodeScoringEngine _scoringEngine;
    private readonly IHealthSampleRepository _healthRepo;
    private readonly ILogger<NodeHealthEngine>? _logger;

    private CancellationTokenSource? _activeCts;
    private readonly object _stateLock = new();
    private bool _isTesting;

    public event Action<HealthProgress>? ProgressChanged;
    public event Action<NodeProbeResult>? NodeTested;

    public bool IsTesting
    {
        get
        {
            lock (_stateLock) return _isTesting;
        }
        private set
        {
            lock (_stateLock) _isTesting = value;
        }
    }

    public NodeHealthEngine(
        IBaselineNetworkChecker baselineChecker,
        INodeProbeExecutor probeExecutor,
        IHealthAggregator healthAggregator,
        INodeScoringEngine scoringEngine,
        IHealthSampleRepository healthRepo,
        ILogger<NodeHealthEngine>? logger = null)
    {
        _baselineChecker = baselineChecker;
        _probeExecutor = probeExecutor;
        _healthAggregator = healthAggregator;
        _scoringEngine = scoringEngine;
        _healthRepo = healthRepo;
        _logger = logger;
    }

    public async Task<HealthTestSession> RunTestAsync(
        IReadOnlyList<ProxyNode> nodes,
        HealthTestOptions options,
        CancellationToken ct = default)
    {
        lock (_stateLock)
        {
            if (_isTesting)
                throw new InvalidOperationException("A health test session is already in progress.");
            _isTesting = true;
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _activeCts = linkedCts;

        var sessionId = options.SessionId ?? Guid.NewGuid().ToString("N");
        options.SessionId = sessionId;

        var session = new HealthTestSession
        {
            Id = sessionId,
            StartedAt = DateTime.UtcNow,
            Mode = options.Mode,
            TotalNodes = nodes.Count,
            Concurrency = options.Concurrency
        };

        try
        {
            // ── Level 0: Baseline Network Check ─────────────────────────────────
            try
            {
                var (baselineOk, baselineLatency, baselineError) = await _baselineChecker.ProbeBaselineAsync(linkedCts.Token);
                if (!baselineOk)
                {
                    _logger?.LogWarning("Local baseline network check was degraded ({Error}). Continuing proxy node probe.", baselineError);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogDebug(ex, "Baseline network check probe skipped.");
            }

            var globalSemaphore = new SemaphoreSlim(Math.Max(1, options.Concurrency));
            var hostSemaphores = new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.OrdinalIgnoreCase);

            var sw = Stopwatch.StartNew();
            var completedCount = 0;
            var passedCount = 0;
            var failedCount = 0;
            var skippedCount = 0;
            var activeTestingCount = 0;

            var tasks = nodes.Select(async node =>
            {
                if (linkedCts.IsCancellationRequested)
                {
                    Interlocked.Increment(ref skippedCount);
                    return;
                }

                var hostKey = (node.Address ?? "unknown").Trim().ToLowerInvariant();
                var hostSem = hostSemaphores.GetOrAdd(hostKey, _ => new SemaphoreSlim(Math.Max(1, options.MaxPerHostConcurrency)));

                var acquiredGlobal = false;
                var acquiredHost = false;

                try
                {
                    await globalSemaphore.WaitAsync(linkedCts.Token);
                    acquiredGlobal = true;

                    await hostSem.WaitAsync(linkedCts.Token);
                    acquiredHost = true;

                    Interlocked.Increment(ref activeTestingCount);

                    var probeResult = await _probeExecutor.ProbeNodeAsync(node, options, linkedCts.Token);

                    // Create Sample
                    var sample = new NodeHealthSample
                    {
                        NodeId = node.Id,
                        SampledAt = probeResult.Timestamp,
                        LevelReached = probeResult.LevelReached,
                        IsSuccess = probeResult.IsSuccess,
                        FailureType = probeResult.FailureType,
                        ErrorMessage = probeResult.ErrorMessage,
                        EndpointLatencyMs = probeResult.EndpointLatencyMs,
                        ProxyLatencyMs = probeResult.ProxyHandshakeLatencyMs,
                        HttpLatencyMs = probeResult.HttpLatencyMs,
                        TotalLatencyMs = probeResult.TotalLatencyMs,
                        CoreId = probeResult.CoreId,
                        CoreVersion = probeResult.CoreVersion,
                        HealthTargetId = probeResult.HealthTarget,
                        SessionId = sessionId
                    };

                    await _healthRepo.AddSampleAsync(sample, linkedCts.Token);

                    // Aggregate
                    var recentSamples = await _healthRepo.GetRecentSamplesAsync(node.Id, TimeSpan.FromDays(7), linkedCts.Token);
                    var existingHealth = await _healthRepo.GetNodeHealthAsync(node.Id, linkedCts.Token);
                    var updatedHealth = _healthAggregator.AggregateSamples(node.Id, recentSamples, existingHealth);

                    // Score & Confidence
                    var scoreBreakdown = _scoringEngine.CalculateScore(node, updatedHealth, recentSamples);
                    updatedHealth.Score = scoreBreakdown.Score;
                    updatedHealth.Confidence = scoreBreakdown.Confidence;

                    await _healthRepo.SaveNodeHealthAsync(updatedHealth, linkedCts.Token);

                    if (probeResult.IsSuccess)
                    {
                        Interlocked.Increment(ref passedCount);
                    }
                    else
                    {
                        Interlocked.Increment(ref failedCount);
                    }

                    NodeTested?.Invoke(probeResult);
                }
                catch (OperationCanceledException) when (linkedCts.IsCancellationRequested)
                {
                    Interlocked.Increment(ref skippedCount);
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref failedCount);
                    _logger?.LogError(ex, "Unexpected error while testing node {NodeId}: {Message}", node.Id, ex.Message);
                }
                finally
                {
                    if (acquiredHost)
                    {
                        Interlocked.Decrement(ref activeTestingCount);
                        hostSem.Release();
                    }
                    if (acquiredGlobal)
                    {
                        globalSemaphore.Release();
                    }

                    var c = Interlocked.Increment(ref completedCount);
                    var elapsedSec = Math.Max(0.001, sw.Elapsed.TotalSeconds);
                    var speed = c / elapsedSec;

                    var p = new HealthProgress
                    {
                        SessionId = sessionId,
                        Total = nodes.Count,
                        Queued = Math.Max(0, nodes.Count - c - activeTestingCount),
                        Testing = activeTestingCount,
                        Passed = passedCount,
                        Failed = failedCount,
                        Skipped = skippedCount,
                        NodesPerSecond = Math.Round(speed, 1),
                        CurrentNodeName = node.Remark
                    };
                    ProgressChanged?.Invoke(p);
                }
            }).ToList();

            await Task.WhenAll(tasks);

            session.FinishedAt = DateTime.UtcNow;
            session.CompletedNodes = completedCount;
            session.HealthyNodes = passedCount;
            session.FailedNodes = failedCount;
            session.SkippedNodes = skippedCount;
            session.IsCancelled = linkedCts.IsCancellationRequested;

            return session;
        }
        finally
        {
            IsTesting = false;
            _activeCts = null;
        }
    }

    public Task CancelAsync()
    {
        lock (_stateLock)
        {
            _activeCts?.Cancel();
        }
        return Task.CompletedTask;
    }

    private void ReportProgress(HealthTestSession session, int completed, int testing, int queued, int passed, string? nodeName)
    {
        ProgressChanged?.Invoke(new HealthProgress
        {
            SessionId = session.Id,
            Total = session.TotalNodes,
            Queued = queued,
            Testing = testing,
            Passed = passed,
            Failed = session.FailedNodes,
            Skipped = session.SkippedNodes,
            NodesPerSecond = 0,
            CurrentNodeName = nodeName
        });
    }
}
