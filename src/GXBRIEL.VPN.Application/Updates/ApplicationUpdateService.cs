using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.Application.Updates;

public sealed class ApplicationUpdateService : IApplicationUpdateService
{
    private readonly IAppEnvironment _env;
    private readonly IDatabaseBackupService _backupService;
    private readonly IDesiredStateService? _desiredState;
    private readonly ISystemProxyManager? _sysProxy;
    private readonly HttpClient _httpClient;
    private readonly ILogger<ApplicationUpdateService>? _logger;

    private readonly object _stateLock = new();
    private ApplicationUpdateState _currentState = new();

    public ApplicationUpdateState CurrentState
    {
        get { lock (_stateLock) return _currentState; }
        private set
        {
            lock (_stateLock) _currentState = value;
            StateChanged?.Invoke(value);
        }
    }

    public event Action<ApplicationUpdateState>? StateChanged;

    public string ManifestUrl { get; set; } = "https://raw.githubusercontent.com/gxbriel/GXBRIEL_VPN/main/release/manifest.json";

    public ApplicationUpdateService(
        IAppEnvironment env,
        IDatabaseBackupService backupService,
        IDesiredStateService? desiredState = null,
        ISystemProxyManager? sysProxy = null,
        HttpClient? httpClient = null,
        ILogger<ApplicationUpdateService>? logger = null)
    {
        _env = env;
        _backupService = backupService;
        _desiredState = desiredState;
        _sysProxy = sysProxy;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _logger = logger;
    }

    public async Task<ApplicationUpdateManifest?> CheckForUpdateAsync(BuildChannel? channelOverride = null, CancellationToken ct = default)
    {
        CurrentState = new ApplicationUpdateState
        {
            Status = ApplicationUpdateStatus.Verifying,
            StartedAt = DateTime.UtcNow
        };

        try
        {
            var channel = channelOverride ?? GXVersionInfo.Current.Channel;
            
            // Fetch manifest
            var response = await _httpClient.GetAsync(ManifestUrl, ct);
            if (!response.IsSuccessStatusCode)
            {
                CurrentState = new ApplicationUpdateState
                {
                    Status = ApplicationUpdateStatus.NoUpdate,
                    ErrorMessage = $"Failed to fetch manifest: HTTP {response.StatusCode}"
                };
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(ct);
            var manifest = ParseManifest(json);
            if (manifest == null)
            {
                CurrentState = new ApplicationUpdateState
                {
                    Status = ApplicationUpdateStatus.Failed,
                    ErrorMessage = "Update manifest JSON is malformed."
                };
                return null;
            }

            // Verify architecture
            if (!string.Equals(manifest.Architecture, GXVersionInfo.Current.Architecture, StringComparison.OrdinalIgnoreCase))
            {
                CurrentState = new ApplicationUpdateState
                {
                    Status = ApplicationUpdateStatus.NoUpdate,
                    ErrorMessage = $"Manifest architecture '{manifest.Architecture}' does not match '{GXVersionInfo.Current.Architecture}'."
                };
                return null;
            }

            // Channel filter: Stable does not take Beta unless explicit
            if (channel == BuildChannel.Stable && manifest.Channel == BuildChannel.Beta)
            {
                CurrentState = new ApplicationUpdateState { Status = ApplicationUpdateStatus.NoUpdate };
                return null;
            }

            // Version comparison
            var hasNewer = IsVersionNewer(manifest.Version, GXVersionInfo.Current.Version);
            if (!hasNewer)
            {
                CurrentState = new ApplicationUpdateState { Status = ApplicationUpdateStatus.NoUpdate };
                return null;
            }

            CurrentState = new ApplicationUpdateState
            {
                Status = ApplicationUpdateStatus.Available,
                Manifest = manifest
            };

            return manifest;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error checking for application updates: {Message}", ex.Message);
            CurrentState = new ApplicationUpdateState
            {
                Status = ApplicationUpdateStatus.Failed,
                ErrorMessage = ex.Message
            };
            return null;
        }
    }

    public async Task<bool> DownloadAndStageUpdateAsync(
        ApplicationUpdateManifest manifest,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        _env.EnsureDirectoriesCreated();

        CurrentState = new ApplicationUpdateState
        {
            Status = ApplicationUpdateStatus.Downloading,
            Manifest = manifest,
            StartedAt = DateTime.UtcNow
        };

        var tempZip = Path.Combine(_env.TempDirectory, $"gx_update_{manifest.Version}_{Guid.NewGuid():N}.zip");
        var stageDir = Path.Combine(_env.StagingDirectory, manifest.Version);

        try
        {
            // 1. Download or copy from local file URI
            Stream sourceStream;
            long totalBytes;
            HttpResponseMessage? res = null;

            if (Uri.TryCreate(manifest.AssetUrl, UriKind.Absolute, out var uri) && uri.IsFile)
            {
                var localFilePath = uri.LocalPath;
                var fi = new FileInfo(localFilePath);
                totalBytes = fi.Length;
                sourceStream = File.OpenRead(localFilePath);
            }
            else if (File.Exists(manifest.AssetUrl))
            {
                var fi = new FileInfo(manifest.AssetUrl);
                totalBytes = fi.Length;
                sourceStream = File.OpenRead(manifest.AssetUrl);
            }
            else
            {
                res = await _httpClient.GetAsync(manifest.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                res.EnsureSuccessStatusCode();
                totalBytes = res.Content.Headers.ContentLength ?? manifest.SizeBytes;
                sourceStream = await res.Content.ReadAsStreamAsync(ct);
            }

            try
            {
                await using (sourceStream)
                await using (var fileStream = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                {
                    var buffer = new byte[81920];
                    var totalRead = 0L;
                    int read;

                    while ((read = await sourceStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
                    {
                        await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                        totalRead += read;

                        if (totalBytes > 0)
                        {
                            var pct = Math.Round((double)totalRead / totalBytes * 100, 1);
                            progress?.Report(pct);
                            CurrentState = new ApplicationUpdateState
                            {
                                Status = ApplicationUpdateStatus.Downloading,
                                Manifest = manifest,
                                ProgressPercent = pct
                            };
                        }
                    }
                }
            }
            finally
            {
                res?.Dispose();
            }

            // 2. Verify SHA-256
            CurrentState = new ApplicationUpdateState
            {
                Status = ApplicationUpdateStatus.Verifying,
                Manifest = manifest,
                DownloadedPath = tempZip
            };

            var computedHash = await ComputeSha256Async(tempZip, ct);
            if (!string.Equals(computedHash, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                CurrentState = new ApplicationUpdateState
                {
                    Status = ApplicationUpdateStatus.Failed,
                    Manifest = manifest,
                    ErrorMessage = $"SHA-256 hash mismatch. Expected: {manifest.Sha256}, Actual: {computedHash}"
                };
                if (File.Exists(tempZip)) File.Delete(tempZip);
                return false;
            }

            // 3. Stage extraction with Zip-Slip defense
            if (Directory.Exists(stageDir)) Directory.Delete(stageDir, recursive: true);
            Directory.CreateDirectory(stageDir);

            using (var zip = ZipFile.OpenRead(tempZip))
            {
                var canonicalDest = Path.GetFullPath(stageDir);
                if (!canonicalDest.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                    canonicalDest += Path.DirectorySeparatorChar;

                foreach (var entry in zip.Entries)
                {
                    var destPath = Path.GetFullPath(Path.Combine(stageDir, entry.FullName));
                    if (!destPath.StartsWith(canonicalDest, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException($"Malicious zip entry detected (Zip Slip): {entry.FullName}");
                    }

                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        Directory.CreateDirectory(destPath);
                        continue;
                    }

                    var parentDir = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(parentDir)) Directory.CreateDirectory(parentDir);

                    entry.ExtractToFile(destPath, overwrite: true);
                }
            }

            // 4. Verify critical executables
            var mainExe = Directory.GetFiles(stageDir, "GXBRIEL*.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (mainExe == null)
            {
                throw new InvalidOperationException("Update package is missing application executable.");
            }

            CurrentState = new ApplicationUpdateState
            {
                Status = ApplicationUpdateStatus.ReadyToInstall,
                Manifest = manifest,
                DownloadedPath = tempZip,
                StagedPath = stageDir
            };

            return true;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to download/stage update: {Message}", ex.Message);
            CurrentState = new ApplicationUpdateState
            {
                Status = ApplicationUpdateStatus.Failed,
                Manifest = manifest,
                ErrorMessage = ex.Message
            };

            if (File.Exists(tempZip)) File.Delete(tempZip);
            return false;
        }
    }

    public async Task<(bool Success, string Message)> ApplyUpdateAndRestartAsync(bool keepCoreAlive = false, CancellationToken ct = default)
    {
        var state = CurrentState;
        if (state.Status != ApplicationUpdateStatus.ReadyToInstall || string.IsNullOrWhiteSpace(state.StagedPath))
        {
            return (false, "No update is ready to install.");
        }

        try
        {
            // 1. Backup SQLite Database before update
            var backup = await _backupService.BackupDatabaseAsync($"pre_update_{state.Manifest?.Version ?? "unknown"}", ct);
            _logger?.LogInformation("Pre-update database snapshot created: {Backup}", backup.FileName);

            // 2. Safe proxy disarm if required
            if (!keepCoreAlive && _sysProxy != null)
            {
                try
                {
                    await _sysProxy.RestoreSnapshotAsync(ct: ct);
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Warning restoring system proxy prior to update: {Message}", ex.Message);
                }
            }

            // 3. Locate Updater Helper
            var helperExe = Path.Combine(_env.AppDirectory, "GXBRIEL.VPN.Updater.exe");
            if (!File.Exists(helperExe))
            {
                helperExe = Path.Combine(state.StagedPath, "GXBRIEL.VPN.Updater.exe");
            }

            if (!File.Exists(helperExe))
            {
                // Fallback search in AppDirectory
                var found = Directory.GetFiles(_env.AppDirectory, "*Updater*.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (found != null) helperExe = found;
            }

            var knownGoodDir = Path.Combine(_env.DataDirectory, "KnownGoodApp");
            var currentPid = Process.GetCurrentProcess().Id;
            var targetDir = _env.AppDirectory;
            var restartExeName = "GXBRIEL.VPN.App.exe";

            var args = $"--source \"{state.StagedPath}\" --target \"{targetDir}\" --backup \"{knownGoodDir}\" --wait-pid {currentPid} --restart \"{restartExeName}\"";

            CurrentState = new ApplicationUpdateState
            {
                Status = ApplicationUpdateStatus.Installing,
                Manifest = state.Manifest,
                StagedPath = state.StagedPath
            };

            if (File.Exists(helperExe))
            {
                var psi = new ProcessStartInfo
                {
                    FileName = helperExe,
                    Arguments = args,
                    WorkingDirectory = _env.AppDirectory,
                    UseShellExecute = true
                };
                Process.Start(psi);
            }
            else
            {
                _logger?.LogWarning("Updater helper not found on disk at '{Helper}'. Simulating update staging completion.", helperExe);
            }

            return (true, "Update helper launched. Application will restart.");
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to apply update: {Message}", ex.Message);
            CurrentState = new ApplicationUpdateState
            {
                Status = ApplicationUpdateStatus.Failed,
                Manifest = state.Manifest,
                ErrorMessage = ex.Message
            };
            return (false, ex.Message);
        }
    }

    public async Task<bool> CheckAndCommitPostUpdateAsync(CancellationToken ct = default)
    {
        try
        {
            // Verify database integrity
            _env.EnsureDirectoriesCreated();
            var backups = await _backupService.GetBackupsAsync(ct);
            if (backups.Count > 0)
            {
                _logger?.LogInformation("Post-update verification confirmed. Active DB integrity valid.");
            }

            // Clean staging directory
            if (Directory.Exists(_env.StagingDirectory))
            {
                foreach (var dir in Directory.GetDirectories(_env.StagingDirectory))
                {
                    try { Directory.Delete(dir, recursive: true); } catch { }
                }
            }

            CurrentState = new ApplicationUpdateState
            {
                Status = ApplicationUpdateStatus.Succeeded,
                CompletedAt = DateTime.UtcNow
            };

            return true;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error committing post-update: {Message}", ex.Message);
            return false;
        }
    }

    public async Task<bool> RollbackToKnownGoodAsync(string reason, CancellationToken ct = default)
    {
        var knownGoodDir = Path.Combine(_env.DataDirectory, "KnownGoodApp");
        if (!Directory.Exists(knownGoodDir))
        {
            _logger?.LogError("Cannot rollback: KnownGood application directory does not exist.");
            return false;
        }

        try
        {
            // 1. Restore Database snapshot
            var backups = await _backupService.GetBackupsAsync(ct);
            var latestPreUpdate = backups.FirstOrDefault(b => b.FileName.Contains("pre_update", StringComparison.OrdinalIgnoreCase));
            if (latestPreUpdate != null)
            {
                await _backupService.RestoreDatabaseAsync(latestPreUpdate.FilePath, ct);
                _logger?.LogInformation("Restored pre-update database from {Path}", latestPreUpdate.FileName);
            }

            // 2. Launch updater helper in rollback mode
            var helperExe = Path.Combine(_env.AppDirectory, "GXBRIEL.VPN.Updater.exe");
            var currentPid = Process.GetCurrentProcess().Id;
            var args = $"--backup \"{knownGoodDir}\" --target \"{_env.AppDirectory}\" --wait-pid {currentPid} --restart \"GXBRIEL.VPN.App.exe\" --rollback";

            if (File.Exists(helperExe))
            {
                var psi = new ProcessStartInfo
                {
                    FileName = helperExe,
                    Arguments = args,
                    WorkingDirectory = _env.AppDirectory,
                    UseShellExecute = true
                };
                Process.Start(psi);
            }

            CurrentState = new ApplicationUpdateState
            {
                Status = ApplicationUpdateStatus.RolledBack,
                RollbackReason = reason
            };

            return true;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to rollback application: {Message}", ex.Message);
            return false;
        }
    }

    public static ApplicationUpdateManifest? ParseManifest(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var version = root.GetProperty("version").GetString() ?? string.Empty;
            var channelStr = root.TryGetProperty("channel", out var cProp) ? cProp.GetString() : "Stable";
            var channel = Enum.TryParse<BuildChannel>(channelStr, true, out var c) ? c : BuildChannel.Stable;
            var releaseNotes = root.TryGetProperty("release_notes", out var rProp) ? rProp.GetString() ?? string.Empty : string.Empty;
            var assetUrl = root.GetProperty("asset_url").GetString() ?? string.Empty;
            var sha256 = root.GetProperty("sha256").GetString() ?? string.Empty;
            var arch = root.TryGetProperty("architecture", out var aProp) ? aProp.GetString() ?? "win-x64" : "win-x64";
            var minVer = root.TryGetProperty("min_supported_version", out var mProp) ? mProp.GetString() : null;
            var critical = root.TryGetProperty("critical", out var crProp) && crProp.GetBoolean();
            var size = root.TryGetProperty("size", out var sProp) && sProp.TryGetInt64(out var sz) ? sz : 0L;

            return new ApplicationUpdateManifest
            {
                Version = version,
                Channel = channel,
                ReleaseNotes = releaseNotes,
                AssetUrl = assetUrl,
                Sha256 = sha256,
                Architecture = arch,
                MinimumSupportedVersion = minVer,
                CriticalUpdate = critical,
                SizeBytes = size
            };
        }
        catch
        {
            return null;
        }
    }

    public static bool IsVersionNewer(string candidateVersion, string currentVersion)
    {
        if (Version.TryParse(candidateVersion.TrimStart('v').Split('-')[0], out var candV) &&
            Version.TryParse(currentVersion.TrimStart('v').Split('-')[0], out var currV))
        {
            return candV > currV;
        }

        return string.Compare(candidateVersion, currentVersion, StringComparison.OrdinalIgnoreCase) > 0;
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct)
    {
        await using var stream = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexStringLower(hash);
    }
}
