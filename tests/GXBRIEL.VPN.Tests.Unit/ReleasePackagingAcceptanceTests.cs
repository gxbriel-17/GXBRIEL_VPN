using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Subscriptions;
using GXBRIEL.VPN.Application.Updates;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Infrastructure.Database;
using GXBRIEL.VPN.Infrastructure.Environment;
using Microsoft.Data.Sqlite;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class ReleasePackagingAcceptanceTests
{
    [Fact]
    public void PortableMode_StrictDetectionRule_OnlyActivatesOnMarkerOrExplicitFlag()
    {
        var tempBase = Path.Combine(Path.GetTempPath(), $"gx_detect_test_{Guid.NewGuid():N}");
        var folderWithPortableInName = Path.Combine(tempBase, "portable_release_folder");
        Directory.CreateDirectory(folderWithPortableInName);

        try
        {
            // Case 1: Folder contains "portable" in name, but NO marker file or flag -> Defaults to Development / Installed (not brittle name match)
            var env1 = new AppEnvironment(null, customAppDir: folderWithPortableInName);
            Assert.False(env1.IsPortable, "Directory name alone should NOT force portable mode.");

            // Case 2: portable.lock marker file added -> Strictly activates Portable mode
            File.WriteAllText(Path.Combine(folderWithPortableInName, "portable.lock"), "PORTABLE");
            var env2 = new AppEnvironment(null, customAppDir: folderWithPortableInName);
            Assert.True(env2.IsPortable, "portable.lock MUST activate portable mode.");
            Assert.Equal(Path.Combine(folderWithPortableInName, "data"), env2.DataDirectory);
            Assert.Equal(Path.Combine(folderWithPortableInName, "runtime"), env2.RuntimeDirectory);
            Assert.Equal(Path.Combine(folderWithPortableInName, "logs"), env2.LogsDirectory);
            Assert.Equal(Path.Combine(folderWithPortableInName, "data", "gxbriel_vpn.db"), env2.DatabasePath);
        }
        finally
        {
            if (Directory.Exists(tempBase)) Directory.Delete(tempBase, true);
        }
    }

    [Fact]
    public async Task SqliteBackupSafety_OnlineVacuumInto_UnderActiveConcurrentWrites_ProducesValidIntegrity()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"gx_vacuum_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var env = new AppEnvironment(DistributionMode.Development, customAppDir: tempDir);
            env.EnsureDirectoriesCreated();

            var bootstrap = new DatabaseBootstrap(env.DatabasePath);
            await bootstrap.InitializeAsync();

            var cs = $"Data Source={env.DatabasePath};Mode=ReadWrite;";
            using var cts = new CancellationTokenSource();

            // Background task simulating heavy continuous concurrent writes while backup runs
            var writerTask = Task.Run(async () =>
            {
                var counter = 0;
                while (!cts.Token.IsCancellationRequested)
                {
                    try
                    {
                        await using var conn = new SqliteConnection(cs);
                        await conn.OpenAsync();
                        await using var cmd = conn.CreateCommand();
                        cmd.CommandText = $"INSERT OR REPLACE INTO AppState (Key, Value) VALUES ('key_{counter % 100}', 'value_{counter}_{Guid.NewGuid()}');";
                        await cmd.ExecuteNonQueryAsync();
                        counter++;
                        await Task.Delay(2);
                    }
                    catch
                    {
                        // Ignore transient test contention
                    }
                }
            });

            // Let writers run for a short duration
            await Task.Delay(50);

            var backupService = new DatabaseBackupService(env);
            var backupInfo = await backupService.BackupDatabaseAsync("concurrent_writer_test");

            // Stop background writers
            cts.Cancel();
            await writerTask;

            Assert.NotNull(backupInfo);
            Assert.True(File.Exists(backupInfo.FilePath));
            Assert.True(backupInfo.SizeBytes > 0);

            // Restore backup to another location and verify SQLite PRAGMA integrity_check
            var restoredDbPath = Path.Combine(tempDir, "restored_verify.db");
            File.Copy(backupInfo.FilePath, restoredDbPath, overwrite: true);

            var restoredCs = $"Data Source={restoredDbPath}";
            await using (var restoredConn = new SqliteConnection(restoredCs))
            {
                await restoredConn.OpenAsync();
                await using var checkCmd = restoredConn.CreateCommand();
                checkCmd.CommandText = "PRAGMA integrity_check;";
                var integrityResult = (await checkCmd.ExecuteScalarAsync())?.ToString();
                Assert.Equal("ok", integrityResult);

                // Verify table exists and has rows
                await using var countCmd = restoredConn.CreateCommand();
                countCmd.CommandText = "SELECT COUNT(*) FROM AppState;";
                var count = (long)(await countCmd.ExecuteScalarAsync() ?? 0L);
                Assert.True(count > 0, "Restored database should contain committed records.");
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
    }

    [Fact]
    public void ReleaseManifest_ContainsAllRequiredProvenanceMetadata()
    {
        var manifest = new ReleaseManifest
        {
            Version = "0.15.5",
            Channel = "Stable",
            Architecture = "win-x64",
            BuildTimestamp = DateTime.UtcNow,
            BundledCores =
            {
                ["xray"] = "26.7.28",
                ["sing-box"] = "1.13.19"
            },
            BundledResources =
            {
                ["geoip"] = "v2fly",
                ["geosite"] = "v2fly",
                ["Country.mmdb"] = "loyalsoldier"
            },
            Artifacts =
            {
                ["Installer"] = new ArtifactInfo { FileName = "GXBRIEL_VPN-0.15.5-win-x64-setup.exe", Sha256 = "482fb4997d1e3e0d1209e9e2d4b41e3389c3c3e71f5e15abe4f6e386ac9f5419", SizeBytes = 134414927 },
                ["Portable"] = new ArtifactInfo { FileName = "GXBRIEL_VPN-0.15.5-win-x64-portable.zip", Sha256 = "03f3420e73acb6355048c8a85c26864b5e8a692344ad72a9d45ed7100e248ebf", SizeBytes = 108881286 }
            }
        };

        Assert.Equal("0.15.5", manifest.Version);
        Assert.Equal("26.7.28", manifest.BundledCores["xray"]);
        Assert.Equal("1.13.19", manifest.BundledCores["sing-box"]);
        Assert.Equal(3, manifest.BundledResources.Count);
        Assert.True(manifest.Artifacts.ContainsKey("Installer"));
        Assert.True(manifest.Artifacts.ContainsKey("Portable"));
        Assert.False(string.IsNullOrWhiteSpace(manifest.Artifacts["Installer"].Sha256));
        Assert.False(string.IsNullOrWhiteSpace(manifest.Artifacts["Portable"].Sha256));
    }
}
