using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Contracts;

public sealed class HealthTarget
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public int ExpectedStatusCode { get; set; } = 204;
    public int TimeoutMs { get; set; } = 5000;
}

public sealed class HealthTestOptions
{
    public HealthTestMode Mode { get; set; } = HealthTestMode.Full;
    public int Concurrency { get; set; } = 8;
    public int MaxPerHostConcurrency { get; set; } = 6;
    public int TimeoutSeconds { get; set; } = 8;
    public int SampleCount { get; set; } = 3;
    public bool CheckEgressIp { get; set; } = false;
    public bool MeasureSpeed { get; set; } = false;
    public string? SpeedTestUrl { get; set; }
    public IReadOnlyList<HealthTarget>? CustomTargets { get; set; }
    public string? SessionId { get; set; }
}

public interface IBaselineNetworkChecker
{
    Task<bool> IsNetworkAvailableAsync(CancellationToken ct = default);
    Task<(bool IsOk, int LatencyMs, string? Error)> ProbeBaselineAsync(CancellationToken ct = default);
}

public interface IPortAllocator
{
    Task<(int SocksPort, int HttpPort)> AllocatePortPairAsync(CancellationToken ct = default);
    void ReleasePortPair(int socksPort, int httpPort);
    Task<IReadOnlyList<int>> AllocatePortsAsync(int count, CancellationToken ct = default);
    void ReleasePorts(IEnumerable<int> ports);
}

public interface IHealthTargetProvider
{
    IReadOnlyList<HealthTarget> GetTargets();
    HealthTarget GetPrimaryTarget();
}

public sealed record SpeedMeasurementDetails(
    long BytesReadExact,
    long ElapsedTicks,
    double ElapsedSecondsExact,
    double CalculatedBits,
    double CalculatedMbps,
    DateTime TimestampUtc,
    string RawSource);

public interface INodeProbeExecutor
{
    Task<NodeProbeResult> ProbeNodeAsync(
        ProxyNode node,
        HealthTestOptions options,
        CancellationToken ct = default);

    Task<double> MeasureSpeedAsync(
        ProxyNode node,
        string speedTestUrl,
        int timeoutSeconds = 6,
        CancellationToken ct = default);

    Task<SpeedMeasurementDetails> MeasureSpeedDetailedAsync(
        ProxyNode node,
        string speedTestUrl,
        int timeoutSeconds = 6,
        CancellationToken ct = default);

    /// <summary>
    /// Mixed test: запускает один ephemeral core и выполняет через него RealPing + SpeedTest.
    /// Эквивалент ESpeedActionType.Mixedtest в v2rayN — один проход, один core на узел.
    /// Если пинг провален — скорость не измеряется (SpeedMeasurementDetails == null).
    /// </summary>
    Task<(NodeProbeResult Probe, SpeedMeasurementDetails? Speed)> ProbeThenMeasureAsync(
        ProxyNode node,
        HealthTestOptions options,
        string speedTestUrl,
        int speedTimeoutSeconds = 12,
        CancellationToken ct = default);

    /// <summary>
    /// Multi-inbound batch RealPing: генерирует единую конфигурацию с несколькими портами
    /// и запускает один процесс ядра на пачку серверов, как v2rayN Realping.
    /// Размер страницы соответствует v2rayN Global.SpeedTestPageSize (1000 по умолчанию).
    /// </summary>
    Task<IReadOnlyDictionary<string, NodeProbeResult>> ProbeNodesBatchAsync(
        IReadOnlyList<ProxyNode> nodes,
        HealthTestOptions options,
        Action<string, NodeProbeResult>? onNodeUpdated = null,
        CancellationToken ct = default);
}

public interface IHealthAggregator
{
    NodeHealth AggregateSamples(
        string nodeId,
        IReadOnlyList<NodeHealthSample> samples,
        NodeHealth? existing = null);

    (int Median, int P95, int Jitter) CalculateLatencyMetrics(IReadOnlyList<int> latencies);
}

public interface INodeScoringEngine
{
    NodeScoreBreakdown CalculateScore(
        ProxyNode node,
        NodeHealth health,
        IReadOnlyList<NodeHealthSample> recentSamples);

    int CalculateConfidence(
        NodeHealth health,
        IReadOnlyList<NodeHealthSample> recentSamples);
}

public sealed class HealthRetentionOptions
{
    public TimeSpan RawSampleRetentionPeriod { get; set; } = TimeSpan.FromDays(7);
    public int MaxSamplesPerNode { get; set; } = 100;
    public int BatchDeleteLimit { get; set; } = 1000;
}

public interface IHealthSampleRepository
{
    Task AddSampleAsync(NodeHealthSample sample, CancellationToken ct = default);
    Task AddSamplesBatchAsync(IReadOnlyList<NodeHealthSample> samples, CancellationToken ct = default);
    Task<IReadOnlyList<NodeHealthSample>> GetRecentSamplesAsync(string nodeId, TimeSpan window, CancellationToken ct = default);
    Task<IReadOnlyList<NodeHealthSample>> GetSamplesBySessionAsync(string sessionId, CancellationToken ct = default);
    Task SaveNodeHealthAsync(NodeHealth health, CancellationToken ct = default);
    Task SaveNodeHealthBatchAsync(IReadOnlyList<NodeHealth> healthList, CancellationToken ct = default);
    Task<NodeHealth?> GetNodeHealthAsync(string nodeId, CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, NodeHealth>> GetAllNodeHealthAsync(CancellationToken ct = default);
    Task PruneOldSamplesAsync(TimeSpan olderThan, CancellationToken ct = default);
    Task<int> PruneSamplesAsync(HealthRetentionOptions options, CancellationToken ct = default);
}

public interface INodeHealthEngine
{
    event Action<HealthProgress>? ProgressChanged;
    event Action<NodeProbeResult>? NodeTested;

    bool IsTesting { get; }
    Task<HealthTestSession> RunTestAsync(
        IReadOnlyList<ProxyNode> nodes,
        HealthTestOptions options,
        CancellationToken ct = default);

    Task CancelAsync();
}
