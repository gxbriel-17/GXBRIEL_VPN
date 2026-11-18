using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Contracts;

public interface IAutomationSettingsRepository
{
    Task<AutomationSettings> GetSettingsAsync(CancellationToken ct = default);
    Task SaveSettingsAsync(AutomationSettings settings, CancellationToken ct = default);
}

public interface INodeQuarantineRepository
{
    Task<NodeQuarantine?> GetActiveQuarantineAsync(string nodeId, CancellationToken ct = default);
    Task<IReadOnlyList<NodeQuarantine>> GetActiveQuarantinesAsync(CancellationToken ct = default);
    Task SaveQuarantineAsync(NodeQuarantine quarantine, CancellationToken ct = default);
    Task DeactivateQuarantineAsync(string nodeId, CancellationToken ct = default);
    Task<int> PruneExpiredQuarantinesAsync(DateTime cutoff, CancellationToken ct = default);
}

public interface IAutomationEventRepository
{
    Task RecordEventAsync(AutomationEvent ev, CancellationToken ct = default);
}

public sealed class HousekeepingDbPreview
{
    public List<(string Id, string Name, string OrphanedAt)> OrphanNodes { get; set; } = new();
    public int ExpiredHealthSamplesCount { get; set; }
    public int ExpiredEventsCount { get; set; }
}

public interface IHousekeepingDatabase
{
    Task<HousekeepingDbPreview> GetPreviewCountsAsync(DateTime? orphanCutoff, DateTime sampleCutoff, DateTime eventCutoff, CancellationToken ct = default);
    Task ExecuteDatabaseCleanupAsync(IReadOnlyList<string> orphanNodeIds, DateTime sampleCutoff, DateTime eventCutoff, DateTime quarantineCutoff, HousekeepingExecutionResult result, CancellationToken ct = default);
}

public interface INodeQuarantineService
{
    Task<NodeQuarantine?> GetActiveQuarantineAsync(string nodeId, CancellationToken ct = default);
    Task<IReadOnlyList<NodeQuarantine>> GetActiveQuarantinesAsync(CancellationToken ct = default);
    Task<NodeQuarantine?> RecordFailureAsync(string nodeId, ProbeFailureType failureType, string? errorMessage, CancellationToken ct = default);
    Task RecordSuccessAsync(string nodeId, CancellationToken ct = default);
    Task<bool> IsQuarantinedAsync(string nodeId, CancellationToken ct = default);
    Task ClearQuarantineAsync(string nodeId, CancellationToken ct = default);
}

public interface IHousekeepingService
{
    Task<HousekeepingPreview> PreviewHousekeepingAsync(AutomationSettings? settings = null, CancellationToken ct = default);
    Task<HousekeepingExecutionResult> ExecuteHousekeepingAsync(AutomationSettings? settings = null, CancellationToken ct = default);
}

public interface IAutomationCoordinator : IAsyncDisposable, IDisposable
{
    Task InitializeAsync(CancellationToken ct = default);
    Task OnSubscriptionUpdatedAsync(string subscriptionId, SubscriptionDiffResult diff, CancellationToken ct = default);
    Task RunPeriodicHealthAsync(CancellationToken ct = default);
    Task<HousekeepingExecutionResult> RunHousekeepingAsync(CancellationToken ct = default);
    AutomationPolicy GetCurrentPolicy();
    AutomationSettings GetCurrentSettings();
    Task UpdateSettingsAsync(AutomationSettings settings, CancellationToken ct = default);
}
