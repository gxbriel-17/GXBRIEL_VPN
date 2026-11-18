namespace GXBRIEL.VPN.Infrastructure.Database;

public sealed class SqliteNodeMaintenance(DatabaseBootstrap bootstrap)
{
    public async Task DeleteNodesAsync(IEnumerable<string> nodeIds, CancellationToken ct = default)
    {
        var ids = nodeIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0) return;

        await using var conn = bootstrap.CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx = conn.BeginTransaction();

        foreach (var chunk in ids.Chunk(100))
        {
            var parameters = chunk.Select((_, i) => $"@id{i}").ToArray();
            var inClause = string.Join(",", parameters);
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"""
                DELETE FROM SubscriptionNodeSource WHERE NodeId IN ({inClause});
                DELETE FROM NodeHealthSample WHERE NodeId IN ({inClause});
                DELETE FROM NodeHealth WHERE NodeId IN ({inClause});
                DELETE FROM NodeQuarantine WHERE NodeId IN ({inClause});
                DELETE FROM ProxyNode WHERE Id IN ({inClause});
                """;
            for (var i = 0; i < chunk.Length; i++)
                cmd.Parameters.AddWithValue(parameters[i], chunk[i]);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }
}
