using System.Security.Cryptography;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.Application.Automation;

public sealed class AutomationCoordinator : IAutomationCoordinator
{
    private readonly IAutomationSettingsRepository _settingsRepo;
    private readonly IAutomationEventRepository _eventRepo;
    private readonly IHousekeepingService _housekeepingService;
    private readonly INodeHealthEngine _healthEngine;
    private readonly ISubscriptionRepository _subscriptionRepo;
    private readonly INodeQuarantineService _quarantineService;
    private readonly IBaselineNetworkChecker _networkChecker;
    private readonly ILogger<AutomationCoordinator> _logger;

    private AutomationSettings _cachedSettings = new();
    private AutomationPolicy _currentPolicy = AutomationPolicyFactory.CreateBalancedPolicy();
    private readonly object _lock = new();

    public AutomationCoordinator(
        IAutomationSettingsRepository settingsRepo,
        IAutomationEventRepository eventRepo,
        IHousekeepingService housekeepingService,
        INodeHealthEngine healthEngine,
        ISubscriptionRepository subscriptionRepo,
        INodeQuarantineService quarantineService,
        IBaselineNetworkChecker networkChecker,
        ILogger<AutomationCoordinator> logger)
    {
        _settingsRepo = settingsRepo ?? throw new ArgumentNullException(nameof(settingsRepo));
        _eventRepo = eventRepo ?? throw new ArgumentNullException(nameof(eventRepo));
        _housekeepingService = housekeepingService ?? throw new ArgumentNullException(nameof(housekeepingService));
        _healthEngine = healthEngine ?? throw new ArgumentNullException(nameof(healthEngine));
        _subscriptionRepo = subscriptionRepo ?? throw new ArgumentNullException(nameof(subscriptionRepo));
        _quarantineService = quarantineService ?? throw new ArgumentNullException(nameof(quarantineService));
        _networkChecker = networkChecker ?? throw new ArgumentNullException(nameof(networkChecker));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        _cachedSettings = await _settingsRepo.GetSettingsAsync(ct);
        lock (_lock)
        {
            _currentPolicy = AutomationPolicyFactory.CreatePolicy(_cachedSettings.Preset);
        }
        _logger.LogInformation("AutomationCoordinator initialized with preset {Preset}", _cachedSettings.Preset);
    }

    public AutomationPolicy GetCurrentPolicy()
    {
        lock (_lock)
        {
            return _currentPolicy;
        }
    }

    public AutomationSettings GetCurrentSettings()
    {
        lock (_lock)
        {
            return _cachedSettings;
        }
    }

    public async Task UpdateSettingsAsync(AutomationSettings settings, CancellationToken ct = default)
    {
        settings.Normalize();
        await _settingsRepo.SaveSettingsAsync(settings, ct);

        lock (_lock)
        {
            _cachedSettings = settings;
            _currentPolicy = AutomationPolicyFactory.CreatePolicy(settings.Preset);
        }

        await _eventRepo.RecordEventAsync(new AutomationEvent
        {
            EventType = AutomationEventType.PolicyChanged,
            Message = $"Automation policy updated to '{settings.Preset}'. AutoSelect={settings.AutoSelectEnabled}, AutoFailover={settings.AutoFailoverEnabled}",
            Timestamp = DateTime.UtcNow
        }, ct);

        _logger.LogInformation("Automation settings updated to preset {Preset}", settings.Preset);
    }

    public async Task OnSubscriptionUpdatedAsync(string subscriptionId, SubscriptionDiffResult diff, CancellationToken ct = default)
    {
        var settings = GetCurrentSettings();

        await _eventRepo.RecordEventAsync(new AutomationEvent
        {
            EventType = AutomationEventType.SubscriptionUpdated,
            Message = $"Subscription '{subscriptionId}' synced: +{diff.AddedNodes.Count} added, -{diff.RemovedNodeIds.Count} removed, {diff.UnchangedCount} unchanged.",
            Timestamp = DateTime.UtcNow
        }, ct);

        // Schedule new nodes for health testing if enabled
        if (settings.TestNewNodesAfterUpdate && diff.AddedNodes.Count > 0)
        {
            var isOnline = await _networkChecker.IsNetworkAvailableAsync(ct);
            if (!isOnline)
            {
                _logger.LogInformation("Network offline; deferring health test for {Count} newly added nodes.", diff.AddedNodes.Count);
                return;
            }

            await _eventRepo.RecordEventAsync(new AutomationEvent
            {
                EventType = AutomationEventType.NewNodesScheduled,
                Message = $"Scheduled {diff.AddedNodes.Count} newly imported nodes for priority health test.",
                Timestamp = DateTime.UtcNow
            }, ct);

            // Bounded test batch
            var testNodes = diff.AddedNodes.Take(25).ToList();
            var options = new HealthTestOptions
            {
                Mode = HealthTestMode.Quick,
                Concurrency = Math.Clamp(testNodes.Count, 1, 4),
                TimeoutSeconds = 5
            };

            _ = Task.Run(async () =>
            {
                try
                {
                    await ApplyRandomJitterAsync(500, 2000, ct);
                    await _healthEngine.RunTestAsync(testNodes, options, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Background health test for new nodes encountered an error");
                }
            }, ct);
        }
    }

    public async Task RunPeriodicHealthAsync(CancellationToken ct = default)
    {
        var settings = GetCurrentSettings();
        if (!settings.BackgroundHealthEnabled)
        {
            _logger.LogDebug("Background health testing is disabled in settings.");
            return;
        }

        var isOnline = await _networkChecker.IsNetworkAvailableAsync(ct);
        if (!isOnline)
        {
            _logger.LogDebug("Network offline; skipping periodic health check.");
            return;
        }

        // Apply scheduler jitter (1-5 seconds)
        await ApplyRandomJitterAsync(1000, 5000, ct);

        var allNodes = await _subscriptionRepo.GetAllNodesAsync(ct);
        if (allNodes.Count == 0) return;

        // Tiered pool selection: prioritize warm/untested nodes over cold/dead
        var activeQuarantines = (await _quarantineService.GetActiveQuarantinesAsync(ct))
            .Select(q => q.NodeId)
            .ToHashSet();

        var nonQuarantined = allNodes
            .Where(n => !n.IsExcluded && !activeQuarantines.Contains(n.Id))
            .OrderBy(n => n.LastSeenAt)
            .Take(15) // Bounded batch
            .ToList();

        if (nonQuarantined.Count > 0)
        {
            var options = new HealthTestOptions
            {
                Mode = HealthTestMode.Quick,
                Concurrency = Math.Clamp(nonQuarantined.Count, 1, 4),
                TimeoutSeconds = 5
            };
            await _healthEngine.RunTestAsync(nonQuarantined, options, ct);
        }
    }

    public async Task<HousekeepingExecutionResult> RunHousekeepingAsync(CancellationToken ct = default)
    {
        var settings = GetCurrentSettings();
        var result = await _housekeepingService.ExecuteHousekeepingAsync(settings, ct);

        if (result.IsSuccess && (result.DeletedNodesCount > 0 || result.DeletedSamplesCount > 0))
        {
            await _eventRepo.RecordEventAsync(new AutomationEvent
            {
                EventType = AutomationEventType.CleanupExecuted,
                Message = $"Housekeeping cleaned {result.DeletedNodesCount} orphan nodes, {result.DeletedSamplesCount} samples, {result.DeletedEventsCount} events.",
                Timestamp = DateTime.UtcNow
            }, ct);
        }

        return result;
    }

    public static async Task ApplyRandomJitterAsync(int minMs, int maxMs, CancellationToken ct = default)
    {
        if (minMs >= maxMs) return;
        var jitterMs = RandomNumberGenerator.GetInt32(minMs, maxMs);
        await Task.Delay(jitterMs, ct);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    public void Dispose() { }
}
