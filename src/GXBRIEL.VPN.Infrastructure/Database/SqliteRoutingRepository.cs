using System.Data.Common;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Routing;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Data.Sqlite;

namespace GXBRIEL.VPN.Infrastructure.Database;

public sealed class SqliteRoutingRepository : IRoutingProfileRepository
{
    private readonly DatabaseBootstrap _bootstrap;
    private readonly ICuratedServiceStore _curatedServiceStore;

    public SqliteRoutingRepository(DatabaseBootstrap bootstrap, ICuratedServiceStore curatedServiceStore)
    {
        _bootstrap = bootstrap ?? throw new ArgumentNullException(nameof(bootstrap));
        _curatedServiceStore = curatedServiceStore ?? throw new ArgumentNullException(nameof(curatedServiceStore));
    }

    public async Task<IReadOnlyList<RoutingProfile>> GetAllProfilesAsync(CancellationToken ct = default)
    {
        await EnsureDefaultProfilesSeededAsync(ct);

        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT Id, Name, PresetType, Description, FallbackTarget, IsDefault, IsBuiltIn, UpdatedAt
            FROM RoutingProfile
            ORDER BY IsDefault DESC, Name;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var profiles = new List<RoutingProfile>();
        while (await reader.ReadAsync(ct))
        {
            profiles.Add(ReadProfile(reader));
        }

        // Load nested rules, applications, overrides, DNS settings for all profiles
        foreach (var profile in profiles)
        {
            await PopulateNestedEntitiesAsync(conn, profile, ct);
        }

        return profiles;
    }

    public async Task<RoutingProfile?> GetProfileByIdAsync(string id, CancellationToken ct = default)
    {
        await EnsureDefaultProfilesSeededAsync(ct);

        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT Id, Name, PresetType, Description, FallbackTarget, IsDefault, IsBuiltIn, UpdatedAt
            FROM RoutingProfile
            WHERE Id = @Id;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        if (await reader.ReadAsync(ct))
        {
            var profile = ReadProfile(reader);
            await PopulateNestedEntitiesAsync(conn, profile, ct);
            return profile;
        }

        return null;
    }

    public async Task<RoutingProfile> GetDefaultProfileAsync(CancellationToken ct = default)
    {
        await EnsureDefaultProfilesSeededAsync(ct);

        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT Id, Name, PresetType, Description, FallbackTarget, IsDefault, IsBuiltIn, UpdatedAt
            FROM RoutingProfile
            WHERE IsDefault = 1
            LIMIT 1;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        if (await reader.ReadAsync(ct))
        {
            var profile = ReadProfile(reader);
            await PopulateNestedEntitiesAsync(conn, profile, ct);
            return profile;
        }

        // Fallback to SmartRussia
        var smart = RoutingProfileFactory.CreateSmartRussiaProfile(_curatedServiceStore);
        await SaveProfileAsync(smart, ct);
        return smart;
    }

    public async Task SaveProfileAsync(RoutingProfile profile, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        try
        {
            // 1. Upsert Profile
            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO RoutingProfile (Id, Name, PresetType, Description, FallbackTarget, IsDefault, IsBuiltIn, UpdatedAt)
                    VALUES (@Id, @Name, @PresetType, @Description, @FallbackTarget, @IsDefault, @IsBuiltIn, @UpdatedAt)
                    ON CONFLICT(Id) DO UPDATE SET
                        Name = excluded.Name,
                        PresetType = excluded.PresetType,
                        Description = excluded.Description,
                        FallbackTarget = excluded.FallbackTarget,
                        IsDefault = excluded.IsDefault,
                        IsBuiltIn = excluded.IsBuiltIn,
                        UpdatedAt = excluded.UpdatedAt;
                    """;
                cmd.Parameters.AddWithValue("@Id", profile.Id);
                cmd.Parameters.AddWithValue("@Name", profile.Name);
                cmd.Parameters.AddWithValue("@PresetType", profile.PresetType.ToString());
                cmd.Parameters.AddWithValue("@Description", (object?)profile.Description ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@FallbackTarget", profile.FallbackTarget.ToString());
                cmd.Parameters.AddWithValue("@IsDefault", profile.IsDefault ? 1 : 0);
                cmd.Parameters.AddWithValue("@IsBuiltIn", profile.IsBuiltIn ? 1 : 0);
                cmd.Parameters.AddWithValue("@UpdatedAt", DateTime.UtcNow.ToString("O"));
                await cmd.ExecuteNonQueryAsync(ct);
            }

            // 2. Upsert DnsSettings
            if (profile.DnsSettings != null)
            {
                await using var dnsCmd = conn.CreateCommand();
                dnsCmd.Transaction = tx;
                dnsCmd.CommandText = """
                    INSERT INTO DnsRoutingSettings (ProfileId, DirectDnsServer, ProxyDnsServer, BootstrapDnsServer, EnableDnsHijack, EnableDnsLeakProtection)
                    VALUES (@ProfileId, @DirectDns, @ProxyDns, @BootstrapDns, @Hijack, @Leak)
                    ON CONFLICT(ProfileId) DO UPDATE SET
                        DirectDnsServer = excluded.DirectDnsServer,
                        ProxyDnsServer = excluded.ProxyDnsServer,
                        BootstrapDnsServer = excluded.BootstrapDnsServer,
                        EnableDnsHijack = excluded.EnableDnsHijack,
                        EnableDnsLeakProtection = excluded.EnableDnsLeakProtection;
                    """;
                dnsCmd.Parameters.AddWithValue("@ProfileId", profile.Id);
                dnsCmd.Parameters.AddWithValue("@DirectDns", profile.DnsSettings.DirectDnsServer);
                dnsCmd.Parameters.AddWithValue("@ProxyDns", profile.DnsSettings.ProxyDnsServer);
                dnsCmd.Parameters.AddWithValue("@BootstrapDns", profile.DnsSettings.BootstrapDnsServer);
                dnsCmd.Parameters.AddWithValue("@Hijack", profile.DnsSettings.EnableDnsHijack ? 1 : 0);
                dnsCmd.Parameters.AddWithValue("@Leak", profile.DnsSettings.EnableDnsLeakProtection ? 1 : 0);
                await dnsCmd.ExecuteNonQueryAsync(ct);
            }

            // 3. Sync Rules
            await using (var delCmd = conn.CreateCommand())
            {
                delCmd.Transaction = tx;
                delCmd.CommandText = "DELETE FROM RoutingRule WHERE ProfileId = @ProfileId;";
                delCmd.Parameters.AddWithValue("@ProfileId", profile.Id);
                await delCmd.ExecuteNonQueryAsync(ct);
            }

            foreach (var rule in profile.Rules)
            {
                await using var rCmd = conn.CreateCommand();
                rCmd.Transaction = tx;
                rCmd.CommandText = """
                    INSERT INTO RoutingRule (Id, ProfileId, Priority, MatchType, MatchValue, Target, Port, Protocol, ServiceGroupId, Description, IsEnabled, IsUserCustom)
                    VALUES (@Id, @ProfileId, @Priority, @MatchType, @MatchValue, @Target, @Port, @Protocol, @ServiceGroupId, @Description, @IsEnabled, @IsUserCustom);
                    """;
                rCmd.Parameters.AddWithValue("@Id", rule.Id);
                rCmd.Parameters.AddWithValue("@ProfileId", profile.Id);
                rCmd.Parameters.AddWithValue("@Priority", rule.Priority);
                rCmd.Parameters.AddWithValue("@MatchType", rule.MatchType.ToString());
                rCmd.Parameters.AddWithValue("@MatchValue", rule.MatchValue);
                rCmd.Parameters.AddWithValue("@Target", rule.Target.ToString());
                rCmd.Parameters.AddWithValue("@Port", (object?)rule.Port ?? DBNull.Value);
                rCmd.Parameters.AddWithValue("@Protocol", (object?)rule.Protocol ?? DBNull.Value);
                rCmd.Parameters.AddWithValue("@ServiceGroupId", (object?)rule.ServiceGroupId ?? DBNull.Value);
                rCmd.Parameters.AddWithValue("@Description", (object?)rule.Description ?? DBNull.Value);
                rCmd.Parameters.AddWithValue("@IsEnabled", rule.IsEnabled ? 1 : 0);
                rCmd.Parameters.AddWithValue("@IsUserCustom", rule.IsUserCustom ? 1 : 0);
                await rCmd.ExecuteNonQueryAsync(ct);
            }

            // 4. Sync Applications
            await using (var delAppCmd = conn.CreateCommand())
            {
                delAppCmd.Transaction = tx;
                delAppCmd.CommandText = "DELETE FROM RoutingApplication WHERE ProfileId = @ProfileId;";
                delAppCmd.Parameters.AddWithValue("@ProfileId", profile.Id);
                await delAppCmd.ExecuteNonQueryAsync(ct);
            }

            foreach (var app in profile.Applications)
            {
                await using var aCmd = conn.CreateCommand();
                aCmd.Transaction = tx;
                aCmd.CommandText = """
                    INSERT INTO RoutingApplication (Id, ProfileId, DisplayName, ExecutableName, ExecutablePath, Target, IsEnabled)
                    VALUES (@Id, @ProfileId, @DisplayName, @ExecutableName, @ExecutablePath, @Target, @IsEnabled);
                    """;
                aCmd.Parameters.AddWithValue("@Id", app.Id);
                aCmd.Parameters.AddWithValue("@ProfileId", profile.Id);
                aCmd.Parameters.AddWithValue("@DisplayName", app.DisplayName);
                aCmd.Parameters.AddWithValue("@ExecutableName", app.ExecutableName);
                aCmd.Parameters.AddWithValue("@ExecutablePath", (object?)app.ExecutablePath ?? DBNull.Value);
                aCmd.Parameters.AddWithValue("@Target", app.Target.ToString());
                aCmd.Parameters.AddWithValue("@IsEnabled", app.IsEnabled ? 1 : 0);
                await aCmd.ExecuteNonQueryAsync(ct);
            }

            // 5. Sync Service Overrides
            await using (var delOvrCmd = conn.CreateCommand())
            {
                delOvrCmd.Transaction = tx;
                delOvrCmd.CommandText = "DELETE FROM RoutingServiceOverride WHERE ProfileId = @ProfileId;";
                delOvrCmd.Parameters.AddWithValue("@ProfileId", profile.Id);
                await delOvrCmd.ExecuteNonQueryAsync(ct);
            }

            foreach (var ovr in profile.ServiceOverrides)
            {
                await using var oCmd = conn.CreateCommand();
                oCmd.Transaction = tx;
                oCmd.CommandText = """
                    INSERT INTO RoutingServiceOverride (Id, ProfileId, ServiceGroupId, Target, IsEnabled)
                    VALUES (@Id, @ProfileId, @ServiceGroupId, @Target, @IsEnabled);
                    """;
                oCmd.Parameters.AddWithValue("@Id", ovr.Id);
                oCmd.Parameters.AddWithValue("@ProfileId", profile.Id);
                oCmd.Parameters.AddWithValue("@ServiceGroupId", ovr.ServiceGroupId);
                oCmd.Parameters.AddWithValue("@Target", ovr.Target.ToString());
                oCmd.Parameters.AddWithValue("@IsEnabled", ovr.IsEnabled ? 1 : 0);
                await oCmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task DeleteProfileAsync(string profileId, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = "DELETE FROM RoutingProfile WHERE Id = @Id AND IsBuiltIn = 0;";
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Id", profileId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task SetDefaultProfileAsync(string profileId, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        try
        {
            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE RoutingProfile SET IsDefault = 0;";
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE RoutingProfile SET IsDefault = 1 WHERE Id = @Id;";
                cmd.Parameters.AddWithValue("@Id", profileId);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task<IReadOnlyList<RoutingRule>> GetRulesByProfileIdAsync(string profileId, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            SELECT Id, ProfileId, Priority, MatchType, MatchValue, Target, Port, Protocol, ServiceGroupId, Description, IsEnabled
            FROM RoutingRule
            WHERE ProfileId = @ProfileId
            ORDER BY Priority DESC;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@ProfileId", profileId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var list = new List<RoutingRule>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadRule(reader));
        }

        return list;
    }

    public async Task SaveRuleAsync(RoutingRule rule, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            INSERT INTO RoutingRule (Id, ProfileId, Priority, MatchType, MatchValue, Target, Port, Protocol, ServiceGroupId, Description, IsEnabled, IsUserCustom)
            VALUES (@Id, @ProfileId, @Priority, @MatchType, @MatchValue, @Target, @Port, @Protocol, @ServiceGroupId, @Description, @IsEnabled, @IsUserCustom)
            ON CONFLICT(Id) DO UPDATE SET
                Priority = excluded.Priority,
                MatchType = excluded.MatchType,
                MatchValue = excluded.MatchValue,
                Target = excluded.Target,
                Port = excluded.Port,
                Protocol = excluded.Protocol,
                ServiceGroupId = excluded.ServiceGroupId,
                Description = excluded.Description,
                IsEnabled = excluded.IsEnabled,
                IsUserCustom = excluded.IsUserCustom;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Id", rule.Id);
        cmd.Parameters.AddWithValue("@ProfileId", rule.ProfileId);
        cmd.Parameters.AddWithValue("@Priority", rule.Priority);
        cmd.Parameters.AddWithValue("@MatchType", rule.MatchType.ToString());
        cmd.Parameters.AddWithValue("@MatchValue", rule.MatchValue);
        cmd.Parameters.AddWithValue("@Target", rule.Target.ToString());
        cmd.Parameters.AddWithValue("@Port", (object?)rule.Port ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Protocol", (object?)rule.Protocol ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ServiceGroupId", (object?)rule.ServiceGroupId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Description", (object?)rule.Description ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@IsEnabled", rule.IsEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("@IsUserCustom", rule.IsUserCustom ? 1 : 0);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteRuleAsync(string ruleId, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = "DELETE FROM RoutingRule WHERE Id = @Id;";
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Id", ruleId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task SaveApplicationAsync(RoutingApplication app, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = """
            INSERT INTO RoutingApplication (Id, ProfileId, DisplayName, ExecutableName, ExecutablePath, Target, IsEnabled)
            VALUES (@Id, @ProfileId, @DisplayName, @ExecutableName, @ExecutablePath, @Target, @IsEnabled)
            ON CONFLICT(Id) DO UPDATE SET
                DisplayName = excluded.DisplayName,
                ExecutableName = excluded.ExecutableName,
                ExecutablePath = excluded.ExecutablePath,
                Target = excluded.Target,
                IsEnabled = excluded.IsEnabled;
            """;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Id", app.Id);
        cmd.Parameters.AddWithValue("@ProfileId", app.ProfileId);
        cmd.Parameters.AddWithValue("@DisplayName", app.DisplayName);
        cmd.Parameters.AddWithValue("@ExecutableName", app.ExecutableName);
        cmd.Parameters.AddWithValue("@ExecutablePath", (object?)app.ExecutablePath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Target", app.Target.ToString());
        cmd.Parameters.AddWithValue("@IsEnabled", app.IsEnabled ? 1 : 0);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteApplicationAsync(string appId, CancellationToken ct = default)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        const string sql = "DELETE FROM RoutingApplication WHERE Id = @Id;";
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@Id", appId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task EnsureDefaultProfilesSeededAsync(CancellationToken ct)
    {
        await using var conn = _bootstrap.CreateConnection();
        await conn.OpenAsync(ct);

        await using var countCmd = conn.CreateCommand();
        countCmd.CommandText = "SELECT COUNT(*) FROM RoutingProfile;";
        var count = Convert.ToInt32(await countCmd.ExecuteScalarAsync(ct));

        if (count == 0)
        {
            var smart = RoutingProfileFactory.CreateSmartRussiaProfile(_curatedServiceStore);
            var full = RoutingProfileFactory.CreateFullVpnProfile(_curatedServiceStore);
            var apps = RoutingProfileFactory.CreateSelectedAppsProfile(_curatedServiceStore);
            var adv = RoutingProfileFactory.CreateAdvancedProfile(_curatedServiceStore);

            await SaveProfileAsync(smart, ct);
            await SaveProfileAsync(full, ct);
            await SaveProfileAsync(apps, ct);
            await SaveProfileAsync(adv, ct);
        }
    }

    private static async Task PopulateNestedEntitiesAsync(SqliteConnection conn, RoutingProfile profile, CancellationToken ct)
    {
        // 1. Rules
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT Id, ProfileId, Priority, MatchType, MatchValue, Target, Port, Protocol, ServiceGroupId, Description, IsEnabled, IsUserCustom
                FROM RoutingRule
                WHERE ProfileId = @ProfileId
                ORDER BY Priority DESC;
                """;
            cmd.Parameters.AddWithValue("@ProfileId", profile.Id);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            profile.Rules.Clear();
            while (await reader.ReadAsync(ct))
            {
                profile.Rules.Add(ReadRule(reader));
            }
        }

        // 2. Applications
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT Id, ProfileId, DisplayName, ExecutableName, ExecutablePath, Target, IsEnabled
                FROM RoutingApplication
                WHERE ProfileId = @ProfileId;
                """;
            cmd.Parameters.AddWithValue("@ProfileId", profile.Id);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            profile.Applications.Clear();
            while (await reader.ReadAsync(ct))
            {
                profile.Applications.Add(new RoutingApplication
                {
                    Id = reader.GetString(0),
                    ProfileId = reader.GetString(1),
                    DisplayName = reader.GetString(2),
                    ExecutableName = reader.GetString(3),
                    ExecutablePath = reader.IsDBNull(4) ? null : reader.GetString(4),
                    Target = Enum.TryParse<RoutingTarget>(reader.GetString(5), true, out var t) ? t : RoutingTarget.Proxy,
                    IsEnabled = reader.GetInt32(6) == 1
                });
            }
        }

        // 3. Service Overrides
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT Id, ProfileId, ServiceGroupId, Target, IsEnabled
                FROM RoutingServiceOverride
                WHERE ProfileId = @ProfileId;
                """;
            cmd.Parameters.AddWithValue("@ProfileId", profile.Id);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            profile.ServiceOverrides.Clear();
            while (await reader.ReadAsync(ct))
            {
                profile.ServiceOverrides.Add(new RoutingServiceOverride
                {
                    Id = reader.GetString(0),
                    ProfileId = reader.GetString(1),
                    ServiceGroupId = reader.GetString(2),
                    Target = Enum.TryParse<RoutingTarget>(reader.GetString(3), true, out var t) ? t : RoutingTarget.Direct,
                    IsEnabled = reader.GetInt32(4) == 1
                });
            }
        }

        // 4. DNS Settings
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT ProfileId, DirectDnsServer, ProxyDnsServer, BootstrapDnsServer, EnableDnsHijack, EnableDnsLeakProtection
                FROM DnsRoutingSettings
                WHERE ProfileId = @ProfileId;
                """;
            cmd.Parameters.AddWithValue("@ProfileId", profile.Id);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                profile.DnsSettings = new DnsRoutingSettings
                {
                    ProfileId = reader.GetString(0),
                    DirectDnsServer = reader.GetString(1),
                    ProxyDnsServer = reader.GetString(2),
                    BootstrapDnsServer = reader.GetString(3),
                    EnableDnsHijack = reader.GetInt32(4) == 1,
                    EnableDnsLeakProtection = reader.GetInt32(5) == 1
                };
            }
        }
    }

    private static RoutingProfile ReadProfile(DbDataReader r)
    {
        return new RoutingProfile
        {
            Id = r.GetString(0),
            Name = r.GetString(1),
            PresetType = Enum.TryParse<RoutingPresetType>(r.GetString(2), true, out var pt) ? pt : RoutingPresetType.SmartRussia,
            Description = r.IsDBNull(3) ? string.Empty : r.GetString(3),
            FallbackTarget = Enum.TryParse<RoutingTarget>(r.GetString(4), true, out var fb) ? fb : RoutingTarget.Proxy,
            IsDefault = r.GetInt32(5) == 1,
            IsBuiltIn = r.GetInt32(6) == 1,
            UpdatedAt = DateTime.Parse(r.GetString(7))
        };
    }

    private static RoutingRule ReadRule(DbDataReader r)
    {
        return new RoutingRule
        {
            Id = r.GetString(0),
            ProfileId = r.GetString(1),
            Priority = r.GetInt32(2),
            MatchType = Enum.TryParse<RoutingMatchType>(r.GetString(3), true, out var mt) ? mt : RoutingMatchType.DomainSuffix,
            MatchValue = r.GetString(4),
            Target = Enum.TryParse<RoutingTarget>(r.GetString(5), true, out var t) ? t : RoutingTarget.Direct,
            Port = r.IsDBNull(6) ? null : r.GetString(6),
            Protocol = r.IsDBNull(7) ? null : r.GetString(7),
            ServiceGroupId = r.IsDBNull(8) ? null : r.GetString(8),
            Description = r.IsDBNull(9) ? null : r.GetString(9),
            IsEnabled = r.GetInt32(10) == 1,
            IsUserCustom = r.FieldCount > 11 && !r.IsDBNull(11) && r.GetInt32(11) == 1
        };
    }
}
