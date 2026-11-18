using System.Data.Common;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Data.Sqlite;

namespace GXBRIEL.VPN.Infrastructure.Database;

public sealed class SqliteQuarantineRepository : INodeQuarantineRepository
{
    private readonly DatabaseBootstrap _bootstrap;

    public SqliteQuarantineRepository(DatabaseBootstrap bootstrap)
    {
        _bootstrap = bootstrap ?? throw new ArgumentNullException(nameof(bootstrap));
    }

    public async Task<NodeQuarantine?> GetActiveQuarantineAsync(string nodeId, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT Id, NodeId, FailureType, Reason, StartedAt, ExpiresAt, FailureCount, IsActive
            FROM NodeQuarantine
            WHERE NodeId = @NodeId AND IsActive = 1 AND ExpiresAt > @Now
            ORDER BY StartedAt DESC
            LIMIT 1;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@NodeId", nodeId);
        cmd.Parameters.AddWithValue("@Now", DateTime.UtcNow.ToString("O"));
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        if (await reader.ReadAsync(ct))
        {
            return ReadQuarantine(reader);
        }

        return null;
    }

    public async Task<IReadOnlyList<NodeQuarantine>> GetActiveQuarantinesAsync(CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT Id, NodeId, FailureType, Reason, StartedAt, ExpiresAt, FailureCount, IsActive
            FROM NodeQuarantine
            WHERE IsActive = 1 AND ExpiresAt > @Now
            ORDER BY StartedAt DESC;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Now", DateTime.UtcNow.ToString("O"));
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var list = new List<NodeQuarantine>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadQuarantine(reader));
        }

        return list;
    }

    public async Task SaveQuarantineAsync(NodeQuarantine q, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            INSERT INTO NodeQuarantine (Id, NodeId, FailureType, Reason, StartedAt, ExpiresAt, FailureCount, IsActive)
            VALUES (@Id, @NodeId, @FailureType, @Reason, @StartedAt, @ExpiresAt, @FailureCount, @IsActive)
            ON CONFLICT(Id) DO UPDATE SET
                FailureType = excluded.FailureType,
                Reason = excluded.Reason,
                StartedAt = excluded.StartedAt,
                ExpiresAt = excluded.ExpiresAt,
                FailureCount = excluded.FailureCount,
                IsActive = excluded.IsActive;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Id", q.Id);
        cmd.Parameters.AddWithValue("@NodeId", q.NodeId);
        cmd.Parameters.AddWithValue("@FailureType", q.FailureType.ToString());
        cmd.Parameters.AddWithValue("@Reason", q.Reason);
        cmd.Parameters.AddWithValue("@StartedAt", q.StartedAt.ToString("O"));
        cmd.Parameters.AddWithValue("@ExpiresAt", q.ExpiresAt.ToString("O"));
        cmd.Parameters.AddWithValue("@FailureCount", q.FailureCount);
        cmd.Parameters.AddWithValue("@IsActive", q.IsActive ? 1 : 0);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeactivateQuarantineAsync(string nodeId, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = "UPDATE NodeQuarantine SET IsActive = 0 WHERE NodeId = @NodeId;";
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@NodeId", nodeId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<int> PruneExpiredQuarantinesAsync(DateTime cutoff, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = "DELETE FROM NodeQuarantine WHERE ExpiresAt < @Cutoff;";
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Cutoff", cutoff.ToString("O"));
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    private static NodeQuarantine ReadQuarantine(DbDataReader r)
    {
        return new NodeQuarantine
        {
            Id = r.GetString(0),
            NodeId = r.GetString(1),
            FailureType = Enum.TryParse<ProbeFailureType>(r.GetString(2), true, out var ft) ? ft : ProbeFailureType.Unknown,
            Reason = r.GetString(3),
            StartedAt = DateTime.Parse(r.GetString(4)),
            ExpiresAt = DateTime.Parse(r.GetString(5)),
            FailureCount = r.GetInt32(6),
            IsActive = r.GetInt32(7) == 1
        };
    }
}
