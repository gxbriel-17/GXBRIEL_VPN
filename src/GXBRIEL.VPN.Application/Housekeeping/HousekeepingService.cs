using System.Diagnostics;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.Application.Housekeeping;

public sealed class HousekeepingService : IHousekeepingService
{
    private readonly IHousekeepingDatabase _housekeepingDb;
    private readonly IAutomationSettingsRepository _settingsRepo;
    private readonly IDesiredStateService _desiredStateService;
    private readonly INodeQuarantineRepository _quarantineRepo;
    private readonly ILogger<HousekeepingService> _logger;
    private readonly string _runtimeDirectory;

    public HousekeepingService(
        IHousekeepingDatabase housekeepingDb,
        IAutomationSettingsRepository settingsRepo,
        IDesiredStateService desiredStateService,
        INodeQuarantineRepository quarantineRepo,
        ILogger<HousekeepingService> logger,
        string? runtimeDirectory = null)
    {
        _housekeepingDb = housekeepingDb ?? throw new ArgumentNullException(nameof(housekeepingDb));
        _settingsRepo = settingsRepo ?? throw new ArgumentNullException(nameof(settingsRepo));
        _desiredStateService = desiredStateService ?? throw new ArgumentNullException(nameof(desiredStateService));
        _quarantineRepo = quarantineRepo ?? throw new ArgumentNullException(nameof(quarantineRepo));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _runtimeDirectory = runtimeDirectory ?? FindRuntimeDirectory();
    }

    public async Task<HousekeepingPreview> PreviewHousekeepingAsync(AutomationSettings? settings = null, CancellationToken ct = default)
    {
        settings ??= await _settingsRepo.GetSettingsAsync(ct);
        var desiredState = await _desiredStateService.GetDesiredStateAsync(ct);
        var activeNodeId = desiredState?.ActiveNodeId;
        var lastKnownWorkingId = desiredState?.LastKnownWorkingNodeId;
        var now = DateTime.UtcNow;

        var preview = new HousekeepingPreview();

        DateTime? orphanCutoff = (settings.CleanupEnabled && settings.DeadNodeRetentionDays > 0)
            ? now.AddDays(-settings.DeadNodeRetentionDays)
            : null;

        var sampleCutoff = now.AddDays(-7);
        var eventCutoff = now.AddDays(-14);

        var dbPreview = await _housekeepingDb.GetPreviewCountsAsync(orphanCutoff, sampleCutoff, eventCutoff, ct);

        // Filter out active or last-known-working nodes from orphan deletion
        foreach (var (id, name, orphanedStr) in dbPreview.OrphanNodes)
        {
            if (string.Equals(id, activeNodeId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(id, lastKnownWorkingId, StringComparison.OrdinalIgnoreCase))
            {
                continue; // Protected
            }

            preview.OrphanNodeIds.Add(id);
            preview.ItemsSummary.Add($"[Orphan Node] {name} ({id}) — unlinked since {orphanedStr}");
        }

        preview.OrphanNodesCount = preview.OrphanNodeIds.Count;
        preview.ExpiredHealthSamplesCount = dbPreview.ExpiredHealthSamplesCount;
        preview.ExpiredEventsCount = dbPreview.ExpiredEventsCount;

        // Scan Temp Directories and Old Logs safely (dry run)
        ScanSafeFilesystem(preview, dryRun: true);

        return preview;
    }

    public async Task<HousekeepingExecutionResult> ExecuteHousekeepingAsync(AutomationSettings? settings = null, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        settings ??= await _settingsRepo.GetSettingsAsync(ct);
        var preview = await PreviewHousekeepingAsync(settings, ct);

        var result = new HousekeepingExecutionResult();
        var now = DateTime.UtcNow;

        try
        {
            var sampleCutoff = now.AddDays(-7);
            var eventCutoff = now.AddDays(-14);
            var quarCutoff = now.AddDays(-7);

            await _housekeepingDb.ExecuteDatabaseCleanupAsync(
                preview.OrphanNodeIds,
                sampleCutoff,
                eventCutoff,
                quarCutoff,
                result,
                ct);

            // Safe Filesystem Deletion outside DB transaction
            ScanSafeFilesystem(preview, dryRun: false, result);

            result.IsSuccess = true;
            result.Duration = sw.Elapsed;
            _logger.LogInformation("Housekeeping executed successfully in {Duration}ms. Deleted: {Nodes} nodes, {Samples} samples, {Events} events, {Files} files.",
                sw.ElapsedMilliseconds, result.DeletedNodesCount, result.DeletedSamplesCount, result.DeletedEventsCount, result.DeletedLogsCount + result.DeletedTempDirsCount);

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Housekeeping execution failed.");
            result.IsSuccess = false;
            result.Duration = sw.Elapsed;
            result.ErrorMessage = ex.Message;
            return result;
        }
    }

    private void ScanSafeFilesystem(HousekeepingPreview preview, bool dryRun, HousekeepingExecutionResult? result = null)
    {
        try
        {
            var canonicalRoot = Path.GetFullPath(_runtimeDirectory);

            // Clean Temp directory
            var tempDir = Path.Combine(canonicalRoot, "temp");
            if (Directory.Exists(tempDir))
            {
                var files = Directory.GetFiles(tempDir, "*", SearchOption.AllDirectories);
                foreach (var file in files)
                {
                    if (!IsSafeChildPath(canonicalRoot, file)) continue;

                    var fi = new FileInfo(file);
                    if (fi.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-24))
                    {
                        if (dryRun)
                        {
                            preview.TempDirectoriesCount++;
                            preview.EstimatedBytesReclaimable += fi.Length;
                        }
                        else
                        {
                            try
                            {
                                File.Delete(file);
                                if (result != null) result.DeletedTempDirsCount++;
                            }
                            catch { }
                        }
                    }
                }
            }

            // Clean Old Log files (> 7 days)
            var logsDir = Path.Combine(canonicalRoot, "logs");
            if (Directory.Exists(logsDir))
            {
                var files = Directory.GetFiles(logsDir, "*.log", SearchOption.AllDirectories);
                foreach (var file in files)
                {
                    if (!IsSafeChildPath(canonicalRoot, file)) continue;

                    var fi = new FileInfo(file);
                    if (fi.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-7))
                    {
                        if (dryRun)
                        {
                            preview.OldLogsCount++;
                            preview.EstimatedBytesReclaimable += fi.Length;
                        }
                        else
                        {
                            try
                            {
                                File.Delete(file);
                                if (result != null) result.DeletedLogsCount++;
                            }
                            catch { }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Filesystem scan encountered non-fatal error during housekeeping");
        }
    }

    public static bool IsSafeChildPath(string rootPath, string targetPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || string.IsNullOrWhiteSpace(targetPath))
            return false;

        var fullRoot = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullTarget = Path.GetFullPath(targetPath);

        return fullTarget.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
               fullTarget.StartsWith(fullRoot + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string FindRuntimeDirectory()
    {
        var current = AppDomain.CurrentDomain.BaseDirectory;
        while (!string.IsNullOrEmpty(current))
        {
            if (Directory.Exists(Path.Combine(current, "runtime")))
            {
                return Path.Combine(current, "runtime");
            }
            var parent = Directory.GetParent(current);
            if (parent == null) break;
            current = parent.FullName;
        }

        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "runtime");
    }
}
