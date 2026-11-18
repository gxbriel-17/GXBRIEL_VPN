using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Data.Sqlite;

namespace GXBRIEL.VPN.Infrastructure.Database;

public sealed class SqliteDesiredStateRepository : IDesiredStateService
{
    private readonly DatabaseBootstrap _bootstrap;

    public SqliteDesiredStateRepository(DatabaseBootstrap bootstrap)
    {
        _bootstrap = bootstrap;
    }

    public async Task<DesiredState> GetDesiredStateAsync(CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT DesiredVpnState, DesiredConnectionMode, AutoEnabled,
                   SelectedRoutingPreset, LastKnownWorkingNodeId, StartWithWindows,
                   StartMinimizedToTray, UpdatedAt, ActiveNodeId
            FROM DesiredState
            LIMIT 1;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
        {
            return new DesiredState
            {
                DesiredVpnState = !reader.IsDBNull(0) && Enum.TryParse<ConnectionState>(reader.GetString(0), out var vs) ? vs : ConnectionState.Disconnected,
                DesiredConnectionMode = !reader.IsDBNull(1) && Enum.TryParse<ConnectionMode>(reader.GetString(1), out var cm) ? cm : ConnectionMode.SystemProxy,
                AutoEnabled = reader.IsDBNull(2) || reader.GetInt32(2) == 1,
                SelectedRoutingPreset = reader.IsDBNull(3) ? null : reader.GetString(3),
                LastKnownWorkingNodeId = reader.IsDBNull(4) ? null : reader.GetString(4),
                StartWithWindows = !reader.IsDBNull(5) && reader.GetInt32(5) == 1,
                StartMinimizedToTray = reader.IsDBNull(6) || reader.GetInt32(6) == 1,
                UpdatedAt = !reader.IsDBNull(7) && DateTime.TryParse(reader.GetString(7), out var dt) ? dt : DateTime.UtcNow,
                ActiveNodeId = reader.IsDBNull(8) ? null : reader.GetString(8)
            };
        }

        return new DesiredState();
    }

    public async Task SaveDesiredStateAsync(DesiredState state, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            INSERT INTO DesiredState (
                Id, SavedAt, DesiredVpnState, DesiredConnectionMode, AutoEnabled,
                SelectedRoutingPreset, LastKnownWorkingNodeId, ActiveNodeId, StartWithWindows,
                StartMinimizedToTray, UpdatedAt
            ) VALUES (
                'singleton', datetime('now'), $DesiredVpnState, $DesiredConnectionMode, $AutoEnabled,
                $SelectedRoutingPreset, $LastKnownWorkingNodeId, $ActiveNodeId, $StartWithWindows,
                $StartMinimizedToTray, $UpdatedAt
            )
            ON CONFLICT(Id) DO UPDATE SET
                DesiredVpnState = excluded.DesiredVpnState,
                DesiredConnectionMode = excluded.DesiredConnectionMode,
                AutoEnabled = excluded.AutoEnabled,
                SelectedRoutingPreset = excluded.SelectedRoutingPreset,
                LastKnownWorkingNodeId = excluded.LastKnownWorkingNodeId,
                ActiveNodeId = excluded.ActiveNodeId,
                StartWithWindows = excluded.StartWithWindows,
                StartMinimizedToTray = excluded.StartMinimizedToTray,
                UpdatedAt = excluded.UpdatedAt;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$DesiredVpnState", state.DesiredVpnState.ToString());
        cmd.Parameters.AddWithValue("$DesiredConnectionMode", state.DesiredConnectionMode.ToString());
        cmd.Parameters.AddWithValue("$AutoEnabled", state.AutoEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$SelectedRoutingPreset", (object?)state.SelectedRoutingPreset ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$LastKnownWorkingNodeId", (object?)state.LastKnownWorkingNodeId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ActiveNodeId", (object?)state.ActiveNodeId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$StartWithWindows", state.StartWithWindows ? 1 : 0);
        cmd.Parameters.AddWithValue("$StartMinimizedToTray", state.StartMinimizedToTray ? 1 : 0);
        cmd.Parameters.AddWithValue("$UpdatedAt", DateTime.UtcNow.ToString("o"));

        await cmd.ExecuteNonQueryAsync(ct);
    }
}
