using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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

public sealed class ReleasePackagingUnitTests
{
    [Fact]
    public void AppEnvironment_PortableMode_DetectedWhenPortableMarkerExists()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"gx_env_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "portable.lock"), "PORTABLE");

            var env = new AppEnvironment(null, customAppDir: tempDir);

            Assert.Equal(DistributionMode.Portable, env.Mode);
            Assert.True(env.IsPortable);
            Assert.False(env.IsInstalled);
            Assert.Equal(Path.Combine(tempDir, "data"), env.DataDirectory);
            Assert.Equal(Path.Combine(tempDir, "runtime"), env.RuntimeDirectory);
            Assert.Equal(Path.Combine(tempDir, "logs"), env.LogsDirectory);
            Assert.Equal(Path.Combine(tempDir, "data", "gxbriel_vpn.db"), env.DatabasePath);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void AppEnvironment_InstalledMode_UsesLocalAppData()
    {
        var tempAppDir = Path.Combine(Path.GetTempPath(), $"gx_install_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempAppDir);
        try
        {
            var env = new AppEnvironment(DistributionMode.Installed, customAppDir: tempAppDir);

            Assert.Equal(DistributionMode.Installed, env.Mode);
            Assert.True(env.IsInstalled);
            Assert.False(env.IsPortable);

            var localAppData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
            var expectedRoot = Path.Combine(localAppData, "GXBRIEL_VPN");

            Assert.Equal(Path.Combine(expectedRoot, "data"), env.DataDirectory);
            Assert.Equal(Path.Combine(expectedRoot, "runtime"), env.RuntimeDirectory);
            Assert.Equal(Path.Combine(expectedRoot, "logs"), env.LogsDirectory);
        }
        finally
        {
            if (Directory.Exists(tempAppDir)) Directory.Delete(tempAppDir, true);
        }
    }

    [Fact]
    public void ManifestParser_ParsesValidJsonCorrectly()
    {
        var json = """
        {
            "version": "0.16.0",
            "channel": "Beta",
            "release_notes": "New UI and fast failover",
            "asset_url": "https://example.com/gx-0.16.0.zip",
            "sha256": "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789",
            "architecture": "win-x64",
            "min_supported_version": "0.14.0",
            "critical": true,
            "size": 52428800
        }
        """;

        var manifest = ApplicationUpdateService.ParseManifest(json);

        Assert.NotNull(manifest);
        Assert.Equal("0.16.0", manifest.Version);
        Assert.Equal(BuildChannel.Beta, manifest.Channel);
        Assert.Equal("New UI and fast failover", manifest.ReleaseNotes);
        Assert.Equal("https://example.com/gx-0.16.0.zip", manifest.AssetUrl);
        Assert.Equal("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789", manifest.Sha256);
        Assert.Equal("win-x64", manifest.Architecture);
        Assert.Equal("0.14.0", manifest.MinimumSupportedVersion);
        Assert.True(manifest.CriticalUpdate);
        Assert.Equal(52428800L, manifest.SizeBytes);
    }

    [Theory]
    [InlineData("0.16.0", "0.15.5", true)]
    [InlineData("1.0.0", "0.15.5", true)]
    [InlineData("0.15.5", "0.15.5", false)]
    [InlineData("0.14.0", "0.15.5", false)]
    [InlineData("v0.16.0", "v0.15.5", true)]
    public void IsVersionNewer_CalculatesCorrectly(string candidate, string current, bool expected)
    {
        var result = ApplicationUpdateService.IsVersionNewer(candidate, current);
        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task UpdateService_ZipSlipDefense_RejectsMaliciousArchive()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"gx_zipslip_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var zipPath = Path.Combine(tempDir, "malicious.zip");

        try
        {
            // Create a zip with path traversal entry
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("../../../malicious_file.exe");
                using var writer = new StreamWriter(entry.Open());
                writer.WriteLine("MALICIOUS CONTENT");
            }

            var env = new AppEnvironment(DistributionMode.Development, customAppDir: tempDir);
            var backup = new DatabaseBackupService(env);
            var updateService = new ApplicationUpdateService(env, backup);

            // Compute actual sha256 of the created zip
            var sha = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(zipPath)));

            var manifest = new ApplicationUpdateManifest
            {
                Version = "9.9.9",
                AssetUrl = new Uri(zipPath).AbsoluteUri,
                Sha256 = sha
            };

            // Downloading & staging should detect malicious entry and fail
            var success = await updateService.DownloadAndStageUpdateAsync(manifest);

            Assert.False(success);
            Assert.Equal(ApplicationUpdateStatus.Failed, updateService.CurrentState.Status);
            Assert.Contains("Zip Slip", updateService.CurrentState.ErrorMessage ?? "");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task DatabaseBackupService_CreatesWalCheckpointAndValidSnapshot()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"gx_db_backup_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var env = new AppEnvironment(DistributionMode.Development, customAppDir: tempDir);
            env.EnsureDirectoriesCreated();

            var bootstrap = new DatabaseBootstrap(env.DatabasePath);
            await bootstrap.InitializeAsync();

            // Insert some test data into SQLite
            var cs = $"Data Source={env.DatabasePath}";
            await using (var conn = new SqliteConnection(cs))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "INSERT INTO AppState (Key, Value) VALUES ('test_key', 'test_value');";
                await cmd.ExecuteNonQueryAsync();
            }

            var backupService = new DatabaseBackupService(env);

            // Backup DB
            var backupInfo = await backupService.BackupDatabaseAsync("test_checkpoint");

            Assert.NotNull(backupInfo);
            Assert.True(File.Exists(backupInfo.FilePath));
            Assert.True(backupInfo.SizeBytes > 0);
            Assert.Contains("test_checkpoint", backupInfo.FileName);

            // Modify original DB
            await using (var conn = new SqliteConnection(cs))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM AppState WHERE Key = 'test_key';";
                await cmd.ExecuteNonQueryAsync();
            }

            // Verify count is 0
            await using (var conn = new SqliteConnection(cs))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM AppState WHERE Key = 'test_key';";
                var count = (long)(await cmd.ExecuteScalarAsync() ?? 0L);
                Assert.Equal(0L, count);
            }

            // Restore from backup
            var restored = await backupService.RestoreDatabaseAsync(backupInfo.FilePath);
            Assert.True(restored);

            // Verify test data restored
            await using (var conn = new SqliteConnection(cs))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT Value FROM AppState WHERE Key = 'test_key';";
                var value = (string)(await cmd.ExecuteScalarAsync() ?? string.Empty);
                Assert.Equal("test_value", value);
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
    public void MultiFormatSubscription_10k_NodeBenchmark_ExecutesUnderTargetTime()
    {
        // Generate 10,000 realistic mixed URIs: VLESS, Shadowsocks, Trojan, Hysteria2, TUIC
        var sb = new StringBuilder();
        var parser = new SubscriptionParser();

        for (int i = 0; i < 10000; i++)
        {
            var idx = i % 5;
            switch (idx)
            {
                case 0: // VLESS Reality
                    sb.AppendLine($"vless://uuid{i:D6}@node{i}.example.com:443?encryption=none&security=reality&sni=cdn{i}.cloudflare.com&fp=chrome&pbk=pubkey{i:D8}&sid=sid{i:D4}&type=tcp#VLESS_Node_{i}");
                    break;
                case 1: // Shadowsocks
                    var ssUserInfo = Convert.ToBase64String(Encoding.UTF8.GetBytes($"aes-256-gcm:password{i}"));
                    sb.AppendLine($"ss://{ssUserInfo}@ss-node{i}.example.com:8388#SS_Node_{i}");
                    break;
                case 2: // Trojan
                    sb.AppendLine($"trojan://password{i}@trojan{i}.example.com:443?security=tls&sni=trojan{i}.example.com&type=ws&path=%2Fws#Trojan_Node_{i}");
                    break;
                case 3: // Hysteria2
                    sb.AppendLine($"hy2://pass{i}@hy2-{i}.example.com:8443?sni=hy2-{i}.example.com&insecure=0#Hy2_Node_{i}");
                    break;
                case 4: // TUIC
                    sb.AppendLine($"tuic://uuid{i:D6}:tuicpass{i}@tuic-{i}.example.com:8443?congestion_control=bbr&sni=tuic{i}.example.com&alpn=h3#TUIC_Node_{i}");
                    break;
            }
        }

        var payload = sb.ToString();

        var initialMemory = GC.GetTotalMemory(forceFullCollection: true);
        var sw = Stopwatch.StartNew();

        var parseResult = parser.Parse(payload, "sub-bench-10k");
        var nodes = parseResult.Nodes;

        sw.Stop();
        var memoryAfter = GC.GetTotalMemory(forceFullCollection: false);
        var memoryAllocatedMb = (memoryAfter - initialMemory) / (1024.0 * 1024.0);

        Assert.Equal(10000, nodes.Count);

        // Performance acceptance criteria: 10k parsing & normalization under 1500 ms (1.5 seconds)
        Assert.True(sw.ElapsedMilliseconds < 1500, $"10k node parse elapsed {sw.ElapsedMilliseconds}ms, exceeding 1500ms limit.");

        // Verify distribution of protocols parsed
        var vlessCount = nodes.Count(n => n.Protocol == ProxyProtocol.Vless);
        var ssCount = nodes.Count(n => n.Protocol == ProxyProtocol.Shadowsocks);
        var trojanCount = nodes.Count(n => n.Protocol == ProxyProtocol.Trojan);
        var hy2Count = nodes.Count(n => n.Protocol == ProxyProtocol.Hysteria2);
        var tuicCount = nodes.Count(n => n.Protocol == ProxyProtocol.Tuic);

        Assert.Equal(2000, vlessCount);
        Assert.Equal(2000, ssCount);
        Assert.Equal(2000, trojanCount);
        Assert.Equal(2000, hy2Count);
        Assert.Equal(2000, tuicCount);
    }
}
