using System.Data.Common;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using Microsoft.Data.Sqlite;

namespace GXBRIEL.VPN.Infrastructure.Database;

public sealed class SqliteActiveConnectionEventRepository : IActiveConnectionEventRepository
{
    private readonly DatabaseBootstrap _bootstrap;

    public SqliteActiveConnectionEventRepository(DatabaseBootstrap bootstrap)
    {
        _bootstrap = bootstrap;
    }

    public async Task AddEventAsync(ActiveConnectionEvent ev, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            INSERT INTO ActiveConnectionEvent (
                Timestamp, EventType, FromNodeId, ToNodeId, CoreId, Reason, FailureType, DurationMs
            ) VALUES (
                $Timestamp, $EventType, $FromNodeId, $ToNodeId, $CoreId, $Reason, $FailureType, $DurationMs
            );
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$Timestamp", ev.Timestamp.ToString("o"));
        cmd.Parameters.AddWithValue("$EventType", ev.EventType.ToString());
        cmd.Parameters.AddWithValue("$FromNodeId", (object?)ev.FromNodeId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ToNodeId", (object?)ev.ToNodeId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$CoreId", (object?)ev.CoreId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$Reason", (object?)ev.Reason ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$FailureType", ev.FailureType.ToString());
        cmd.Parameters.AddWithValue("$DurationMs", ev.DurationMs);

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<ActiveConnectionEvent>> GetRecentEventsAsync(int limit = 50, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT Id, Timestamp, EventType, FromNodeId, ToNodeId, CoreId, Reason, FailureType, DurationMs
            FROM ActiveConnectionEvent
            ORDER BY Timestamp DESC
            LIMIT $Limit;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$Limit", limit);

        var list = new List<ActiveConnectionEvent>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new ActiveConnectionEvent
            {
                Id = reader.GetInt64(0),
                Timestamp = DateTime.Parse(reader.GetString(1)),
                EventType = Enum.TryParse<ActiveConnectionEventType>(reader.GetString(2), out var et) ? et : ActiveConnectionEventType.StateChanged,
                FromNodeId = reader.IsDBNull(3) ? null : reader.GetString(3),
                ToNodeId = reader.IsDBNull(4) ? null : reader.GetString(4),
                CoreId = reader.IsDBNull(5) ? null : reader.GetString(5),
                Reason = reader.IsDBNull(6) ? null : reader.GetString(6),
                FailureType = Enum.TryParse<ProbeFailureType>(reader.GetString(7), out var ft) ? ft : ProbeFailureType.None,
                DurationMs = reader.GetInt32(8)
            });
        }

        return list;
    }
}
