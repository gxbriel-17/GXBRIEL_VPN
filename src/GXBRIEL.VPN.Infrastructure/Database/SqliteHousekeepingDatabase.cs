using System.Text.Json;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Data.Sqlite;

namespace GXBRIEL.VPN.Infrastructure.Database;

public sealed class SqliteHousekeepingDatabase : IHousekeepingDatabase
{
    private readonly DatabaseBootstrap _bootstrap;

    public SqliteHousekeepingDatabase(DatabaseBootstrap bootstrap)
    {
        _bootstrap = bootstrap ?? throw new ArgumentNullException(nameof(bootstrap));
    }

    public async Task<HousekeepingDbPreview> GetPreviewCountsAsync(DateTime? orphanCutoff, DateTime sampleCutoff, DateTime eventCutoff, CancellationToken ct = default)
    {
        var preview = new HousekeepingDbPreview();

        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        // 1. Identify Orphan Nodes
        if (orphanCutoff.HasValue)
        {
            const string sqlOrphans = """
                SELECT Id,
                       CASE WHEN CustomRemark IS NOT NULL AND CustomRemark != '' THEN CustomRemark ELSE Remark END as DisplayName,
                       OrphanedAt
                FROM ProxyNode
                WHERE Id NOT IN (SELECT NodeId FROM SubscriptionNodeSource)
                  AND IsManual = 0
                  AND IsFavorite = 0
                  AND OrphanedAt IS NOT NULL
                  AND OrphanedAt <= @Cutoff;
                """;

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sqlOrphans;
            cmd.Parameters.AddWithValue("@Cutoff", orphanCutoff.Value.ToString("O"));
            await using var reader = await cmd.ExecuteReaderAsync(ct);

            while (await reader.ReadAsync(ct))
            {
                var id = reader.GetString(0);
                var name = reader.GetString(1);
                var orphanedStr = reader.GetString(2);
                preview.OrphanNodes.Add((id, name, orphanedStr));
            }
        }

        // 2. Expired Samples
        await using (var sampleCmd = conn.CreateCommand())
        {
            sampleCmd.CommandText = "SELECT COUNT(*) FROM NodeHealthSample WHERE SampledAt < @Cutoff;";
            sampleCmd.Parameters.AddWithValue("@Cutoff", sampleCutoff.ToString("O"));
            preview.ExpiredHealthSamplesCount = Convert.ToInt32(await sampleCmd.ExecuteScalarAsync(ct));
        }

        // 3. Expired Events
        await using (var eventCmd = conn.CreateCommand())
        {
            eventCmd.CommandText = "SELECT COUNT(*) FROM ActiveConnectionEvent WHERE Timestamp < @Cutoff;";
            eventCmd.Parameters.AddWithValue("@Cutoff", eventCutoff.ToString("O"));
            preview.ExpiredEventsCount = Convert.ToInt32(await eventCmd.ExecuteScalarAsync(ct));
        }

        return preview;
    }

    public async Task ExecuteDatabaseCleanupAsync(
        IReadOnlyList<string> orphanNodeIds,
        DateTime sampleCutoff,
        DateTime eventCutoff,
        DateTime quarantineCutoff,
        HousekeepingExecutionResult result,
        CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        try
        {
            // 1. Delete orphan nodes
            if (orphanNodeIds.Count > 0)
            {
                foreach (var nodeId in orphanNodeIds)
                {
                    await using var delCmd = conn.CreateCommand();
                    delCmd.Transaction = tx;
                    delCmd.CommandText = "DELETE FROM ProxyNode WHERE Id = @Id AND IsManual = 0 AND IsFavorite = 0;";
                    delCmd.Parameters.AddWithValue("@Id", nodeId);
                    var count = await delCmd.ExecuteNonQueryAsync(ct);
                    result.DeletedNodesCount += count;
                }
            }

            // 2. Prune samples
            await using (var delSamplesCmd = conn.CreateCommand())
            {
                delSamplesCmd.Transaction = tx;
                delSamplesCmd.CommandText = "DELETE FROM NodeHealthSample WHERE SampledAt < @Cutoff;";
                delSamplesCmd.Parameters.AddWithValue("@Cutoff", sampleCutoff.ToString("O"));
                result.DeletedSamplesCount = await delSamplesCmd.ExecuteNonQueryAsync(ct);
            }

            // 3. Prune events
            await using (var delEventsCmd = conn.CreateCommand())
            {
                delEventsCmd.Transaction = tx;
                delEventsCmd.CommandText = "DELETE FROM ActiveConnectionEvent WHERE Timestamp < @Cutoff;";
                delEventsCmd.Parameters.AddWithValue("@Cutoff", eventCutoff.ToString("O"));
                result.DeletedEventsCount = await delEventsCmd.ExecuteNonQueryAsync(ct);
            }

            // 4. Prune quarantines
            await using (var delQuarCmd = conn.CreateCommand())
            {
                delQuarCmd.Transaction = tx;
                delQuarCmd.CommandText = "DELETE FROM NodeQuarantine WHERE ExpiresAt < @Cutoff AND IsActive = 0;";
                delQuarCmd.Parameters.AddWithValue("@Cutoff", quarantineCutoff.ToString("O"));
                await delQuarCmd.ExecuteNonQueryAsync(ct);
            }

            // 5. Update Housekeeping state
            var summaryJson = JsonSerializer.Serialize(result);
            await using (var stateCmd = conn.CreateCommand())
            {
                stateCmd.Transaction = tx;
                stateCmd.CommandText = """
                    INSERT INTO HousekeepingState (Id, LastRunAt, LastRunStatus, LastRunSummaryJson)
                    VALUES ('singleton', @LastRunAt, 'Success', @SummaryJson)
                    ON CONFLICT(Id) DO UPDATE SET
                        LastRunAt = excluded.LastRunAt,
                        LastRunStatus = excluded.LastRunStatus,
                        LastRunSummaryJson = excluded.LastRunSummaryJson;
                    """;
                stateCmd.Parameters.AddWithValue("@LastRunAt", DateTime.UtcNow.ToString("O"));
                stateCmd.Parameters.AddWithValue("@SummaryJson", summaryJson);
                await stateCmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }

        try
        {
            await using var vacuumCmd = conn.CreateCommand();
            vacuumCmd.CommandText = "PRAGMA optimize; VACUUM;";
            await vacuumCmd.ExecuteNonQueryAsync(ct);
        }
        catch
        {
            // Best-effort database compaction
        }
    }
}
