using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Contracts;

public interface IAppEnvironment
{
    DistributionMode Mode { get; }
    string AppDirectory { get; }
    string DataDirectory { get; }
    string RuntimeDirectory { get; }
    string LogsDirectory { get; }
    string TempDirectory { get; }
    string BackupsDirectory { get; }
    string StagingDirectory { get; }
    string DatabasePath { get; }
    bool IsPortable { get; }
    bool IsInstalled { get; }
    bool IsDevelopment { get; }
    void EnsureDirectoriesCreated();
}

public interface ISingleInstanceManager : IAsyncDisposable, IDisposable
{
    Task<bool> TryAcquireSingleInstanceAsync(CancellationToken ct = default);
    Task<IpcResponse> SendCommandToExistingInstanceAsync(IpcCommandType command, string? payload = null, CancellationToken ct = default);
    event Func<IpcMessage, Task<IpcResponse>>? CommandReceived;
    void Release();
}

public interface IDatabaseBackupService
{
    Task<DatabaseBackupInfo> BackupDatabaseAsync(string description = "manual", CancellationToken ct = default);
    Task<bool> RestoreDatabaseAsync(string backupFilePath, CancellationToken ct = default);
    Task<IReadOnlyList<DatabaseBackupInfo>> GetBackupsAsync(CancellationToken ct = default);
    Task PruneBackupsAsync(int keepCount = 5, CancellationToken ct = default);
}

public interface IApplicationUpdateService
{
    ApplicationUpdateState CurrentState { get; }
    event Action<ApplicationUpdateState>? StateChanged;
    Task<ApplicationUpdateManifest?> CheckForUpdateAsync(BuildChannel? channelOverride = null, CancellationToken ct = default);
    Task<bool> DownloadAndStageUpdateAsync(ApplicationUpdateManifest manifest, IProgress<double>? progress = null, CancellationToken ct = default);
    Task<(bool Success, string Message)> ApplyUpdateAndRestartAsync(bool keepCoreAlive = false, CancellationToken ct = default);
    Task<bool> CheckAndCommitPostUpdateAsync(CancellationToken ct = default);
    Task<bool> RollbackToKnownGoodAsync(string reason, CancellationToken ct = default);
}
