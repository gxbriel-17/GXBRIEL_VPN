using System.Data.Common;
using System.Text.Json;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Data.Sqlite;

namespace GXBRIEL.VPN.Infrastructure.Database;

public sealed class SqliteCorePackageRepository : ICorePackageRepository
{
    private readonly DatabaseBootstrap _bootstrap;

    public SqliteCorePackageRepository(DatabaseBootstrap bootstrap)
    {
        _bootstrap = bootstrap ?? throw new ArgumentNullException(nameof(bootstrap));
    }

    public async Task SavePackageAsync(CorePackageMetadata m, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            INSERT INTO CorePackage (
                CoreId, DisplayName, Category, ReleaseChannel, IsPinned, PinnedVersion,
                CurrentVersion, KnownGoodVersion, CandidateVersion, InstallStatus,
                LastUpdateCheckAt, UpdatedAt
            )
            VALUES (
                @CoreId, @DisplayName, @Category, @ReleaseChannel, @IsPinned, @PinnedVersion,
                @CurrentVersion, @KnownGoodVersion, @CandidateVersion, @InstallStatus,
                @LastUpdateCheckAt, @UpdatedAt
            )
            ON CONFLICT(CoreId) DO UPDATE SET
                DisplayName = excluded.DisplayName,
                Category = excluded.Category,
                ReleaseChannel = excluded.ReleaseChannel,
                IsPinned = excluded.IsPinned,
                PinnedVersion = excluded.PinnedVersion,
                CurrentVersion = excluded.CurrentVersion,
                KnownGoodVersion = excluded.KnownGoodVersion,
                CandidateVersion = excluded.CandidateVersion,
                InstallStatus = excluded.InstallStatus,
                LastUpdateCheckAt = excluded.LastUpdateCheckAt,
                UpdatedAt = excluded.UpdatedAt;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@CoreId", m.CoreId);
        cmd.Parameters.AddWithValue("@DisplayName", m.DisplayName);
        cmd.Parameters.AddWithValue("@Category", "Universal");
        cmd.Parameters.AddWithValue("@ReleaseChannel", m.ReleaseChannel.ToString());
        cmd.Parameters.AddWithValue("@IsPinned", m.IsPinned ? 1 : 0);
        cmd.Parameters.AddWithValue("@PinnedVersion", (object?)m.PinnedVersion ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@CurrentVersion", (object?)m.CurrentVersion ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@KnownGoodVersion", (object?)m.KnownGoodVersion ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@CandidateVersion", (object?)m.CandidateVersion ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@InstallStatus", m.State.ToString());
        cmd.Parameters.AddWithValue("@LastUpdateCheckAt", m.LastUpdateCheckAt.HasValue ? m.LastUpdateCheckAt.Value.ToString("O") : DBNull.Value);
        cmd.Parameters.AddWithValue("@UpdatedAt", DateTime.UtcNow.ToString("O"));

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<CorePackageMetadata?> GetPackageAsync(string coreId, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT CoreId, DisplayName, ReleaseChannel, IsPinned, PinnedVersion,
                   CurrentVersion, KnownGoodVersion, CandidateVersion, InstallStatus,
                   LastUpdateCheckAt, UpdatedAt
            FROM CorePackage
            WHERE CoreId = @CoreId;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@CoreId", coreId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        if (await reader.ReadAsync(ct))
        {
            return ReadPackage(reader);
        }

        return null;
    }

    public async Task<IReadOnlyList<CorePackageMetadata>> GetAllPackagesAsync(CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT CoreId, DisplayName, ReleaseChannel, IsPinned, PinnedVersion,
                   CurrentVersion, KnownGoodVersion, CandidateVersion, InstallStatus,
                   LastUpdateCheckAt, UpdatedAt
            FROM CorePackage
            ORDER BY CoreId ASC;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var list = new List<CorePackageMetadata>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadPackage(reader));
        }

        return list;
    }

    public async Task SaveInstalledVersionAsync(string coreId, string version, string executablePath, bool selfTestPassed, string? selfTestOutput, bool isKnownGood, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            INSERT INTO CoreInstalledVersion (CoreId, Version, ExecutablePath, InstalledAt, SelfTestPassed, SelfTestOutput, IsKnownGood)
            VALUES (@CoreId, @Version, @ExecutablePath, @InstalledAt, @SelfTestPassed, @SelfTestOutput, @IsKnownGood)
            ON CONFLICT(CoreId, Version) DO UPDATE SET
                ExecutablePath = excluded.ExecutablePath,
                InstalledAt = excluded.InstalledAt,
                SelfTestPassed = excluded.SelfTestPassed,
                SelfTestOutput = excluded.SelfTestOutput,
                IsKnownGood = excluded.IsKnownGood;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@CoreId", coreId);
        cmd.Parameters.AddWithValue("@Version", version);
        cmd.Parameters.AddWithValue("@ExecutablePath", executablePath);
        cmd.Parameters.AddWithValue("@InstalledAt", DateTime.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("@SelfTestPassed", selfTestPassed ? 1 : 0);
        cmd.Parameters.AddWithValue("@SelfTestOutput", (object?)selfTestOutput ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@IsKnownGood", isKnownGood ? 1 : 0);

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<string>> GetInstalledVersionsAsync(string coreId, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = "SELECT Version FROM CoreInstalledVersion WHERE CoreId = @CoreId ORDER BY InstalledAt DESC;";
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@CoreId", coreId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var list = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(reader.GetString(0));
        }

        return list;
    }

    public async Task SaveEventAsync(CorePackageEvent evt, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            INSERT INTO CoreUpdateEvent (Timestamp, CoreId, EventType, FromVersion, ToVersion, Status, Message, Detail)
            VALUES (@Timestamp, @CoreId, @EventType, @FromVersion, @ToVersion, @Status, @Message, @Detail);
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Timestamp", evt.OccurredAt.ToString("O"));
        cmd.Parameters.AddWithValue("@CoreId", evt.CoreId);
        cmd.Parameters.AddWithValue("@EventType", evt.EventType.ToString());
        cmd.Parameters.AddWithValue("@FromVersion", (object?)evt.Version ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ToVersion", DBNull.Value);
        cmd.Parameters.AddWithValue("@Status", "Success");
        cmd.Parameters.AddWithValue("@Message", evt.Message);
        cmd.Parameters.AddWithValue("@Detail", DBNull.Value);

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<CorePackageEvent>> GetEventsAsync(string? coreId = null, int limit = 50, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        var sql = string.IsNullOrEmpty(coreId)
            ? "SELECT Timestamp, CoreId, EventType, FromVersion, Message FROM CoreUpdateEvent ORDER BY Timestamp DESC LIMIT @Limit;"
            : "SELECT Timestamp, CoreId, EventType, FromVersion, Message FROM CoreUpdateEvent WHERE CoreId = @CoreId ORDER BY Timestamp DESC LIMIT @Limit;";

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Limit", limit);
        if (!string.IsNullOrEmpty(coreId))
        {
            cmd.Parameters.AddWithValue("@CoreId", coreId);
        }

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<CorePackageEvent>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(new CorePackageEvent
            {
                OccurredAt = DateTime.Parse(reader.GetString(0)),
                CoreId = reader.GetString(1),
                EventType = Enum.TryParse<CorePackageEventType>(reader.GetString(2), true, out var et) ? et : CorePackageEventType.CandidateValidated,
                Version = reader.IsDBNull(3) ? null : reader.GetString(3),
                Message = reader.GetString(4)
            });
        }

        return list;
    }

    public async Task SaveResourcePackageAsync(ResourcePackage pkg, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            INSERT INTO ResourcePackage (ResourceId, DisplayName, Type, CurrentVersion, KnownGoodVersion, CandidateVersion, FilePath, Hash, Provenance, UpdatedAt)
            VALUES (@ResourceId, @DisplayName, @Type, @CurrentVersion, @KnownGoodVersion, @CandidateVersion, @FilePath, @Hash, @Provenance, @UpdatedAt)
            ON CONFLICT(ResourceId) DO UPDATE SET
                DisplayName = excluded.DisplayName,
                Type = excluded.Type,
                CurrentVersion = excluded.CurrentVersion,
                KnownGoodVersion = excluded.KnownGoodVersion,
                CandidateVersion = excluded.CandidateVersion,
                FilePath = excluded.FilePath,
                Hash = excluded.Hash,
                Provenance = excluded.Provenance,
                UpdatedAt = excluded.UpdatedAt;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@ResourceId", pkg.Id);
        cmd.Parameters.AddWithValue("@DisplayName", pkg.Id);
        cmd.Parameters.AddWithValue("@Type", "RoutingData");
        cmd.Parameters.AddWithValue("@CurrentVersion", (object?)pkg.Version ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@KnownGoodVersion", DBNull.Value);
        cmd.Parameters.AddWithValue("@CandidateVersion", DBNull.Value);
        cmd.Parameters.AddWithValue("@FilePath", pkg.Source);
        cmd.Parameters.AddWithValue("@Hash", (object?)pkg.Hash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Provenance", pkg.Provenance);
        cmd.Parameters.AddWithValue("@UpdatedAt", DateTime.UtcNow.ToString("O"));

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<ResourcePackage>> GetResourcePackagesAsync(CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = "SELECT ResourceId, CurrentVersion, Provenance, FilePath, Hash, UpdatedAt FROM ResourcePackage ORDER BY ResourceId ASC;";
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var list = new List<ResourcePackage>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(new ResourcePackage
            {
                Id = reader.GetString(0),
                Version = reader.IsDBNull(1) ? "" : reader.GetString(1),
                Provenance = reader.IsDBNull(2) ? "" : reader.GetString(2),
                Source = reader.IsDBNull(3) ? "" : reader.GetString(3),
                Hash = reader.IsDBNull(4) ? null : reader.GetString(4),
                UpdatedAt = DateTime.Parse(reader.GetString(5)),
                State = CoreInstallState.Current
            });
        }

        return list;
    }

    private static CorePackageMetadata ReadPackage(DbDataReader r)
    {
        return new CorePackageMetadata
        {
            CoreId = r.GetString(0),
            DisplayName = r.GetString(1),
            ReleaseChannel = Enum.TryParse<ReleaseChannel>(r.GetString(2), true, out var rc) ? rc : ReleaseChannel.Stable,
            IsPinned = r.GetInt32(3) == 1,
            PinnedVersion = r.IsDBNull(4) ? null : r.GetString(4),
            CurrentVersion = r.IsDBNull(5) ? null : r.GetString(5),
            KnownGoodVersion = r.IsDBNull(6) ? null : r.GetString(6),
            CandidateVersion = r.IsDBNull(7) ? null : r.GetString(7),
            State = Enum.TryParse<CoreInstallState>(r.GetString(8), true, out var st) ? st : CoreInstallState.NotInstalled,
            LastUpdateCheckAt = r.IsDBNull(9) ? null : DateTime.Parse(r.GetString(9)),
            UpdatedAt = DateTime.Parse(r.GetString(10))
        };
    }
}
