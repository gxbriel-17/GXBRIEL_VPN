using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.Infrastructure.Database;

public sealed class DatabaseBackupService : IDatabaseBackupService
{
    private readonly IAppEnvironment _env;
    private readonly ILogger<DatabaseBackupService>? _logger;

    public DatabaseBackupService(IAppEnvironment env, ILogger<DatabaseBackupService>? logger = null)
    {
        _env = env;
        _logger = logger;
    }

    public async Task<DatabaseBackupInfo> BackupDatabaseAsync(string description = "manual", CancellationToken ct = default)
    {
        _env.EnsureDirectoriesCreated();

        var dbPath = _env.DatabasePath;
        if (!File.Exists(dbPath))
        {
            return new DatabaseBackupInfo
            {
                FileName = string.Empty,
                FilePath = string.Empty,
                CreatedAt = DateTime.UtcNow,
                Description = "Database file does not exist yet."
            };
        }

        var timestamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
        var safeDesc = string.Concat(description.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-'));
        var backupFileName = $"gxbriel_vpn_{timestamp}_{safeDesc}.db";
        var backupFilePath = Path.Combine(_env.BackupsDirectory, backupFileName);

        var vacuumSucceeded = false;
        try
        {
            var cs = $"Data Source={dbPath}";
            using var conn = new SqliteConnection(cs);
            await conn.OpenAsync(ct);

            // Execute atomic SQLite online snapshot
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"VACUUM INTO '{backupFilePath.Replace("'", "''")}';";
            await cmd.ExecuteNonQueryAsync(ct);
            vacuumSucceeded = true;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "VACUUM INTO failed, falling back to WAL checkpoint + copy: {Message}", ex.Message);
        }

        if (!vacuumSucceeded)
        {
            // Fallback: WAL checkpoint then file copy
            try
            {
                var cs = $"Data Source={dbPath}";
                using var conn = new SqliteConnection(cs);
                await conn.OpenAsync(ct);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                await cmd.ExecuteNonQueryAsync(ct);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "WAL checkpoint warning: {Message}", ex.Message);
            }

            File.Copy(dbPath, backupFilePath, overwrite: true);
        }

        var fileInfo = new FileInfo(backupFilePath);
        var schemaVersion = 0;
        try
        {
            var backupCs = $"Data Source={backupFilePath}";
            using var bConn = new SqliteConnection(backupCs);
            await bConn.OpenAsync(ct);
            using var bCmd = bConn.CreateCommand();
            bCmd.CommandText = "PRAGMA user_version;";
            var v = await bCmd.ExecuteScalarAsync(ct);
            if (v != null && int.TryParse(v.ToString(), out var parsedV))
            {
                schemaVersion = parsedV;
            }
        }
        catch
        {
            // Non-fatal
        }

        var backupInfo = new DatabaseBackupInfo
        {
            FileName = backupFileName,
            FilePath = backupFilePath,
            CreatedAt = DateTime.UtcNow,
            SizeBytes = fileInfo.Length,
            SchemaVersion = schemaVersion,
            Description = description
        };

        _logger?.LogInformation("Created database backup: {FileName} ({Size} bytes, schema v{Version})", backupFileName, backupInfo.SizeBytes, schemaVersion);
        return backupInfo;
    }

    public async Task<bool> RestoreDatabaseAsync(string backupFilePath, CancellationToken ct = default)
    {
        if (!File.Exists(backupFilePath))
        {
            _logger?.LogError("Cannot restore database: backup file '{Path}' not found.", backupFilePath);
            return false;
        }

        try
        {
            // 1. Clear SQLite connection pools
            SqliteConnection.ClearAllPools();

            var activeDb = _env.DatabasePath;
            var walFile = activeDb + "-wal";
            var shmFile = activeDb + "-shm";

            // 2. Overwrite main DB
            File.Copy(backupFilePath, activeDb, overwrite: true);

            // 3. Delete stale WAL and SHM files
            if (File.Exists(walFile)) File.Delete(walFile);
            if (File.Exists(shmFile)) File.Delete(shmFile);

            // 4. Test opening restored database
            var cs = $"Data Source={activeDb}";
            using var conn = new SqliteConnection(cs);
            await conn.OpenAsync(ct);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA integrity_check;";
            var checkResult = (await cmd.ExecuteScalarAsync(ct))?.ToString();

            _logger?.LogInformation("Restored database from '{Backup}'. Integrity check: {Result}", backupFilePath, checkResult);
            return string.Equals(checkResult, "ok", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to restore database from '{Backup}': {Message}", backupFilePath, ex.Message);
            return false;
        }
    }

    public Task<IReadOnlyList<DatabaseBackupInfo>> GetBackupsAsync(CancellationToken ct = default)
    {
        var list = new List<DatabaseBackupInfo>();
        if (!Directory.Exists(_env.BackupsDirectory))
            return Task.FromResult<IReadOnlyList<DatabaseBackupInfo>>(list);

        var files = Directory.GetFiles(_env.BackupsDirectory, "gxbriel_vpn_*.db")
            .OrderByDescending(File.GetCreationTimeUtc);

        foreach (var file in files)
        {
            var fi = new FileInfo(file);
            list.Add(new DatabaseBackupInfo
            {
                FileName = fi.Name,
                FilePath = fi.FullName,
                CreatedAt = fi.CreationTimeUtc,
                SizeBytes = fi.Length,
                Description = fi.Name
            });
        }

        return Task.FromResult<IReadOnlyList<DatabaseBackupInfo>>(list);
    }

    public async Task PruneBackupsAsync(int keepCount = 5, CancellationToken ct = default)
    {
        var backups = await GetBackupsAsync(ct);
        if (backups.Count <= keepCount) return;

        var toDelete = backups.Skip(keepCount);
        foreach (var b in toDelete)
        {
            try
            {
                if (File.Exists(b.FilePath))
                {
                    File.Delete(b.FilePath);
                    _logger?.LogInformation("Pruned old database backup: {FileName}", b.FileName);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to prune backup '{FileName}': {Message}", b.FileName, ex.Message);
            }
        }
    }
}
