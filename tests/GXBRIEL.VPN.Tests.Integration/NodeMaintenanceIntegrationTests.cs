using GXBRIEL.VPN.Infrastructure.Database;
using Microsoft.Data.Sqlite;

namespace GXBRIEL.VPN.Tests.Integration;

public class NodeMaintenanceIntegrationTests : IAsyncDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"gx-maintenance-{Guid.NewGuid():N}.db");
    private readonly DatabaseBootstrap _bootstrap;

    public NodeMaintenanceIntegrationTests()
    {
        _bootstrap = new DatabaseBootstrap(_path);
        _bootstrap.InitializeAsync().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task DeletesNodeAndQuarantineWithoutLeavingOrphans()
    {
        await ExecuteAsync("""
            INSERT INTO ProxyNode (Id, Protocol, Address, Port, FingerprintHash, CreatedAt, UpdatedAt)
            VALUES ('remove', 'Vless', '192.0.2.1', 443, 'hash-remove', '2026-01-01', '2026-01-01');
            INSERT INTO ProxyNode (Id, Protocol, Address, Port, FingerprintHash, CreatedAt, UpdatedAt)
            VALUES ('keep', 'Vless', '192.0.2.2', 443, 'hash-keep', '2026-01-01', '2026-01-01');
            INSERT INTO NodeQuarantine (Id, NodeId, FailureType, Reason, StartedAt, ExpiresAt, FailureCount, IsActive)
            VALUES ('q', 'remove', 1, 'test', '2026-01-01', '2026-12-31', 1, 1);
            """);

        await new SqliteNodeMaintenance(_bootstrap).DeleteNodesAsync(["remove", "remove", "", "missing"]);

        Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM ProxyNode WHERE Id = 'keep';"));
        Assert.Equal(0L, await ScalarAsync("SELECT COUNT(*) FROM ProxyNode WHERE Id = 'remove';"));
        Assert.Equal(0L, await ScalarAsync("SELECT COUNT(*) FROM NodeQuarantine;"));
    }

    [Fact]
    public async Task FailureInLaterChunkRollsBackAllDeletions()
    {
        var ids = Enumerable.Range(0, 105).Select(i => $"node-{i}").ToArray();
        foreach (var id in ids)
            await ExecuteAsync($"INSERT INTO ProxyNode (Id, Protocol, Address, Port, FingerprintHash, CreatedAt, UpdatedAt) VALUES ('{id}', 'Vless', '192.0.2.1', 443, '{id}', '2026-01-01', '2026-01-01');");
        await ExecuteAsync("""
            CREATE TRIGGER prevent_delete BEFORE DELETE ON ProxyNode
            WHEN OLD.Id = 'node-104'
            BEGIN SELECT RAISE(ABORT, 'simulated disk/write failure'); END;
            """);

        await Assert.ThrowsAsync<SqliteException>(() => new SqliteNodeMaintenance(_bootstrap).DeleteNodesAsync(ids));

        Assert.Equal(105L, await ScalarAsync("SELECT COUNT(*) FROM ProxyNode;"));
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<long> ScalarAsync(string sql)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    public async ValueTask DisposeAsync()
    {
        await _bootstrap.DisposeAsync();
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }
}
