using System.Data.Common;
using System.Text.Json;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Data.Sqlite;

namespace GXBRIEL.VPN.Infrastructure.Database;

public sealed class SqliteHealthRepository : IHealthSampleRepository
{
    private readonly DatabaseBootstrap _bootstrap;

    public SqliteHealthRepository(DatabaseBootstrap bootstrap)
    {
        _bootstrap = bootstrap ?? throw new ArgumentNullException(nameof(bootstrap));
    }

    public async Task AddSampleAsync(NodeHealthSample sample, CancellationToken ct = default)
    {
        await AddSamplesBatchAsync([sample], ct);
    }

    public async Task AddSamplesBatchAsync(IReadOnlyList<NodeHealthSample> samples, CancellationToken ct = default)
    {
        if (samples.Count == 0)
            return;

        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        const string sql = """
            INSERT INTO NodeHealthSample (
                NodeId, SampledAt, LevelReached, IsSuccess, FailureType, ErrorMessage,
                EndpointLatencyMs, ProxyLatencyMs, HttpLatencyMs, TotalLatencyMs,
                CoreId, CoreVersion, HealthTargetId, SessionId
            ) VALUES (
                $NodeId, $SampledAt, $LevelReached, $IsSuccess, $FailureType, $ErrorMessage,
                $EndpointLatencyMs, $ProxyLatencyMs, $HttpLatencyMs, $TotalLatencyMs,
                $CoreId, $CoreVersion, $HealthTargetId, $SessionId
            );
            """;

        foreach (var s in samples)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = (SqliteTransaction)tx;
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$NodeId", s.NodeId);
            cmd.Parameters.AddWithValue("$SampledAt", s.SampledAt.ToString("o"));
            cmd.Parameters.AddWithValue("$LevelReached", (int)s.LevelReached);
            cmd.Parameters.AddWithValue("$IsSuccess", s.IsSuccess ? 1 : 0);
            cmd.Parameters.AddWithValue("$FailureType", s.FailureType.ToString());
            cmd.Parameters.AddWithValue("$ErrorMessage", (object?)s.ErrorMessage ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$EndpointLatencyMs", s.EndpointLatencyMs);
            cmd.Parameters.AddWithValue("$ProxyLatencyMs", s.ProxyLatencyMs);
            cmd.Parameters.AddWithValue("$HttpLatencyMs", s.HttpLatencyMs);
            cmd.Parameters.AddWithValue("$TotalLatencyMs", s.TotalLatencyMs);
            cmd.Parameters.AddWithValue("$CoreId", (object?)s.CoreId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$CoreVersion", (object?)s.CoreVersion ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$HealthTargetId", (object?)s.HealthTargetId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$SessionId", (object?)s.SessionId ?? DBNull.Value);

            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<NodeHealthSample>> GetRecentSamplesAsync(string nodeId, TimeSpan window, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        var cutoff = DateTime.UtcNow.Subtract(window).ToString("o");
        const string sql = """
            SELECT Id, NodeId, SampledAt, LevelReached, IsSuccess, FailureType, ErrorMessage,
                   EndpointLatencyMs, ProxyLatencyMs, HttpLatencyMs, TotalLatencyMs,
                   CoreId, CoreVersion, HealthTargetId, SessionId
            FROM NodeHealthSample
            WHERE NodeId = $NodeId AND SampledAt >= $Cutoff
            ORDER BY SampledAt ASC;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$NodeId", nodeId);
        cmd.Parameters.AddWithValue("$Cutoff", cutoff);

        var list = new List<NodeHealthSample>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadSample(reader));
        }

        return list;
    }

    public async Task<IReadOnlyList<NodeHealthSample>> GetSamplesBySessionAsync(string sessionId, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT Id, NodeId, SampledAt, LevelReached, IsSuccess, FailureType, ErrorMessage,
                   EndpointLatencyMs, ProxyLatencyMs, HttpLatencyMs, TotalLatencyMs,
                   CoreId, CoreVersion, HealthTargetId, SessionId
            FROM NodeHealthSample
            WHERE SessionId = $SessionId
            ORDER BY SampledAt ASC;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$SessionId", sessionId);

        var list = new List<NodeHealthSample>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadSample(reader));
        }

        return list;
    }

    public async Task SaveNodeHealthAsync(NodeHealth health, CancellationToken ct = default)
    {
        await SaveNodeHealthBatchAsync([health], ct);
    }

    public async Task SaveNodeHealthBatchAsync(IReadOnlyList<NodeHealth> healthList, CancellationToken ct = default)
    {
        if (healthList.Count == 0)
            return;

        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        const string sql = """
            INSERT INTO NodeHealth (
                NodeId, Status, LastSuccessAt, LastFailureAt, LastFailureReason,
                LastFailureType,
                SuccessCount, FailureCount, ConsecutiveFailures, ConsecutiveSuccesses,
                MedianRttMs, LastRttMs, P95RttMs, JitterMs,
                Availability1h, Availability24h, Availability7d,
                Score, Confidence, SampleCount, LastTestedAt, LastLayerReached,
                PublicEgressIp, SpeedMbps
            ) VALUES (
                $NodeId, $Status, $LastSuccessAt, $LastFailureAt, $LastFailureReason,
                $LastFailureType,
                $SuccessCount, $FailureCount, $ConsecutiveFailures, $ConsecutiveSuccesses,
                $MedianRttMs, $LastRttMs, $P95RttMs, $JitterMs,
                $Availability1h, $Availability24h, $Availability7d,
                $Score, $Confidence, $SampleCount, $LastTestedAt, $LastLayerReached,
                $PublicEgressIp, $SpeedMbps
            )
            ON CONFLICT(NodeId) DO UPDATE SET
                Status = excluded.Status,
                LastSuccessAt = excluded.LastSuccessAt,
                LastFailureAt = excluded.LastFailureAt,
                LastFailureReason = excluded.LastFailureReason,
                LastFailureType = excluded.LastFailureType,
                SuccessCount = excluded.SuccessCount,
                FailureCount = excluded.FailureCount,
                ConsecutiveFailures = excluded.ConsecutiveFailures,
                ConsecutiveSuccesses = excluded.ConsecutiveSuccesses,
                MedianRttMs = excluded.MedianRttMs,
                LastRttMs = excluded.LastRttMs,
                P95RttMs = excluded.P95RttMs,
                JitterMs = excluded.JitterMs,
                Availability1h = excluded.Availability1h,
                Availability24h = excluded.Availability24h,
                Availability7d = excluded.Availability7d,
                Score = excluded.Score,
                Confidence = excluded.Confidence,
                SampleCount = excluded.SampleCount,
                LastTestedAt = excluded.LastTestedAt,
                LastLayerReached = excluded.LastLayerReached,
                PublicEgressIp = excluded.PublicEgressIp,
                SpeedMbps = CASE WHEN excluded.SpeedMbps > 0 THEN excluded.SpeedMbps ELSE NodeHealth.SpeedMbps END;
            """;

        foreach (var h in healthList)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = (SqliteTransaction)tx;
            cmd.CommandText = sql;

            cmd.Parameters.AddWithValue("$NodeId", h.NodeId);
            cmd.Parameters.AddWithValue("$Status", h.Status.ToString());
            cmd.Parameters.AddWithValue("$LastSuccessAt", h.LastSuccessAt.HasValue ? h.LastSuccessAt.Value.ToString("o") : DBNull.Value);
            cmd.Parameters.AddWithValue("$LastFailureAt", h.LastFailureAt.HasValue ? h.LastFailureAt.Value.ToString("o") : DBNull.Value);
            cmd.Parameters.AddWithValue("$LastFailureReason", (object?)h.LastFailureReason ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$LastFailureType", h.LastFailureType.ToString());
            cmd.Parameters.AddWithValue("$SuccessCount", h.SuccessCount);
            cmd.Parameters.AddWithValue("$FailureCount", h.FailureCount);
            cmd.Parameters.AddWithValue("$ConsecutiveFailures", h.ConsecutiveFailures);
            cmd.Parameters.AddWithValue("$ConsecutiveSuccesses", h.ConsecutiveSuccesses);
            cmd.Parameters.AddWithValue("$MedianRttMs", h.MedianRttMs);
            cmd.Parameters.AddWithValue("$LastRttMs", h.LastRttMs);
            cmd.Parameters.AddWithValue("$P95RttMs", h.P95RttMs);
            cmd.Parameters.AddWithValue("$JitterMs", h.JitterMs);
            cmd.Parameters.AddWithValue("$Availability1h", h.Availability1h);
            cmd.Parameters.AddWithValue("$Availability24h", h.Availability24h);
            cmd.Parameters.AddWithValue("$Availability7d", h.Availability7d);
            cmd.Parameters.AddWithValue("$Score", h.Score);
            cmd.Parameters.AddWithValue("$Confidence", h.Confidence);
            cmd.Parameters.AddWithValue("$SampleCount", h.SampleCount);
            cmd.Parameters.AddWithValue("$LastTestedAt", h.LastTestedAt.HasValue ? h.LastTestedAt.Value.ToString("o") : DBNull.Value);
            cmd.Parameters.AddWithValue("$LastLayerReached", (int)h.LastLevelReached);
            cmd.Parameters.AddWithValue("$PublicEgressIp", (object?)h.PublicEgressIp ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$SpeedMbps", h.SpeedMbps);

            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task<NodeHealth?> GetNodeHealthAsync(string nodeId, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT NodeId, Status, LastSuccessAt, LastFailureAt, LastFailureReason,
                   LastFailureType, SuccessCount, FailureCount, ConsecutiveFailures, ConsecutiveSuccesses,
                   MedianRttMs, LastRttMs, P95RttMs, JitterMs,
                   Availability1h, Availability24h, Availability7d,
                   Score, Confidence, SampleCount, LastTestedAt, LastLayerReached,
                   PublicEgressIp, SpeedMbps
            FROM NodeHealth
            WHERE NodeId = $NodeId;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$NodeId", nodeId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
        {
            return ReadNodeHealth(reader);
        }

        return null;
    }

    public async Task<IReadOnlyDictionary<string, NodeHealth>> GetAllNodeHealthAsync(CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT NodeId, Status, LastSuccessAt, LastFailureAt, LastFailureReason,
                   LastFailureType, SuccessCount, FailureCount, ConsecutiveFailures, ConsecutiveSuccesses,
                   MedianRttMs, LastRttMs, P95RttMs, JitterMs,
                   Availability1h, Availability24h, Availability7d,
                   Score, Confidence, SampleCount, LastTestedAt, LastLayerReached,
                   PublicEgressIp, SpeedMbps
            FROM NodeHealth;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;

        var dict = new Dictionary<string, NodeHealth>(StringComparer.Ordinal);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var h = ReadNodeHealth(reader);
            dict[h.NodeId] = h;
        }

        return dict;
    }

    public async Task PruneOldSamplesAsync(TimeSpan olderThan, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        var cutoff = DateTime.UtcNow.Subtract(olderThan).ToString("o");
        const string sql = "DELETE FROM NodeHealthSample WHERE SampledAt < $Cutoff;";

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$Cutoff", cutoff);

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<int> PruneSamplesAsync(HealthRetentionOptions options, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var totalDeleted = 0;

        // 1. Delete samples older than RawSampleRetentionPeriod
        var cutoff = DateTime.UtcNow.Subtract(options.RawSampleRetentionPeriod).ToString("o");
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = (SqliteTransaction)tx;
            cmd.CommandText = "DELETE FROM NodeHealthSample WHERE SampledAt < $Cutoff;";
            cmd.Parameters.AddWithValue("$Cutoff", cutoff);
            totalDeleted += await cmd.ExecuteNonQueryAsync(ct);
        }

        // 2. Delete samples exceeding MaxSamplesPerNode
        const string excessSql = """
            DELETE FROM NodeHealthSample
            WHERE Id IN (
                SELECT Id FROM (
                    SELECT Id, ROW_NUMBER() OVER (PARTITION BY NodeId ORDER BY SampledAt DESC) as RowNum
                    FROM NodeHealthSample
                ) WHERE RowNum > $MaxSamples
            );
            """;

        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = (SqliteTransaction)tx;
            cmd.CommandText = excessSql;
            cmd.Parameters.AddWithValue("$MaxSamples", options.MaxSamplesPerNode);
            totalDeleted += await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return totalDeleted;
    }

    private static NodeHealthSample ReadSample(DbDataReader r)
    {
        return new NodeHealthSample
        {
            Id = r.GetInt64(0),
            NodeId = r.GetString(1),
            SampledAt = DateTime.Parse(r.GetString(2), null, System.Globalization.DateTimeStyles.RoundtripKind),
            LevelReached = (ProbeLevel)r.GetInt32(3),
            IsSuccess = r.GetInt32(4) == 1,
            FailureType = Enum.TryParse<ProbeFailureType>(r.GetString(5), out var ft) ? ft : ProbeFailureType.None,
            ErrorMessage = r.IsDBNull(6) ? null : r.GetString(6),
            EndpointLatencyMs = r.GetInt32(7),
            ProxyLatencyMs = r.GetInt32(8),
            HttpLatencyMs = r.GetInt32(9),
            TotalLatencyMs = r.GetInt32(10),
            CoreId = r.IsDBNull(11) ? null : r.GetString(11),
            CoreVersion = r.IsDBNull(12) ? null : r.GetString(12),
            HealthTargetId = r.IsDBNull(13) ? null : r.GetString(13),
            SessionId = r.IsDBNull(14) ? null : r.GetString(14)
        };
    }

    private static NodeHealth ReadNodeHealth(DbDataReader r)
    {
        return new NodeHealth
        {
            NodeId = r.GetString(0),
            Status = Enum.TryParse<NodeHealthStatus>(r.IsDBNull(1) ? "Unknown" : r.GetString(1), out var status) ? status : NodeHealthStatus.Unknown,
            LastSuccessAt = r.IsDBNull(2) ? null : DateTime.Parse(r.GetString(2), null, System.Globalization.DateTimeStyles.RoundtripKind),
            LastFailureAt = r.IsDBNull(3) ? null : DateTime.Parse(r.GetString(3), null, System.Globalization.DateTimeStyles.RoundtripKind),
            LastFailureReason = r.IsDBNull(4) ? null : r.GetString(4),
            LastFailureType = Enum.TryParse<ProbeFailureType>(r.IsDBNull(5) ? "None" : r.GetString(5), out var failureType) ? failureType : ProbeFailureType.None,
            SuccessCount = r.GetInt32(6),
            FailureCount = r.GetInt32(7),
            ConsecutiveFailures = r.GetInt32(8),
            ConsecutiveSuccesses = r.GetInt32(9),
            MedianRttMs = Convert.ToInt32(r.GetDouble(10)),
            LastRttMs = Convert.ToInt32(r.GetDouble(11)),
            P95RttMs = r.IsDBNull(12) ? -1 : Convert.ToInt32(r.GetDouble(12)),
            JitterMs = r.IsDBNull(13) ? -1 : Convert.ToInt32(r.GetDouble(13)),
            Availability1h = r.GetDouble(14),
            Availability24h = r.GetDouble(15),
            Availability7d = r.GetDouble(16),
            Score = Convert.ToInt32(r.GetDouble(17)),
            Confidence = r.IsDBNull(18) ? 0 : r.GetInt32(18),
            SampleCount = r.IsDBNull(19) ? 0 : r.GetInt32(19),
            LastTestedAt = r.IsDBNull(20) ? null : DateTime.Parse(r.GetString(20), null, System.Globalization.DateTimeStyles.RoundtripKind),
            LastLevelReached = (ProbeLevel)r.GetInt32(21),
            PublicEgressIp = r.IsDBNull(22) ? null : r.GetString(22),
            SpeedMbps = r.FieldCount > 23 && !r.IsDBNull(23) ? r.GetDouble(23) : 0
        };
    }
}
