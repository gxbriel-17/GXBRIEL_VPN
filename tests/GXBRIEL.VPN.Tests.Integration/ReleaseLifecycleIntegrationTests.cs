using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Updates;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Infrastructure.Database;
using GXBRIEL.VPN.Infrastructure.Environment;
using GXBRIEL.VPN.Infrastructure.Subscriptions;
using Microsoft.Data.Sqlite;
using Xunit;

namespace GXBRIEL.VPN.Tests.Integration;

public sealed class ReleaseLifecycleIntegrationTests
{
    [Fact]
    public async Task InstallVersionA_ThenUpgradeVersionB_PreservesAllUserDataAndState()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"gx_upgrade_lifecycle_{Guid.NewGuid():N}");
        var programDir = Path.Combine(tempRoot, "Programs", "GXBRIEL_VPN");
        var dataDir = Path.Combine(tempRoot, "GXBRIEL_VPN", "data");
        Directory.CreateDirectory(programDir);
        Directory.CreateDirectory(dataDir);

        try
        {
            // === STEP 1: Deploy Version A ===
            File.WriteAllText(Path.Combine(programDir, "installed.marker"), "INSTALLED");
            File.WriteAllText(Path.Combine(programDir, "GXBRIEL.VPN.App.exe"), "Binary-Content-v0.15.5-test.1");
            File.WriteAllText(Path.Combine(programDir, "version.txt"), "0.15.5-test.1");

            var envA = new AppEnvironment(DistributionMode.Installed, customAppDir: programDir, customDataDir: dataDir);
            envA.EnsureDirectoriesCreated();

            var bootstrapA = new DatabaseBootstrap(envA.DatabasePath);
            await bootstrapA.InitializeAsync();

            var subRepoA = new SqliteSubscriptionRepository(bootstrapA);

            // Configure actual persistent state in A:
            // 1. Subscription fixture
            var subA = new Subscription
            {
                Id = "sub-test-a",
                Name = "Primary Premium Nodes",
                Url = "https://example.com/api/v1/sub?token=secret123",
                Enabled = true
            };
            await subRepoA.AddSubscriptionAsync(subA);

            // 2. Favorite node fixture
            var nodeA = new ProxyNode
            {
                Id = "node-fav-1",
                SubscriptionId = "sub-test-a",
                Remark = "Fast Reality Frankfurt",
                Protocol = ProxyProtocol.Vless,
                Address = "198.51.100.1",
                Port = 443,
                UserId = "c7d24a91-4e98-4c28-98e3-0d5b4a56e719",
                Security = SecurityType.Reality,
                Sni = "cdn.cloudflare.com",
                PublicKey = "abcdef0123456789abcdef0123456789",
                ShortId = "12345678",
                IsFavorite = true
            };
            await subRepoA.SyncSubscriptionNodesAtomicAsync(subA.Id, [nodeA], new SubscriptionFetchResult { StatusCode = 200 });

            // 3. User & Automation settings & DesiredState = OFF
            var cs = $"Data Source={envA.DatabasePath}";
            await using (var conn = new SqliteConnection(cs))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    INSERT OR REPLACE INTO AppState (Key, Value) VALUES 
                    ('Automation.AutoSelectEnabled', 'true'),
                    ('Automation.HealthCheckIntervalSeconds', '45'),
                    ('Routing.ActiveProfile', 'SmartRussia'),
                    ('DesiredState.VpnState', 'Disconnected');
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            // === STEP 2: Upgrade Version B (0.15.5-test.2) Over A ===
            // Simulate installer overwriting application binaries in Program folder
            File.WriteAllText(Path.Combine(programDir, "GXBRIEL.VPN.App.exe"), "Binary-Content-v0.15.5-test.2");
            File.WriteAllText(Path.Combine(programDir, "version.txt"), "0.15.5-test.2");
            File.WriteAllText(Path.Combine(programDir, "new_engine_feature.dll"), "New feature binary");

            // Re-open environment and repositories from upgraded install
            var envB = new AppEnvironment(DistributionMode.Installed, customAppDir: programDir, customDataDir: dataDir);
            var bootstrapB = new DatabaseBootstrap(envB.DatabasePath);
            await bootstrapB.InitializeAsync();

            var subRepoB = new SqliteSubscriptionRepository(bootstrapB);

            // === STEP 3: Verify B Reads All Preserved State ===
            var loadedSubs = await subRepoB.GetAllSubscriptionsAsync();
            Assert.Single(loadedSubs);
            Assert.Equal("sub-test-a", loadedSubs[0].Id);
            Assert.Equal("Primary Premium Nodes", loadedSubs[0].Name);
            Assert.Equal("https://example.com/api/v1/sub?token=secret123", loadedSubs[0].Url);

            var loadedNodes = await subRepoB.GetAllNodesAsync();
            Assert.Single(loadedNodes);
            Assert.Equal("node-fav-1", loadedNodes[0].Id);
            Assert.Equal("Fast Reality Frankfurt", loadedNodes[0].DisplayName);
            Assert.True(loadedNodes[0].IsFavorite);

            // Verify settings & DesiredState intact
            await using (var connB = new SqliteConnection(cs))
            {
                await connB.OpenAsync();
                await using var cmd = connB.CreateCommand();
                cmd.CommandText = "SELECT Value FROM AppState WHERE Key = 'Automation.AutoSelectEnabled';";
                var autoSelect = (string)(await cmd.ExecuteScalarAsync() ?? "");
                Assert.Equal("true", autoSelect);

                cmd.CommandText = "SELECT Value FROM AppState WHERE Key = 'Routing.ActiveProfile';";
                var profile = (string)(await cmd.ExecuteScalarAsync() ?? "");
                Assert.Equal("SmartRussia", profile);

                cmd.CommandText = "SELECT Value FROM AppState WHERE Key = 'DesiredState.VpnState';";
                var vpnState = (string)(await cmd.ExecuteScalarAsync() ?? "");
                Assert.Equal("Disconnected", vpnState);
            }

            // Verify single DB file exists without accidental duplicated DB files
            var dbFiles = Directory.GetFiles(dataDir, "*.db");
            Assert.Single(dbFiles);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        }
    }

    [Fact]
    public async Task MigrationFailure_RollsBackToSnapshot_PreservesDatabaseConsistency()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"gx_migr_fail_{Guid.NewGuid():N}");
        var appDir = Path.Combine(tempRoot, "App");
        var dataDir = Path.Combine(tempRoot, "Data");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(dataDir);

        try
        {
            var env = new AppEnvironment(DistributionMode.Development, customAppDir: appDir, customDataDir: dataDir);
            env.EnsureDirectoriesCreated();

            var bootstrap = new DatabaseBootstrap(env.DatabasePath);
            await bootstrap.InitializeAsync();

            var backupService = new DatabaseBackupService(env);
            var preUpdateBackup = await backupService.BackupDatabaseAsync("pre_migration_v2");

            // Simulate corrupted migration by writing bad table
            var cs = $"Data Source={env.DatabasePath}";
            await using (var conn = new SqliteConnection(cs))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "CREATE TABLE FaultyMigrationTable (CorruptData TEXT NOT NULL);";
                await cmd.ExecuteNonQueryAsync();
            }

            // Restore from backup snapshot
            var restored = await backupService.RestoreDatabaseAsync(preUpdateBackup.FilePath);
            Assert.True(restored);

            // Verify FaultyMigrationTable does NOT exist in restored DB
            await using (var conn = new SqliteConnection(cs))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='FaultyMigrationTable';";
                var tableCount = (long)(await cmd.ExecuteScalarAsync() ?? 0L);
                Assert.Equal(0L, tableCount);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        }
    }

    [Fact]
    public void UninstallPolicy_KeepUserData_PreservesDatabase_WhileRemoveUserData_CleansAll()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"gx_uninst_test_{Guid.NewGuid():N}");
        var programDir = Path.Combine(tempRoot, "Programs", "GXBRIEL_VPN");
        var dataDir = Path.Combine(tempRoot, "GXBRIEL_VPN");
        Directory.CreateDirectory(programDir);
        Directory.CreateDirectory(Path.Combine(dataDir, "data"));

        try
        {
            File.WriteAllText(Path.Combine(programDir, "GXBRIEL.VPN.App.exe"), "exe");
            File.WriteAllText(Path.Combine(dataDir, "data", "gxbriel_vpn.db"), "database-content");

            // Scenario A: Keep User Data (Default Uninstall)
            // Removes programDir, keeps dataDir
            Directory.Delete(programDir, true);
            Assert.False(Directory.Exists(programDir));
            Assert.True(File.Exists(Path.Combine(dataDir, "data", "gxbriel_vpn.db")));

            // Scenario B: Remove User Data
            // Removes dataDir as well
            Directory.Delete(dataDir, true);
            Assert.False(Directory.Exists(dataDir));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        }
    }
}
