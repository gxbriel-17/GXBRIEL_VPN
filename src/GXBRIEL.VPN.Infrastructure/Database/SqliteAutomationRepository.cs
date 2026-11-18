using System.Text.Json;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Data.Sqlite;

namespace GXBRIEL.VPN.Infrastructure.Database;

public sealed class SqliteAutomationRepository : IAutomationSettingsRepository, IAutomationEventRepository
{
    private readonly DatabaseBootstrap _bootstrap;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public SqliteAutomationRepository(DatabaseBootstrap bootstrap)
    {
        _bootstrap = bootstrap ?? throw new ArgumentNullException(nameof(bootstrap));
    }

    public async Task<AutomationSettings> GetSettingsAsync(CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = "SELECT SettingsJson FROM AutomationSettings WHERE Id = 'singleton';";
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        var result = await cmd.ExecuteScalarAsync(ct);

        if (result is string json && !string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var settings = JsonSerializer.Deserialize<AutomationSettings>(json);
                if (settings != null)
                {
                    settings.Normalize();
                    return settings;
                }
            }
            catch { }
        }

        var defaultSettings = new AutomationSettings();
        await SaveSettingsAsync(defaultSettings, ct);
        return defaultSettings;
    }

    public async Task SaveSettingsAsync(AutomationSettings settings, CancellationToken ct = default)
    {
        settings.Normalize();
        settings.UpdatedAt = DateTime.UtcNow;
        var json = JsonSerializer.Serialize(settings, JsonOpts);

        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            INSERT INTO AutomationSettings (Id, SettingsJson, UpdatedAt)
            VALUES ('singleton', @Json, @UpdatedAt)
            ON CONFLICT(Id) DO UPDATE SET
                SettingsJson = excluded.SettingsJson,
                UpdatedAt = excluded.UpdatedAt;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Json", json);
        cmd.Parameters.AddWithValue("@UpdatedAt", settings.UpdatedAt.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task RecordEventAsync(AutomationEvent ev, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            INSERT INTO AutomationEvent (Timestamp, EventType, NodeId, Message, Detail)
            VALUES (@Timestamp, @EventType, @NodeId, @Message, @Detail);
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Timestamp", ev.Timestamp.ToString("O"));
        cmd.Parameters.AddWithValue("@EventType", ev.EventType.ToString());
        cmd.Parameters.AddWithValue("@NodeId", (object?)ev.NodeId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Message", ev.Message);
        cmd.Parameters.AddWithValue("@Detail", (object?)ev.Detail ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
