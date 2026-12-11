using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Health;
using GXBRIEL.VPN.Application.PrivateRoute;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Helpers;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.Application.Coordination;

public sealed class ConnectionCoordinator : IConnectionCoordinator
{
    private readonly ISubscriptionRepository _subscriptionRepo;
    private readonly IHealthSampleRepository _healthRepo;
    private readonly IAutoNodeSelector _nodeSelector;
    private readonly ICoreRegistry _coreRegistry;
    private readonly ICorePackageManager _packageManager;
    private readonly IPortAllocator _portAllocator;
    private readonly IBaselineNetworkChecker _baselineChecker;
    private IConnectionModeController _modeController;
    private readonly IActiveConnectionMonitor _connectionMonitor;
    private readonly IActiveConnectionEventRepository _eventRepo;
    private readonly INodeHealthEngine _healthEngine;
    private readonly IRoutingProfileRepository? _routingRepo;
    private readonly IDesiredStateService? _desiredStateService;
    private readonly IJobObjectFactory? _jobObjectFactory;
    private readonly ILogger<ConnectionCoordinator>? _logger;
    private readonly IDnsLeakGuard? _dnsLeakGuard;
    private readonly IPrivacyLockService? _privacyLockService;
    private int _networkAddressChangeCounter;

    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _connectionOperationGate = new(1, 1);
    private ActiveConnectionStatus _status = new();
    private FailoverOptions _failoverOptions = new();
    private AutoSelectionOptions _autoOptions = new();
    private string? _activeRoutingProfileId;
    private bool _killSwitchEnabled;

    private Process? _activeProcess;
    private IJobObject? _activeJobObject;
    private string? _activeTempDir;
    private int _activeHttpPort;
    private int _activeSocksPort;
    private bool _activeTrafficVerified;

    private DateTime _lastSwitchTimestamp = DateTime.MinValue;
    private int _consecutiveMonitorFailures;
    private int _consecutiveSlowSamples;
    private readonly ConcurrentDictionary<string, DateTime> _nodeCooldowns = new(StringComparer.Ordinal);
    private bool _disposed;
    private CancellationTokenSource? _activeAttemptCts;
    private long _operationGeneration;
    private bool _disconnectRequested;
    private int _failoverRequestInFlight;
    private readonly SemaphoreSlim _monitorResultGate = new(1, 1);
    private readonly SemaphoreSlim _routingGate = new(1, 1);
    private CancellationTokenSource? _resumeCts;
    private Task _resumeTask = Task.CompletedTask;
    private bool _wasConnectedBeforeSleep;
    private ProxyNode? _preSleepNode;
    private string? _preSleepCoreId;
    private bool _preSleepIsAuto;
    private volatile bool _pendingNetworkRecoveryAfterSleep;
    public bool IsAutoMode { get; private set; }
    public bool KillSwitchEnabled
    {
        get => _killSwitchEnabled;
        set => SetKillSwitchEnabled(value);
    }
    public event Action<NodeHealth>? ActiveNodeHealthChanged;
    public void SetCountryFilter(string? country) => _autoOptions.RequiredCountryCode = country;
    public void SetAutoFailoverEnabled(bool enabled) => _failoverOptions.EnableAutoFailover = enabled;

    public void ConfigureAutomationPolicy(AutomationPolicy policy, bool excludeDeadFromAuto = true)
    {
        ArgumentNullException.ThrowIfNull(policy);
        _autoOptions.Policy = policy;
        _autoOptions.ExcludeDeadFromAuto = excludeDeadFromAuto;
        _autoOptions.AllowUnknownFallback = policy.AllowUnknownFallback;
        _autoOptions.MinimumCandidateConfidence = (int)Math.Round(policy.MinConfidenceRequirement);

        _failoverOptions.FailureConfirmationThreshold = Math.Max(1, policy.MaxConsecutiveFailuresBeforeFailover);
        _failoverOptions.MinimumRelativeImprovement = Math.Clamp(policy.FailoverScoreHysteresisPercent / 100.0, 0.05, 1.0);
        _failoverOptions.MinimumAbsoluteImprovementMs = Math.Max(10, policy.FailoverLatencyReductionMs);
        _failoverOptions.PerformanceSwitchHoldDown = TimeSpan.FromSeconds(Math.Max(15, policy.FailoverHoldDownSeconds));
        _failoverOptions.MinimumCandidateConfidence = (int)Math.Round(policy.MinConfidenceRequirement);
    }

    public void SetConnectionModeController(IConnectionModeController modeController)
    {
        ArgumentNullException.ThrowIfNull(modeController);
        var previous = _modeController;
        _modeController = modeController;
        if (!ReferenceEquals(previous, modeController) && previous is IDisposable disposable)
        {
            try { disposable.Dispose(); } catch { }
        }
        _logger?.LogInformation("Connection mode controller changed to {Mode}", modeController.Mode);
    }

    public void SetKillSwitchEnabled(bool enabled)
    {
        _killSwitchEnabled = enabled;
        _logger?.LogInformation("Kill Switch setting changed: {Enabled}", enabled);

        if (!enabled)
        {
            if (_privacyLockService?.IsActive == true)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await _privacyLockService.DisengageAsync(CancellationToken.None);
                        lock (_stateLock) _status.KillSwitchActive = false;
                        StateChanged?.Invoke(CurrentStatus);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogWarning(ex, "Failed to disengage Kill Switch on toggle off: {Message}", ex.Message);
                    }
                });
            }
        }
        else
        {
            ProxyNode? activeNode;
            lock (_stateLock)
            {
                activeNode = _status.ActiveNode;
            }

            if (activeNode != null && _privacyLockService != null && !_privacyLockService.IsActive)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var resolvedIp = await ResolveNodeIpAsync(activeNode.Address, CancellationToken.None);
                        await _privacyLockService.EngageAsync(resolvedIp, allowLan: true, CancellationToken.None);
                        lock (_stateLock) _status.KillSwitchActive = _privacyLockService.IsActive;
                        StateChanged?.Invoke(CurrentStatus);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogWarning(ex, "Failed to engage Kill Switch on toggle on: {Message}", ex.Message);
                    }
                });
            }
        }
    }

    public event Action<ActiveConnectionStatus>? StateChanged;
    public event Action<ActiveConnectionEvent>? EventRecorded;
    public event Action<string, string>? NodeDeadDetected;

    public string? ActiveRoutingProfileId => _activeRoutingProfileId;

    public ActiveConnectionStatus CurrentStatus
    {
        get
        {
            lock (_stateLock)
            {
                return new ActiveConnectionStatus
                {
                    State = _status.State,
                    ActiveNode = _status.ActiveNode,
                    ActiveCoreId = _status.ActiveCoreId,
                    LocalHttpPort = _status.LocalHttpPort,
                    LocalSocksPort = _status.LocalSocksPort,
                    ConnectedAt = _status.ConnectedAt,
                    CurrentLatencyMs = _status.CurrentLatencyMs,
                    CurrentScore = _status.CurrentScore,
                    CurrentConfidence = _status.CurrentConfidence,
                    StatusDetails = _status.StatusDetails,
                    ActiveBinaryPath = _status.ActiveBinaryPath,
                    KillSwitchActive = _status.KillSwitchActive
                };
            }
        }
    }

    public ConnectionCoordinator(
        ISubscriptionRepository subscriptionRepo,
        IHealthSampleRepository healthRepo,
        IAutoNodeSelector nodeSelector,
        ICoreRegistry coreRegistry,
        ICorePackageManager packageManager,
        IPortAllocator portAllocator,
        IBaselineNetworkChecker baselineChecker,
        IConnectionModeController modeController,
        IActiveConnectionMonitor connectionMonitor,
        IActiveConnectionEventRepository eventRepo,
        INodeHealthEngine healthEngine,
        IRoutingProfileRepository? routingRepo = null,
        IDesiredStateService? desiredStateService = null,
        IJobObjectFactory? jobObjectFactory = null,
        ILogger<ConnectionCoordinator>? logger = null,
        IDnsLeakGuard? dnsLeakGuard = null,
        IPrivacyLockService? privacyLockService = null)
    {
        _subscriptionRepo = subscriptionRepo;
        _healthRepo = healthRepo;
        _nodeSelector = nodeSelector;
        _coreRegistry = coreRegistry;
        _packageManager = packageManager;
        _portAllocator = portAllocator;
        _baselineChecker = baselineChecker;
        _modeController = modeController;
        _connectionMonitor = connectionMonitor;
        _eventRepo = eventRepo;
        _healthEngine = healthEngine;
        _routingRepo = routingRepo;
        _desiredStateService = desiredStateService;
        _jobObjectFactory = jobObjectFactory;
        _logger = logger;
        _dnsLeakGuard = dnsLeakGuard;
        _privacyLockService = privacyLockService;

        _connectionMonitor.LatencySampled += OnActiveLatencySampled;
        _connectionMonitor.FailureDetected += OnActiveFailureDetected;

        try
        {
            NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        }
        catch { }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
            }
            catch { }
        }
    }

    public async Task<bool> ConnectAutoAsync(AutoSelectionOptions? autoOptions = null, CancellationToken ct = default)
    {
        CancelPendingResume();
        return await RunConnectionAttemptAsync("AUTO", token => ConnectAutoCoreAsync(autoOptions, token), ct);
    }

    private async Task<bool> ConnectAutoCoreAsync(AutoSelectionOptions? autoOptions, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string? lastCandidateFailure = null;
        IsAutoMode = true;
        if (autoOptions != null)
        {
            if (string.IsNullOrWhiteSpace(autoOptions.RequiredCountryCode))
            {
                autoOptions.RequiredCountryCode = _autoOptions.RequiredCountryCode;
            }
            _autoOptions = autoOptions;
        }

        var isNetworkOk = await _baselineChecker.IsNetworkAvailableAsync(ct);
        if (!isNetworkOk)
        {
            _logger?.LogWarning("Local baseline network offline. Entering WaitingForNetwork.");
            TransitionState(ConnectionState.WaitingForNetwork, "Local Internet offline. Waiting for network recovery...");
            await RecordEventAsync(ActiveConnectionEventType.WaitingForNetwork, "Baseline network unavailable.");
            return false;
        }

        TransitionState(ConnectionState.SelectingCandidate, "AUTO: загружаю серверы и сохранённые результаты тестов...");

        var allNodes = await _subscriptionRepo.GetAllNodesAsync(ct);
        var allHealth = await _healthRepo.GetAllNodeHealthAsync(ct);
        var allSubs = (await _subscriptionRepo.GetAllSubscriptionsAsync(ct)).ToDictionary(s => s.Id, s => s);
        var healthyCount = allHealth.Values.Count(h => h.Status == NodeHealthStatus.Healthy && (h.LastRttMs > 0 || h.MedianRttMs > 0));

        TransitionState(ConnectionState.SelectingCandidate, $"AUTO: найдено {allNodes.Count} серверов, живых по кэшу {healthyCount}.");

        var selection = _nodeSelector.SelectBestNode(allNodes, allHealth, allSubs, _autoOptions, _modeController.Mode, _nodeCooldowns);
        var lastKnownNode = await TryGetLastKnownWorkingNodeAsync(allNodes, selection.RankedCandidates, ct);
        if (lastKnownNode != null)
        {
            TransitionState(ConnectionState.SelectingCandidate, $"AUTO: пробую последний рабочий сервер {lastKnownNode.DisplayName}.");
            var coreIdsByNode = GetPreferredCoreIds(selection);
            var coreId = coreIdsByNode[lastKnownNode.Id];
            if (await TryConnectCandidatesSequenceAsync([lastKnownNode], coreId, isFailover: false, verifyCandidate: true, ct,
                    preferredCoreIdsByNode: coreIdsByNode))
                return true;

            ct.ThrowIfCancellationRequested();
            allHealth = await _healthRepo.GetAllNodeHealthAsync(ct);
            allNodes = allNodes.Where(n => n.Id != lastKnownNode.Id).ToList();
            selection = _nodeSelector.SelectBestNode(allNodes, allHealth, allSubs, _autoOptions, _modeController.Mode, _nodeCooldowns);
            TransitionState(ConnectionState.SelectingCandidate, "AUTO: предыдущий сервер не запустился, выбираю следующий...");
        }

        // Stale cached health is not proof that an AUTO candidate still works.
        // Verify a bounded set through the real tunnel, without starting a bulk health scan.
        var selectedHealth = selection.SelectedNode != null && allHealth.TryGetValue(selection.SelectedNode.Id, out var cachedSelectedHealth)
            ? cachedSelectedHealth
            : null;
        var hasFreshVerifiedSelection = selection.IsSuccess && selection.SelectedNode != null &&
            selection.RankedCandidates.Any(c => c.Eligibility == CandidateEligibility.Eligible) &&
            (_autoOptions.Policy?.Preset == AutomationPreset.Manual ||
             selectedHealth?.Status == NodeHealthStatus.Healthy && selectedHealth.LastSuccessAt.HasValue &&
             DateTime.UtcNow - selectedHealth.LastSuccessAt.Value <= TimeSpan.FromHours(6));
        if (!hasFreshVerifiedSelection)
        {
            TransitionState(ConnectionState.SelectingCandidate, "AUTO: нет свежего проверенного кандидата, проверяю подходящие серверы через туннель...");
            var allowedIds = selection.RankedCandidates
                .Where(c => c.Eligibility is CandidateEligibility.Eligible or CandidateEligibility.EligibleUnknownFallback)
                .Select(c => c.NodeId)
                .ToHashSet(StringComparer.Ordinal);
            var candidatesToVerify = selection.RankedCandidates
                .Where(c => allowedIds.Contains(c.NodeId))
                .Select(c => allNodes.First(n => n.Id == c.NodeId))
                .Take(Math.Clamp(_autoOptions.FastCandidateBatchSize, 1, 3))
                .ToList();

            if (candidatesToVerify.Count > 0)
            {
                var coreIdsByNode = GetPreferredCoreIds(selection);
                var coreId = coreIdsByNode[candidatesToVerify[0].Id];
                if (await TryConnectCandidatesSequenceAsync(candidatesToVerify, coreId, isFailover: false, verifyCandidate: true, ct,
                        preferredCoreIdsByNode: coreIdsByNode))
                    return true;

                lastCandidateFailure = CurrentStatus.StatusDetails;
                ct.ThrowIfCancellationRequested();
                allHealth = await _healthRepo.GetAllNodeHealthAsync(ct);
                selection = _nodeSelector.SelectBestNode(allNodes, allHealth, allSubs, _autoOptions, _modeController.Mode, _nodeCooldowns);
            }
        }

        if (!selection.IsSuccess || selection.SelectedNode == null)
        {
            var failureDetails = string.IsNullOrWhiteSpace(lastCandidateFailure)
                ? selection.Reason
                : $"{lastCandidateFailure} AUTO не нашёл других кандидатов: {selection.Reason}";
            TransitionState(ConnectionState.Error, $"Auto selection failed: {failureDetails}");
            return false;
        }

        var candidateList = new List<ProxyNode> { selection.SelectedNode };
        candidateList.AddRange(selection.AlternativeCandidates);
        TransitionState(ConnectionState.SelectingCandidate, $"AUTO: выбран {selection.SelectedNode.DisplayName}. {selection.Reason}");

        return await TryConnectCandidatesSequenceAsync(candidateList, selection.SelectedCoreId, isFailover: false, verifyCandidate: true, ct,
            preferredCoreIdsByNode: GetPreferredCoreIds(selection));
    }

    public async Task<bool> ConnectNodeAsync(string nodeId, CancellationToken ct = default)
    {
        CancelPendingResume();
        return await RunConnectionAttemptAsync("Выбранный сервер", token => ConnectNodeCoreAsync(nodeId, token), ct);
    }

    private async Task<bool> RunConnectionAttemptAsync(string label, Func<CancellationToken, Task<bool>> attempt, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var requestedGeneration = Interlocked.Read(ref _operationGeneration);
        await _connectionOperationGate.WaitAsync(ct).ConfigureAwait(false);
        CancellationTokenSource? operationCts = null;
        var timeoutSeconds = Math.Clamp(_failoverOptions.OverallConnectionTimeoutSeconds, 1, 120);
        try
        {
            lock (_stateLock)
            {
                if (_disconnectRequested || requestedGeneration != _operationGeneration || _disposed)
                    return false;

                operationCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _activeAttemptCts = operationCts;
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(operationCts.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            var timer = Stopwatch.StartNew();
            try
            {
                return await attempt(deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                OnConnectionCancelled();
                throw;
            }
            catch (OperationCanceledException) when (operationCts.IsCancellationRequested)
            {
                bool disconnectRequested;
                lock (_stateLock) disconnectRequested = _disconnectRequested;
                if (!disconnectRequested) OnConnectionCancelled();
                return false;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                var message = $"{label}: превышено время подключения ({timeoutSeconds} с). Проверьте сеть или выберите другой сервер.";
                _logger?.LogWarning("{Message}; elapsed {ElapsedMs} ms", message, timer.ElapsedMilliseconds);
                var existingConnectionIsWorking = _activeProcess is { HasExited: false } && _activeTrafficVerified;
                TransitionState(existingConnectionIsWorking ? ConnectionState.Connected : ConnectionState.Error,
                    existingConnectionIsWorking ? $"{message} Существующее соединение сохранено." : message);
                await RecordEventAsync(ActiveConnectionEventType.CandidateRejected, message, durationMs: (int)timer.ElapsedMilliseconds);
                return false;
            }
        }
        finally
        {
            lock (_stateLock)
            {
                if (ReferenceEquals(_activeAttemptCts, operationCts))
                    _activeAttemptCts = null;
            }
            operationCts?.Dispose();
            _connectionOperationGate.Release();
        }
    }

    private async Task<bool> ConnectNodeCoreAsync(string nodeId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IsAutoMode = false;
        var isNetworkOk = await _baselineChecker.IsNetworkAvailableAsync(ct);
        if (!isNetworkOk)
        {
            _logger?.LogWarning("Local baseline network offline. Entering WaitingForNetwork.");
            TransitionState(ConnectionState.WaitingForNetwork, "Local Internet offline. Waiting for network recovery...");
            await RecordEventAsync(ActiveConnectionEventType.WaitingForNetwork, "Baseline network unavailable.");
            return false;
        }

        var node = await _subscriptionRepo.GetNodeByIdAsync(nodeId, ct);
        if (node == null)
        {
            TransitionState(ConnectionState.Error, $"Node with ID '{nodeId}' not found.");
            return false;
        }

        return await TryConnectCandidatesSequenceAsync([node], null, isFailover: false, verifyCandidate: false, ct);
    }

    private async Task<ProxyNode?> TryGetLastKnownWorkingNodeAsync(
        IReadOnlyList<ProxyNode> nodes,
        IReadOnlyList<CandidateRankingEntry> ranking,
        CancellationToken ct)
    {
        if (_desiredStateService == null)
            return null;

        try
        {
            var desired = await _desiredStateService.GetDesiredStateAsync(ct);
            if (string.IsNullOrWhiteSpace(desired.LastKnownWorkingNodeId))
                return null;

            var entry = ranking.FirstOrDefault(c => c.NodeId == desired.LastKnownWorkingNodeId);
            if (entry?.Eligibility != CandidateEligibility.Eligible)
            {
                return null;
            }

            var topScore = ranking.Where(c => c.Eligibility == CandidateEligibility.Eligible)
                .Select(c => c.WeightedRankScore)
                .DefaultIfEmpty(0.0)
                .Max();
            if (topScore > 0.0 && entry.WeightedRankScore < topScore * 0.85)
            {
                return null;
            }

            return nodes.FirstOrDefault(n => n.Id == desired.LastKnownWorkingNodeId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Failed to restore last known working node for fast AUTO connect.");
            return null;
        }
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        CancelPendingResume();
        CancellationTokenSource? activeAttempt;
        lock (_stateLock)
        {
            _disconnectRequested = true;
            Interlocked.Increment(ref _operationGeneration);
            activeAttempt = _activeAttemptCts;
        }
        try { activeAttempt?.Cancel(); }
        catch (ObjectDisposedException) { }

        await _connectionOperationGate.WaitAsync(CancellationToken.None);
        try
        {
            await _routingGate.WaitAsync(CancellationToken.None);
            try
            {
            lock (_stateLock)
            {
                _wasConnectedBeforeSleep = false;
                _preSleepNode = null;
                _preSleepCoreId = null;
            }

            TransitionState(ConnectionState.Stopping, "Disconnecting active VPN connection...");

            _connectionMonitor.StopMonitoring();

            if (_dnsLeakGuard != null)
            {
                try { await _dnsLeakGuard.DeactivateAsync(CancellationToken.None); } catch { }
            }

            if (_privacyLockService != null && _privacyLockService.IsActive)
            {
                try
                {
                    await _privacyLockService.DisengageAsync(CancellationToken.None);
                    lock (_stateLock) _status.KillSwitchActive = false;
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Failed to disengage Kill Switch: {Message}", ex.Message);
                }
            }

            try
            {
                await _modeController.RestoreRoutingAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Error restoring routing: {Message}", ex.Message);
            }

            StopActiveCore();

            TransitionState(ConnectionState.Disconnected, "Disconnected.");
            await PersistDesiredConnectionStateAsync(ConnectionState.Disconnected, null, CancellationToken.None);
            await RecordEventAsync(ActiveConnectionEventType.Disconnected, "User disconnected.");
            }
            finally { _routingGate.Release(); }
        }
        finally
        {
            lock (_stateLock) _disconnectRequested = false;
            _connectionOperationGate.Release();
        }
    }

    public Task<bool> TriggerFailoverAsync(string reason, CancellationToken ct = default)
        => TriggerFailoverCoreAsync(reason, proactive: false, ct);

    private async Task<bool> TriggerFailoverCoreAsync(string reason, bool proactive, CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _failoverRequestInFlight, 1, 0) != 0)
            return false;

        try
        {
            lock (_stateLock)
            {
                if (_status.State is ConnectionState.Disconnected or ConnectionState.Stopping or ConnectionState.FailingOver or
                    ConnectionState.Connecting or ConnectionState.SelectingCandidate)
                    return false;
            }

            return await RunConnectionAttemptAsync("Failover", token => TriggerFailoverOperationAsync(reason, proactive, token), ct)
                .ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Exchange(ref _failoverRequestInFlight, 0);
        }
    }

    private async Task<bool> TriggerFailoverOperationAsync(string reason, bool proactive, CancellationToken ct)
    {
        lock (_stateLock)
        {
            if (_status.State is ConnectionState.Disconnected or ConnectionState.Stopping or ConnectionState.FailingOver or
                ConnectionState.Connecting or ConnectionState.SelectingCandidate)
                return false;
        }

        TransitionState(ConnectionState.FailingOver, $"Failover triggered: {reason}");
        await RecordEventAsync(ActiveConnectionEventType.FailoverStarted, reason);

        // Pre-check baseline network
        var isNetworkOk = await _baselineChecker.IsNetworkAvailableAsync(ct);
        if (!isNetworkOk)
        {
            _logger?.LogWarning("Local baseline network offline. Pausing failover and entering WaitingForNetwork.");
            TransitionState(ConnectionState.WaitingForNetwork, "Local Internet offline. Waiting for network recovery...");
            await RecordEventAsync(ActiveConnectionEventType.WaitingForNetwork, "Baseline network unavailable.");
            return false;
        }

        var allNodes = await _subscriptionRepo.GetAllNodesAsync(ct);
        var allHealth = await _healthRepo.GetAllNodeHealthAsync(ct);
        var allSubs = (await _subscriptionRepo.GetAllSubscriptionsAsync(ct)).ToDictionary(s => s.Id, s => s);

        // A slow but verified server is not dead. Exclude it only from this switch.
        var previousNodeId = CurrentStatus.ActiveNode?.Id;
        if (previousNodeId != null)
        {
            allNodes = allNodes.Where(n => n.Id != previousNodeId).ToList();
            if (!proactive)
            {
                if (IsCoreFailureReason(reason))
                {
                    _nodeCooldowns[previousNodeId] = DateTime.UtcNow.Add(_failoverOptions.CooldownGenericFailure);
                }
                else
                {
                    _nodeCooldowns[previousNodeId] = DateTime.UtcNow.Add(_failoverOptions.CooldownTimeoutFailure);
                    if (!allHealth.TryGetValue(previousNodeId, out var previousHealth) || previousHealth.Status != NodeHealthStatus.Dead)
                        await MarkNodeDeadAsync(previousNodeId, reason);
                }
            }
        }

        var failoverOptions = new AutoSelectionOptions
        {
            RequiredCountryCode = _autoOptions.RequiredCountryCode,
            Policy = _autoOptions.Policy,
            AllowUnknownFallback = _autoOptions.AllowUnknownFallback,
            ExcludeDeadFromAuto = _autoOptions.ExcludeDeadFromAuto,
            MinimumCandidateConfidence = _autoOptions.MinimumCandidateConfidence,
            PreferredCountries = _autoOptions.PreferredCountries,
            ExcludedCountries = _autoOptions.ExcludedCountries,
            FavoriteNodeIds = _autoOptions.FavoriteNodeIds,
            ExcludedNodeIds = _autoOptions.ExcludedNodeIds,
            PreferredProtocols = _autoOptions.PreferredProtocols,
            PreferredSubscriptionId = _autoOptions.PreferredSubscriptionId,
            FastCandidateBatchSize = _autoOptions.FastCandidateBatchSize,
            MaxStaleFailureAge = _autoOptions.MaxStaleFailureAge,
            DefaultCooldownPeriod = _autoOptions.DefaultCooldownPeriod
        };

        var selection = _nodeSelector.SelectBestNode(allNodes, allHealth, allSubs, failoverOptions, _modeController.Mode, _nodeCooldowns);
        if (!selection.IsSuccess || selection.SelectedNode == null)
        {
            var now = DateTime.UtcNow;
            var candidatesOutsideCooldown = allNodes.Where(node =>
                !_nodeCooldowns.TryGetValue(node.Id, out var expiresAt) || expiresAt <= now).ToList();
            selection = await _nodeSelector.SelectAndVerifyCandidateAsync(candidatesOutsideCooldown, allHealth, allSubs,
                failoverOptions, _healthEngine, _modeController.Mode, ct);
        }
        if (!selection.IsSuccess || selection.SelectedNode == null)
        {
            if (proactive && _activeProcess is { HasExited: false } && _activeTrafficVerified)
            {
                TransitionState(ConnectionState.Connected, "Текущий сервер сохранён: рабочая альтернатива не найдена.");
                await RecordEventAsync(ActiveConnectionEventType.FailoverRolledBack, "Proactive switch failed; verified connection retained.");
                return false;
            }
            _connectionMonitor.StopMonitoring();
            if (_dnsLeakGuard != null)
            {
                try { await _dnsLeakGuard.DeactivateAsync(ct); } catch { }
            }
            try { await _modeController.RestoreRoutingAsync(ct); } catch { }
            StopActiveCore();
            var countryContext = !string.IsNullOrWhiteSpace(_autoOptions.RequiredCountryCode)
                ? $"Страна {_autoOptions.RequiredCountryCode}: "
                : string.Empty;
            var errorMsg = _killSwitchEnabled
                ? $"{countryContext}{selection.Reason} Трафик заблокирован (Kill Switch) во избежание утечек. Нажмите 'Отключить' для снятия блокировки."
                : $"{countryContext}{selection.Reason}";
            TransitionState(ConnectionState.Error, errorMsg);
            await RecordEventAsync(ActiveConnectionEventType.FailoverRolledBack, "No suitable failover node found.");
            return false;
        }

        var candidates = new List<ProxyNode> { selection.SelectedNode };
        candidates.AddRange(selection.AlternativeCandidates);

        var success = await TryConnectCandidatesSequenceAsync(candidates, selection.SelectedCoreId, isFailover: true, verifyCandidate: true, ct,
            preferredCoreIdsByNode: GetPreferredCoreIds(selection));
        if (success)
        {
            await RecordEventAsync(ActiveConnectionEventType.FailoverSucceeded, $"Successfully failed over to {CurrentStatus.ActiveNode?.DisplayName}.");
        }
        else
        {
            if (proactive && _activeProcess is { HasExited: false } && _activeTrafficVerified)
            {
                TransitionState(ConnectionState.Connected, "Текущий сервер сохранён: рабочая альтернатива не найдена.");
                await RecordEventAsync(ActiveConnectionEventType.FailoverRolledBack, "Proactive switch failed; verified connection retained.");
                return false;
            }
            _connectionMonitor.StopMonitoring();
            if (_dnsLeakGuard != null)
            {
                try { await _dnsLeakGuard.DeactivateAsync(ct); } catch { }
            }
            try { await _modeController.RestoreRoutingAsync(ct); } catch { }
            StopActiveCore();
            var countryContext = !string.IsNullOrWhiteSpace(_autoOptions.RequiredCountryCode)
                ? $"Страна {_autoOptions.RequiredCountryCode}: "
                : string.Empty;
            var errorMsg = _killSwitchEnabled
                ? $"{countryContext}Все резервные серверы не ответили при переключении. Трафик заблокирован (Kill Switch) для защиты от утечек. Нажмите 'Отключить' для снятия блокировки."
                : $"{countryContext}Все резервные серверы не ответили при переключении.";
            TransitionState(ConnectionState.Error, errorMsg);
            await RecordEventAsync(ActiveConnectionEventType.FailoverRolledBack, "All failover candidates failed.");
        }

        return success;
    }

    public Task<IReadOnlyList<ActiveConnectionEvent>> GetRecentEventsAsync(int limit = 50, CancellationToken ct = default)
    {
        return _eventRepo.GetRecentEventsAsync(limit, ct);
    }

    public async Task SetRoutingProfileAsync(string profileId, CancellationToken ct = default)
    {
        _activeRoutingProfileId = profileId;
        _logger?.LogInformation("Routing profile changed to '{ProfileId}'", profileId);

        ProxyNode? activeNode;
        string? activeCoreId;
        lock (_stateLock)
        {
            if ((_status.State != ConnectionState.Connected && _status.State != ConnectionState.Degraded)
                || _status.ActiveNode == null)
                return;
            activeNode = _status.ActiveNode;
            activeCoreId = _status.ActiveCoreId;
        }

        if (activeNode != null)
        {
            _logger?.LogInformation("Reconfiguring active connection {NodeName} with new routing profile {ProfileId}", activeNode.DisplayName, profileId);
            if (!await TryConnectCandidatesSequenceAsync([activeNode], activeCoreId, isFailover: false, verifyCandidate: false, ct))
                throw new InvalidOperationException("Профиль сохранён, но переподключение с новыми правилами не удалось. Проверьте состояние VPN.");
        }
    }

    private async Task<bool> TryConnectCandidatesSequenceAsync(
        IReadOnlyList<ProxyNode> candidates,
        string? preferredCoreId,
        bool isFailover,
        bool verifyCandidate,
        CancellationToken ct,
        IReadOnlyDictionary<string, string?>? preferredCoreIdsByNode = null)
    {
        var attemptLimit = Math.Min(candidates.Count, Math.Clamp(_failoverOptions.MaxCandidatesPerAttempt, 1, 3));
        var swTotal = Stopwatch.StartNew();
        var lastFailure = string.Empty;
        var lastFailureNode = string.Empty;

        CleanupOrphanedCoreProcessesForThisApp();

        for (var i = 0; i < attemptLimit; i++)
        {
            ct.ThrowIfCancellationRequested();
            var candidate = candidates[i];
            if (isFailover && !string.IsNullOrWhiteSpace(_autoOptions.RequiredCountryCode) &&
                !NodeCountry.Matches(candidate, _autoOptions.RequiredCountryCode)) continue;

            TransitionState(ConnectionState.Connecting, $"Подготовка {candidate.DisplayName} ({i + 1}/{attemptLimit})...");

            var candidateCoreId = preferredCoreIdsByNode != null && preferredCoreIdsByNode.TryGetValue(candidate.Id, out var selectedCoreId)
                ? selectedCoreId
                : preferredCoreId;
            var availableDefinitions = _coreRegistry.GetAllDefinitions()
                .Concat(_coreRegistry.GetUniversalCores())
                .Concat(_coreRegistry.GetDedicatedCores())
                .GroupBy(definition => definition.Id, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToList();
            if (!string.IsNullOrWhiteSpace(candidateCoreId) && _coreRegistry.GetDefinition(candidateCoreId) is { } preferredDefinition &&
                availableDefinitions.All(definition => !string.Equals(definition.Id, preferredDefinition.Id, StringComparison.OrdinalIgnoreCase)))
            {
                availableDefinitions.Add(preferredDefinition);
            }

            var coreCandidates = availableDefinitions
                .Where(definition => definition.Enabled)
                .Select(definition => (Definition: definition, Adapter: _coreRegistry.GetAdapter(definition.Id)))
                .Where(candidateCore => candidateCore.Adapter != null &&
                    candidateCore.Adapter.Supports(candidate.Protocol, candidate.Transport, candidate.Security) &&
                    (_modeController.Mode != ConnectionMode.Tun || candidateCore.Adapter.Capabilities.HasFlag(CoreCapabilities.Tun)) &&
                    !string.IsNullOrWhiteSpace(_packageManager.GetCoreExecutablePath(candidateCore.Definition.Id)) &&
                    File.Exists(_packageManager.GetCoreExecutablePath(candidateCore.Definition.Id)))
                .OrderByDescending(candidateCore => string.Equals(candidateCore.Definition.Id, candidateCoreId, StringComparison.OrdinalIgnoreCase))
                .ThenBy(candidateCore => candidateCore.Definition.PriorityOrder)
                .ToList();

            Process? newProc = null;
            IJobObject? newJob = null;
            string? newDir = null;
            int httpPort = 0;
            int socksPort = 0;
            string? coreId = null;
            var error = "No installed core adapter supports this node and connection mode.";
            var ok = false;
            foreach (var coreCandidate in coreCandidates)
            {
                ct.ThrowIfCancellationRequested();
                var prepared = await PrepareAndVerifyCandidateCoreAsync(candidate, coreCandidate.Definition.Id, verifyCandidate, ct);
                (ok, newProc, newJob, newDir, httpPort, socksPort, coreId, error) = prepared;
                if (ok)
                    break;

                _logger?.LogWarning("Core {CoreId} failed connection preparation for node {NodeId}; trying the next compatible installed core.",
                    coreCandidate.Definition.Id, candidate.Id);

                // Each unsuccessful attempt owns its own process, job, directory and ports.
                // Release them before another core overwrites the resource references.
                CleanupCandidateResources(newProc, newJob, newDir, httpPort, socksPort);
                newProc = null;
                newJob = null;
                newDir = null;
                httpPort = socksPort = 0;
            }

            if (ok && newProc != null && isFailover && !string.IsNullOrWhiteSpace(_autoOptions.RequiredCountryCode) &&
                !NodeCountry.Matches(candidate, _autoOptions.RequiredCountryCode))
            {
                CleanupCandidateResources(newProc, newJob, newDir, httpPort, socksPort);
                continue;
            }
            if (ok && newProc != null)
            {
                var routingGateHeld = false;
                var committed = false;
                try
                {
                    await _routingGate.WaitAsync(ct);
                    routingGateHeld = true;
                    ct.ThrowIfCancellationRequested();
                    // Make-Before-Break commit: Switch System Proxy, then stop old core
                    TransitionState(ConnectionState.Connecting, $"Включение локального proxy для {candidate.DisplayName}...");
                    await _modeController.ApplyRoutingAsync(httpPort, socksPort, ct);
                    ct.ThrowIfCancellationRequested();

                    StopActiveCore();

                    lock (_stateLock)
                    {
                        Interlocked.Increment(ref _operationGeneration);
                        _activeProcess = newProc;
                        _activeJobObject = newJob;
                        _activeTempDir = newDir;
                        _activeHttpPort = httpPort;
                        _activeSocksPort = socksPort;
                        _lastSwitchTimestamp = DateTime.UtcNow;
                        _consecutiveMonitorFailures = 0;
                        _activeTrafficVerified = verifyCandidate;

                        _status.ActiveNode = candidate;
                        _status.ActiveCoreId = coreId;
                        _status.LocalHttpPort = httpPort;
                        _status.LocalSocksPort = socksPort;
                        _status.ActiveBinaryPath = coreId != null ? _packageManager.GetCoreExecutablePath(coreId) : null;
                        _status.ConnectedAt = DateTime.UtcNow;
                        _status.State = verifyCandidate ? ConnectionState.Connected : ConnectionState.Verifying;
                        _status.StatusDetails = verifyCandidate
                            ? $"Подключено: {candidate.DisplayName} через {coreId}; HTTP {httpPort}, SOCKS {socksPort}."
                            : $"Прокси запущен: {candidate.DisplayName}. Проверяем доступ к интернету...";
                    }
                    committed = true;

                    if (_dnsLeakGuard != null)
                    {
                        try { await _dnsLeakGuard.ActivateAsync(ct); } catch { }
                    }

                    if (_killSwitchEnabled && _privacyLockService != null)
                    {
                        try
                        {
                            var resolvedIp = await ResolveNodeIpAsync(candidate.Address, ct);
                            if (_privacyLockService.IsActive)
                            {
                                await _privacyLockService.UpdateEntryServerAsync(resolvedIp, ct);
                            }
                            else
                            {
                                await _privacyLockService.EngageAsync(resolvedIp, allowLan: true, ct);
                            }
                            lock (_stateLock) _status.KillSwitchActive = _privacyLockService.IsActive;
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogWarning(ex, "Failed to engage/update Kill Switch for {Address}: {Message}", candidate.Address, ex.Message);
                        }
                    }

                    HookProcessExit(newProc, candidate.Id);
                    StateChanged?.Invoke(CurrentStatus);

                    if (verifyCandidate)
                        await RecordEventAsync(ActiveConnectionEventType.Connected, $"Подключено к {candidate.DisplayName} через {coreId}.", candidate.Id, coreId, (int)swTotal.ElapsedMilliseconds);
                    await PersistDesiredConnectionStateAsync(ConnectionState.Connected, verifyCandidate ? candidate : null, CancellationToken.None);
                    _connectionMonitor.StartMonitoring(httpPort, _failoverOptions);
                    return true;
                }
                catch (Exception ex)
                {
                    if (!committed)
                    {
                        if (routingGateHeld)
                        {
                            try
                            {
                                if (_activeProcess is { HasExited: false } && _activeHttpPort > 0)
                                    await _modeController.ApplyRoutingAsync(_activeHttpPort, _activeSocksPort, CancellationToken.None);
                                else
                                    await _modeController.RestoreRoutingAsync(CancellationToken.None);
                            }
                            catch (Exception restoreError)
                            {
                                _logger?.LogWarning(restoreError, "Failed to roll back routing after a connection attempt.");
                            }
                        }

                        CleanupCandidateResources(newProc, newJob, newDir, httpPort, socksPort);
                        TransitionState(_activeProcess is { HasExited: false } ? (_activeTrafficVerified ? ConnectionState.Connected : ConnectionState.Verifying) :
                            ct.IsCancellationRequested ? ConnectionState.Disconnected : ConnectionState.Error,
                            ct.IsCancellationRequested ? "Подключение отменено." : $"Не удалось включить прокси: {ex.Message}");
                    }
                    throw;
                }
                finally
                {
                    if (routingGateHeld) _routingGate.Release();
                }
            }

            // Candidate failed: clean it up immediately
            CleanupCandidateResources(newProc, newJob, newDir, httpPort, socksPort);
            lastFailure = !string.IsNullOrWhiteSpace(error) ? error : "Unknown verification failure.";
            lastFailureNode = candidate.DisplayName;
            _nodeCooldowns[candidate.Id] = DateTime.UtcNow.Add(_failoverOptions.CooldownGenericFailure);
            await RecordEventAsync(ActiveConnectionEventType.CandidateRejected, $"Candidate {candidate.DisplayName} failed verification: {error}", candidate.Id, coreId);
            if ((IsAutoMode || isFailover) && error == "HTTPS probe through proxy failed." &&
                await _baselineChecker.IsNetworkAvailableAsync(ct))
            {
                await MarkNodeDeadAsync(candidate.Id, !string.IsNullOrWhiteSpace(error) ? error : "Сервер не ответил при подключении");
            }
        }

        if (!isFailover)
        {
            var details = !string.IsNullOrWhiteSpace(lastFailure)
                ? $"All candidate nodes failed connection verification. Last: {lastFailureNode}: {lastFailure}"
                : "All candidate nodes failed connection verification.";
            TransitionState(ConnectionState.Error, details);
        }

        return false;
    }

    private async Task<(bool Success, Process? Proc, IJobObject? Job, string? TempDir, int HttpPort, int SocksPort, string? CoreId, string? Error)>
        PrepareAndVerifyCandidateCoreAsync(ProxyNode node, string? preferredCoreId, bool verifyCandidate, CancellationToken ct)
    {
        if (_modeController is ITunModeController tunController)
        {
            if (!await tunController.HasAdministratorPrivilegesAsync(ct))
                return (false, null, null, null, 0, 0, null,
                    "TUN requires an elevated Windows administrator session. Restart GXBRIEL_VPN and approve the Windows prompt.");

            if (!await tunController.IsWintunInstalledAsync(ct))
                return (false, null, null, null, 0, 0, null,
                    "TUN cannot start because wintun.dll is missing from the installed client.");
        }

        var coreDef = !string.IsNullOrEmpty(preferredCoreId)
            ? _coreRegistry.GetDefinition(preferredCoreId)
            : null;
        if (coreDef == null || _coreRegistry.GetAdapter(coreDef.Id) is not { } preferredAdapter || !preferredAdapter.Supports(node) ||
            _modeController.Mode == ConnectionMode.Tun && !coreDef.Supports(CoreCapabilities.Tun))
        {
            coreDef = _coreRegistry.GetUniversalCores().FirstOrDefault(c =>
                _coreRegistry.GetAdapter(c.Id) is { } adapter && adapter.Supports(node) &&
                (_modeController.Mode != ConnectionMode.Tun || adapter.Capabilities.HasFlag(CoreCapabilities.Tun)));
        }

        if (coreDef == null)
        {
            return (false, null, null, null, 0, 0, null, "No compatible core found for protocol.");
        }

        var adapter = _coreRegistry.GetAdapter(coreDef.Id);
        var binaryPath = _packageManager.GetCoreExecutablePath(coreDef.Id);

        if (adapter == null || string.IsNullOrEmpty(binaryPath) || !File.Exists(binaryPath))
        {
            return (false, null, null, null, 0, 0, coreDef.Id, $"Core '{coreDef.Id}' binary not installed.");
        }

        var (socksPort, httpPort) = await _portAllocator.AllocatePortPairAsync(ct);
        var tempDir = Path.Combine(AppContext.BaseDirectory, "runtime", "temp", "active", Guid.NewGuid().ToString("N"));
        IJobObject? jobObject = null;
        Process? proc = null;

        try
        {
            Directory.CreateDirectory(tempDir);
            jobObject = _jobObjectFactory?.CreateJobObject();

            RoutingProfile? profile = null;
            if (_routingRepo != null)
            {
                try
                {
                    profile = !string.IsNullOrEmpty(_activeRoutingProfileId)
                        ? await _routingRepo.GetProfileByIdAsync(_activeRoutingProfileId, ct)
                        : await _routingRepo.GetDefaultProfileAsync(ct);
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Failed to load routing profile: {Message}", ex.Message);
                }
            }

            profile ??= new RoutingProfile { Id = "direct", Name = "Direct", PresetType = RoutingPresetType.SmartRussia };

            string configJson;
            TransitionState(ConnectionState.Connecting, $"Генерация конфига для {node.DisplayName}...");
            if (_modeController.Mode == ConnectionMode.Tun && adapter.Capabilities.HasFlag(CoreCapabilities.Tun))
            {
                var tunOptions = new TunOptions();
                configJson = await adapter.GenerateTunConfigJsonAsync(node, tunOptions, profile, socksPort, httpPort, httpPort + 2, ct);
            }
            else
            {
                configJson = await adapter.GenerateClientConfigJsonAsync(node, socksPort, httpPort, profile, ct);
            }

            var configPath = Path.Combine(tempDir, "config.json");
            await File.WriteAllTextAsync(configPath, configJson, new UTF8Encoding(false), ct);

            if (verifyCandidate)
            {
                TransitionState(ConnectionState.Connecting, $"Проверка конфига {coreDef.Id}...");
                using var validationCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                validationCts.CancelAfter(TimeSpan.FromSeconds(8));
                (bool isValid, string validateOutput) validation;
                try
                {
                    validation = await adapter.ValidateConfigAsync(binaryPath, configPath, validationCts.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return (false, null, jobObject, tempDir, httpPort, socksPort, coreDef.Id, "Core config validation timed out after 8s.");
                }
                var (isValid, validateOutput) = validation;
                if (!isValid)
                {
                    return (false, null, jobObject, tempDir, httpPort, socksPort, coreDef.Id, $"Config validation failed: {validateOutput}");
                }
            }

            // Ensure Kill Switch allows the new candidate IP before verification probes run
            if (_killSwitchEnabled && _privacyLockService is { IsActive: true })
            {
                try
                {
                    var resolvedIp = await ResolveNodeIpAsync(node.Address, ct);
                    await _privacyLockService.UpdateEntryServerAsync(resolvedIp, ct);
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Could not pre-allow candidate IP in Privacy Lock: {Message}", ex.Message);
                }
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = binaryPath,
                Arguments = string.Format(coreDef.LaunchArgumentsTemplate ?? "run -c {0}", $"\"{configPath}\""),
                WorkingDirectory = tempDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            var binaryDir = Path.GetDirectoryName(binaryPath);
            var assetDir = ResolveAssetDirectory(binaryDir);
            if (!string.IsNullOrEmpty(assetDir))
            {
                startInfo.Environment["XRAY_LOCATION_ASSET"] = assetDir;
                startInfo.Environment["V2RAY_LOCATION_ASSET"] = assetDir;
            }
            if (!string.IsNullOrEmpty(binaryDir))
            {
                var currentPath = startInfo.Environment.TryGetValue("PATH", out var existingPath) ? existingPath : Environment.GetEnvironmentVariable("PATH");
                startInfo.Environment["PATH"] = string.IsNullOrEmpty(currentPath)
                    ? $"{binaryDir};{AppContext.BaseDirectory}"
                    : $"{binaryDir};{AppContext.BaseDirectory};{currentPath}";
            }

            proc = new Process { StartInfo = startInfo };
            TransitionState(ConnectionState.Connecting, $"Запуск {coreDef.Id} для {node.DisplayName}...");
            proc.Start();
            // Drain redirected streams immediately; a full OS pipe can otherwise stall the core before it opens its ports.
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();

            if (OperatingSystem.IsWindows() && jobObject != null)
            {
                jobObject.AssignProcess(proc);
            }

            // Wait for inbound readiness
            TransitionState(ConnectionState.Connecting, $"Ожидание локального порта {httpPort}/{socksPort}...");
            var portReady = await WaitForPortAsync("127.0.0.1", httpPort, proc, TimeSpan.FromSeconds(7), ct);
            if (!portReady || proc.HasExited)
            {
                var err = proc.HasExited
                    ? string.Join(Environment.NewLine, await Task.WhenAll(stdoutTask, stderrTask)).Trim()
                    : $"HTTP port not ready after 7s (http={httpPort}, socks={socksPort})";
                if (string.IsNullOrWhiteSpace(err))
                {
                    err = $"Core exited before inbound became ready (http={httpPort}, socks={socksPort}).";
                }
                return (false, proc, jobObject, tempDir, httpPort, socksPort, coreDef.Id, $"Inbound port failed: {err}");
            }

            if (verifyCandidate)
            {
                // Brief warm-up after inbound port is already listening
                await Task.Delay(150, ct);

                // Real HTTPS Verification through candidate proxy (do not raise monitor events for candidates)
                TransitionState(ConnectionState.Connecting, $"Проверка туннеля через {node.DisplayName}...");
                var verification = await _connectionMonitor.ProbeCurrentConnectionDetailedAsync(httpPort,
                    _failoverOptions.CandidateVerificationTimeoutSeconds, ct);
                if (!verification.IsConnected)
                {
                    return (false, proc, jobObject, tempDir, httpPort, socksPort, coreDef.Id,
                        verification.FailureReason ?? "HTTPS probe through proxy failed.");
                }
            }

            return (true, proc, jobObject, tempDir, httpPort, socksPort, coreDef.Id, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            CleanupCandidateResources(proc, jobObject, tempDir, httpPort, socksPort);
            throw;
        }
        catch (Exception ex)
        {
            return (false, proc, jobObject, tempDir, httpPort, socksPort, coreDef.Id, ex.Message);
        }
    }

    private static IReadOnlyDictionary<string, string?> GetPreferredCoreIds(AutoSelectionResult selection) =>
        selection.RankedCandidates.ToDictionary(candidate => candidate.NodeId, candidate => candidate.SelectedCoreId, StringComparer.Ordinal);

    private static bool IsCoreFailureReason(string reason) =>
        reason.Contains("core", StringComparison.OrdinalIgnoreCase) ||
        reason.Contains("config", StringComparison.OrdinalIgnoreCase) ||
        reason.Contains("inbound", StringComparison.OrdinalIgnoreCase) ||
        reason.Contains("wintun", StringComparison.OrdinalIgnoreCase) ||
        reason.Contains("configure tun interface", StringComparison.OrdinalIgnoreCase) ||
        reason.Contains("port not ready", StringComparison.OrdinalIgnoreCase);

    private void HookProcessExit(Process proc, string nodeId)
    {
        proc.EnableRaisingEvents = true;
        proc.Exited += async (s, e) =>
        {
            lock (_stateLock)
            {
                if (_activeProcess != proc)
                {
                    // Ignore exit events from previous / replaced / stopped processes
                    return;
                }

                if (_status.State is ConnectionState.Stopping or ConnectionState.Disconnected or ConnectionState.Connecting or ConnectionState.FailingOver or ConnectionState.SelectingCandidate)
                {
                    return;
                }
            }

            _logger?.LogWarning("Active core process unexpectedly exited for node {NodeId}.", nodeId);

            // Respect the independent auto-failover setting even on a core crash.
            if (_failoverOptions.EnableAutoFailover)
                await TriggerFailoverAsync("Active core process crashed unexpectedly.");
            else
            {
                _connectionMonitor.StopMonitoring();
                if (!_killSwitchEnabled)
                    await DisconnectAsync();
                TransitionState(ConnectionState.Error, "VPN-ядро остановилось. Автопереключение отключено.");
            }
        };
    }

    private async void OnActiveLatencySampled(int latencyMs)
    {
        var snapshot = CurrentStatus;
        var node = snapshot.ActiveNode;
        if (node == null || _disposed) return;
        await _monitorResultGate.WaitAsync();
        var routingGateHeld = false;
        try
        {
            await _routingGate.WaitAsync();
            routingGateHeld = true;
            bool firstVerification;
            lock (_stateLock)
            {
                if (_disposed || _status.ActiveNode?.Id != node.Id || _status.ConnectedAt != snapshot.ConnectedAt || _status.State is not (ConnectionState.Verifying or ConnectionState.Connected or ConnectionState.Degraded or ConnectionState.Error or ConnectionState.WaitingForNetwork)) return;
                firstVerification = !_activeTrafficVerified;
                _activeTrafficVerified = true;
                _status.CurrentLatencyMs = latencyMs;
                _consecutiveMonitorFailures = 0;
                _consecutiveSlowSamples = latencyMs >= 1500 ? _consecutiveSlowSamples + 1 : 0;
                _status.State = ConnectionState.Connected;
                _status.StatusDetails = $"Подключено: {node.DisplayName}. Доступ через прокси подтверждён ({latencyMs} ms).";
            }
            StateChanged?.Invoke(CurrentStatus);
            if (firstVerification)
            {
                _lastSwitchTimestamp = DateTime.UtcNow;
                await PersistDesiredConnectionStateAsync(ConnectionState.Connected, node, CancellationToken.None);
                await RecordEventAsync(ActiveConnectionEventType.Connected, "Доступ к интернету через прокси подтверждён.", node.Id, snapshot.ActiveCoreId, latencyMs);
            }
            await PersistMonitorSampleAsync(node.Id, true, latencyMs, ProbeFailureType.None, null);

            // Proactive degraded-node performance failover (respecting hold-down & hysteresis)
            if (_consecutiveSlowSamples >= 3 &&
                _failoverOptions.EnableAutoFailover &&
                _autoOptions.Policy?.Preset != AutomationPreset.Manual &&
                (DateTime.UtcNow - _lastSwitchTimestamp) >= _failoverOptions.PerformanceSwitchHoldDown)
            {
                _consecutiveSlowSamples = 0;
                var allNodes = await _subscriptionRepo.GetAllNodesAsync();
                var allHealth = await _healthRepo.GetAllNodeHealthAsync();
                var allSubs = (await _subscriptionRepo.GetAllSubscriptionsAsync()).ToDictionary(s => s.Id, s => s);
                var altCandidates = allNodes.Where(n => n.Id != node.Id).ToList();
                var bestAlt = _nodeSelector.SelectBestNode(altCandidates, allHealth, allSubs, _autoOptions, _modeController.Mode, _nodeCooldowns);
                if (bestAlt.IsSuccess && bestAlt.SelectedNode != null &&
                    allHealth.TryGetValue(bestAlt.SelectedNode.Id, out var altHealth) &&
                    altHealth.Status == NodeHealthStatus.Healthy &&
                    altHealth.MedianRttMs > 0 &&
                    altHealth.MedianRttMs + _failoverOptions.MinimumAbsoluteImprovementMs < latencyMs)
                {
                    // Failover commits routing under the same non-reentrant gate.
                    _routingGate.Release();
                    routingGateHeld = false;
                    await TriggerFailoverCoreAsync($"Проактивное переключение: высокая задержка {latencyMs} ms (альтернатива ~{altHealth.MedianRttMs} ms).", proactive: true, CancellationToken.None);
                }
            }
        }
        catch (Exception ex) { _logger?.LogWarning(ex, "Could not persist active latency."); }
        finally
        {
            if (routingGateHeld) _routingGate.Release();
            _monitorResultGate.Release();
        }
    }

    private async void OnActiveFailureDetected(ProbeFailureType failureType, string error)
    {
        try { await HandleActiveFailureAsync(failureType, error); }
        catch (Exception ex) { _logger?.LogWarning(ex, "Could not process active connection failure."); }
    }

    private async Task HandleActiveFailureAsync(ProbeFailureType failureType, string error)
    {
        var snapshot = CurrentStatus;
        var node = snapshot.ActiveNode;
        if (node == null) return;
        await _monitorResultGate.WaitAsync();
        try
        {
            int failures;
            lock (_stateLock)
            {
                if (_status.ActiveNode?.Id != node.Id || _status.ConnectedAt != snapshot.ConnectedAt || _status.State is not (ConnectionState.Verifying or ConnectionState.Connected or ConnectionState.Degraded or ConnectionState.Error or ConnectionState.WaitingForNetwork)) return;
                failures = ++_consecutiveMonitorFailures;
                _status.State = _activeTrafficVerified ? ConnectionState.Degraded : ConnectionState.Verifying;
                _status.StatusDetails = $"Проверка доступности сервера: {error}";
            }
            StateChanged?.Invoke(CurrentStatus);
            if (failures < _failoverOptions.FailureConfirmationThreshold) return;

            // A local Internet outage must not condemn a remote server.
            if (!await _baselineChecker.IsNetworkAvailableAsync())
            {
                TransitionState(ConnectionState.WaitingForNetwork, "Нет доступа к интернету. Ожидание восстановления сети.");
                return;
            }
            lock (_stateLock)
            {
                if (_status.ActiveNode?.Id != node.Id || _status.ConnectedAt != snapshot.ConnectedAt || _status.State is not (ConnectionState.Degraded or ConnectionState.Verifying)) return;
            }
            await PersistMonitorSampleAsync(node.Id, false, -1, failureType, error);
            if (_failoverOptions.EnableAutoFailover)
                await TriggerFailoverAsync($"Сервер недоступен: {error}");
            else
            {
                if (!_activeTrafficVerified) await DisconnectAsync();
                TransitionState(ConnectionState.Error, "Активный сервер недоступен. Автопереключение отключено.");
            }
        }
        finally { _monitorResultGate.Release(); }
    }

    private async Task PersistMonitorSampleAsync(string nodeId, bool success, int latency, ProbeFailureType failure, string? error)
    {
        await _healthRepo.AddSampleAsync(new NodeHealthSample
        {
            NodeId = nodeId,
            SampledAt = DateTime.UtcNow,
            IsSuccess = success,
            LevelReached = ProbeLevel.HttpThroughProxy,
            HttpLatencyMs = latency,
            TotalLatencyMs = latency,
            FailureType = failure,
            ErrorMessage = error
        });
        var samples = await _healthRepo.GetRecentSamplesAsync(nodeId, TimeSpan.FromHours(24));
        var previous = await _healthRepo.GetNodeHealthAsync(nodeId);
        var health = new HealthAggregator().AggregateSamples(nodeId, samples, previous);
        if (!success)
        {
            // Monitor already confirmed repeated failures before recording this sample.
            health.Status = NodeHealthStatus.Dead;
            health.Score = 0;
            _nodeCooldowns[nodeId] = DateTime.UtcNow.Add(_failoverOptions.CooldownTimeoutFailure);
        }
        else
        {
            _nodeCooldowns.TryRemove(nodeId, out _);
        }
        await _healthRepo.SaveNodeHealthAsync(health);
        ActiveNodeHealthChanged?.Invoke(health);
        if (!success) NodeDeadDetected?.Invoke(nodeId, error ?? "Сервер недоступен");
    }

    private async Task MarkNodeDeadAsync(string nodeId, string reason)
    {
        await PersistMonitorSampleAsync(nodeId, false, -1, ProbeFailureType.ProxyConnectTimeout, reason);
    }

    private void StopActiveCore()
    {
        _connectionMonitor.StopMonitoring();
        Process? procToStop;
        IJobObject? jobToDispose;
        int httpPort;
        int socksPort;
        string? tempDir;

        lock (_stateLock)
        {
            procToStop = _activeProcess;
            _activeProcess = null;
            jobToDispose = _activeJobObject;
            _activeJobObject = null;
            httpPort = _activeHttpPort;
            socksPort = _activeSocksPort;
            _activeHttpPort = 0;
            _activeSocksPort = 0;
            _activeTrafficVerified = false;
            tempDir = _activeTempDir;
            _activeTempDir = null;
            _status.ActiveBinaryPath = null;
            _status.ActiveNode = null;
            _status.ActiveCoreId = null;
            _status.LocalHttpPort = 0;
            _status.LocalSocksPort = 0;
            _status.ConnectedAt = null;
            _status.CurrentLatencyMs = -1;
            _status.CurrentScore = 0;
            _status.CurrentConfidence = 0;
        }

        try
        {
            if (procToStop != null && !procToStop.HasExited)
            {
                procToStop.Kill(entireProcessTree: true);
                procToStop.WaitForExit(1000);
            }
        }
        catch { }

        procToStop?.Dispose();
        jobToDispose?.Dispose();

        if (httpPort > 0 && socksPort > 0)
        {
            _portAllocator.ReleasePortPair(socksPort, httpPort);
        }

        try
        {
            if (!string.IsNullOrEmpty(tempDir) && Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
        catch { }
    }

    private void CleanupCandidateResources(Process? proc, IJobObject? job, string? tempDir, int httpPort, int socksPort)
    {
        try
        {
            if (proc != null && !proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(1500);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Failed to stop candidate core process.");
        }

        try { proc?.Dispose(); } catch { }
        try { job?.Dispose(); } catch { }

        if (httpPort > 0 && socksPort > 0)
        {
            _portAllocator.ReleasePortPair(socksPort, httpPort);
        }

        try
        {
            if (!string.IsNullOrEmpty(tempDir) && Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
        catch { }
    }

    private void CleanupOrphanedCoreProcessesForThisApp()
    {
        if (!OperatingSystem.IsWindows())
            return;

        string baseDir;
        try
        {
            baseDir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        }
        catch
        {
            return;
        }

        var currentProcessId = Environment.ProcessId;
        foreach (var processName in new[] { "xray", "sing-box" })
        {
            foreach (var proc in Process.GetProcessesByName(processName))
            {
                try
                {
                    if (proc.Id == currentProcessId || (_activeProcess != null && proc.Id == _activeProcess.Id))
                        continue;

                    var fileName = proc.MainModule?.FileName;
                    if (string.IsNullOrWhiteSpace(fileName))
                        continue;

                    var fullPath = Path.GetFullPath(fileName);
                    if (!fullPath.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase))
                        continue;

                    _logger?.LogWarning("Stopping orphaned {ProcessName} process from this app directory: {Pid} {Path}", processName, proc.Id, fullPath);
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(3000);
                }
                catch (Exception ex)
                {
                    _logger?.LogDebug(ex, "Failed to inspect or stop orphaned core process {ProcessName}.", processName);
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }
    }

    private void TransitionState(ConnectionState state, string details)
    {
        lock (_stateLock)
        {
            _status.State = state;
            _status.StatusDetails = details;
        }
        StateChanged?.Invoke(CurrentStatus);
    }

    private async Task RecordEventAsync(
        ActiveConnectionEventType type,
        string? reason,
        string? toNodeId = null,
        string? coreId = null,
        int durationMs = 0)
    {
        var ev = new ActiveConnectionEvent
        {
            Timestamp = DateTime.UtcNow,
            EventType = type,
            FromNodeId = _status.ActiveNode?.Id,
            ToNodeId = toNodeId ?? _status.ActiveNode?.Id,
            CoreId = coreId ?? _status.ActiveCoreId,
            Reason = reason,
            DurationMs = durationMs
        };

        EventRecorded?.Invoke(ev);

        try
        {
            await _eventRepo.AddEventAsync(ev);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to persist connection event: {Message}", ex.Message);
        }
    }

    private async Task PersistDesiredConnectionStateAsync(ConnectionState state, ProxyNode? activeNode, CancellationToken ct)
    {
        if (_desiredStateService == null)
            return;

        try
        {
            var desired = await _desiredStateService.GetDesiredStateAsync(ct);
            desired.DesiredVpnState = state;
            desired.DesiredConnectionMode = _modeController.Mode;
            desired.AutoEnabled = IsAutoMode;
            desired.ActiveNodeId = state == ConnectionState.Connected ? activeNode?.Id : null;
            desired.LastKnownWorkingNodeId = activeNode?.Id ?? desired.LastKnownWorkingNodeId;
            desired.SelectedRoutingPreset = _activeRoutingProfileId ?? desired.SelectedRoutingPreset;
            desired.UpdatedAt = DateTime.UtcNow;

            await _desiredStateService.SaveDesiredStateAsync(desired, ct);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to persist desired VPN state {State}: {Message}", state, ex.Message);
        }
    }

    private static async Task<bool> WaitForPortAsync(string host, int port, Process coreProcess, TimeSpan timeout, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var boundedTimeout = TimeSpan.FromSeconds(Math.Clamp(timeout.TotalSeconds, 1, 10));
        while (sw.Elapsed < boundedTimeout)
        {
            ct.ThrowIfCancellationRequested();
            if (coreProcess.HasExited) return false;
            try
            {
                using var tcp = new System.Net.Sockets.TcpClient();
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(100);
                await tcp.ConnectAsync(host, port, cts.Token);
                return true;
            }
            catch
            {
                await Task.Delay(25, ct);
            }
        }
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _connectionMonitor.StopMonitoring();
        CancelPendingResume();
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;

        if (OperatingSystem.IsWindows())
        {
            try
            {
                Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            }
            catch { }
        }

        if (_dnsLeakGuard != null)
        {
            try { _dnsLeakGuard.DeactivateAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
        }

        // Always restore system proxy before stopping the core process,
        // so browsers are not left stuck with a dead proxy after app exit/crash.
        try
        {
            _modeController.RestoreRoutingAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
        catch
        {
            // Best-effort — never throw from Dispose
        }

        StopActiveCore();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _connectionMonitor.StopMonitoring();
        CancelPendingResume();
        await _resumeTask.ConfigureAwait(false);
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;

        if (OperatingSystem.IsWindows())
        {
            try
            {
                Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            }
            catch { }
        }

        _connectionMonitor.Dispose();

        if (_dnsLeakGuard != null)
        {
            try { await _dnsLeakGuard.DeactivateAsync(CancellationToken.None); } catch { }
        }

        try
        {
            await _modeController.RestoreRoutingAsync(CancellationToken.None);
        }
        catch { }

        StopActiveCore();
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) =>
        OnNetworkAddressChanged(sender, EventArgs.Empty);

    private async void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        var revision = Interlocked.Increment(ref _networkAddressChangeCounter);
        var previous = CurrentStatus;
        if (_disposed || _wasConnectedBeforeSleep)
            return;

        if (_pendingNetworkRecoveryAfterSleep && _preSleepNode != null)
        {
            var pendingNode = _preSleepNode;
            var pendingAuto = _preSleepIsAuto;
            try
            {
                await Task.Delay(1200);
                if (_disposed || revision != Volatile.Read(ref _networkAddressChangeCounter) || !_pendingNetworkRecoveryAfterSleep)
                    return;

                var baseline = await _baselineChecker.ProbeBaselineAsync(CancellationToken.None);
                if (!baseline.IsOk) return;

                _pendingNetworkRecoveryAfterSleep = false;
                if (pendingAuto)
                    await ConnectAutoAsync(null, CancellationToken.None);
                else
                    await ConnectNodeAsync(pendingNode.Id, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Deferred post-sleep recovery failed.");
            }
            return;
        }

        if (previous.ActiveNode == null ||
            previous.State is not (ConnectionState.Verifying or ConnectionState.Connected or ConnectionState.Degraded or ConnectionState.WaitingForNetwork))
            return;

        try
        {
            // Windows can emit several address changes for a single adapter switch.
            await Task.Delay(1000);
            var current = CurrentStatus;
            if (_disposed || revision != Volatile.Read(ref _networkAddressChangeCounter) ||
                current.ActiveNode?.Id != previous.ActiveNode.Id || current.ConnectedAt != previous.ConnectedAt ||
                current.State is not (ConnectionState.Verifying or ConnectionState.Connected or ConnectionState.Degraded or ConnectionState.WaitingForNetwork))
                return;

            await _connectionMonitor.ProbeCurrentConnectionAsync(current.LocalHttpPort,
                _failoverOptions.CandidateVerificationTimeoutSeconds, raiseEvents: true);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Connection check after a network change failed.");
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (!OperatingSystem.IsWindows() || _disposed) return;
        try
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Suspend)
            {
                CancelPendingResume();
                _logger?.LogInformation("System entering sleep/suspend. Pausing connection monitoring.");
                lock (_stateLock)
                {
                    if (_status.State is ConnectionState.Verifying or ConnectionState.Connected or ConnectionState.Degraded or ConnectionState.WaitingForNetwork &&
                        _status.ActiveNode != null)
                    {
                        _wasConnectedBeforeSleep = true;
                        _preSleepNode = _status.ActiveNode;
                        _preSleepCoreId = _status.ActiveCoreId;
                        _preSleepIsAuto = IsAutoMode;
                    }
                    else
                    {
                        _wasConnectedBeforeSleep = false;
                        _preSleepNode = null;
                        _preSleepCoreId = null;
                    }
                }
                _connectionMonitor.StopMonitoring();
            }
            else if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            {
                _logger?.LogInformation("System resumed from sleep/hibernation.");
                ProxyNode? nodeToRestore;
                bool isAuto;
                CancellationTokenSource resumeCts;

                lock (_stateLock)
                {
                    if (!_wasConnectedBeforeSleep) return;
                    _wasConnectedBeforeSleep = false;
                    nodeToRestore = _preSleepNode;
                    isAuto = _preSleepIsAuto;
                    _preSleepNode = null;
                    _preSleepCoreId = null;
                    resumeCts = new CancellationTokenSource();
                    _resumeCts = resumeCts;
                }

                if (nodeToRestore == null)
                {
                    CancelPendingResume();
                    resumeCts.Dispose();
                    return;
                }

                _logger?.LogInformation("Restoring connection to {NodeName} after system wake...", nodeToRestore.DisplayName);
                _resumeTask = RestoreAfterResumeAsync(nodeToRestore, isAuto, resumeCts);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error handling PowerModeChanged event.");
        }
    }

    private void OnConnectionCancelled()
    {
        bool hasActiveCore;
        lock (_stateLock) hasActiveCore = _activeProcess is { HasExited: false };
        TransitionState(hasActiveCore ? (_activeTrafficVerified ? ConnectionState.Connected : ConnectionState.Verifying) : ConnectionState.Disconnected, "Подключение отменено.");
    }

    private void CancelPendingResume()
    {
        CancellationTokenSource? pending;
        lock (_stateLock)
        {
            pending = _resumeCts;
            _resumeCts = null;
            _wasConnectedBeforeSleep = false;
            _preSleepNode = null;
            _preSleepCoreId = null;
        }
        try { pending?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task RestoreAfterResumeAsync(ProxyNode node, bool isAuto, CancellationTokenSource resumeCts)
    {
        var ct = resumeCts.Token;
        try
        {
            ct.ThrowIfCancellationRequested();
            TransitionState(ConnectionState.WaitingForNetwork, "Возобновление после спящего режима. Ожидание сети...");
            await Task.Delay(2500, ct).ConfigureAwait(false);

            var networkReady = false;
            for (var i = 0; i < 5; i++)
            {
                var baseline = await _baselineChecker.ProbeBaselineAsync(ct).ConfigureAwait(false);
                if (baseline.IsOk)
                {
                    networkReady = true;
                    break;
                }
                await Task.Delay(1500, ct).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            if (!networkReady)
            {
                lock (_stateLock)
                {
                    _preSleepNode = node;
                    _preSleepIsAuto = isAuto;
                    _pendingNetworkRecoveryAfterSleep = true;
                }
                TransitionState(ConnectionState.WaitingForNetwork, "Сеть недоступна после выхода из сна. Автоподключение при появлении интернета...");
                return;
            }

            _pendingNetworkRecoveryAfterSleep = false;
            if (isAuto)
                await ConnectAutoAsync(null, ct).ConfigureAwait(false);
            else
                await ConnectNodeAsync(node.Id, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to restore connection after resume from sleep.");
        }
        finally
        {
            lock (_stateLock)
            {
                if (ReferenceEquals(_resumeCts, resumeCts)) _resumeCts = null;
            }
            resumeCts.Dispose();
        }
    }

    private static async Task<string> ResolveNodeIpAsync(string address, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(address))
            return address;

        if (System.Net.IPAddress.TryParse(address, out _))
            return address;

        try
        {
            var ips = await System.Net.Dns.GetHostAddressesAsync(address, ct);
            var distinct = ips
                .Where(ip => ip.AddressFamily is System.Net.Sockets.AddressFamily.InterNetwork or System.Net.Sockets.AddressFamily.InterNetworkV6)
                .Select(ip => ip.ToString())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (distinct.Count > 0) return string.Join(",", distinct);
        }
        catch { }

        return address;
    }

    private static string? ResolveAssetDirectory(string? binaryDir)
    {
        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        {
            Path.Combine(baseDir, "runtime", "resources"),
            Path.Combine(baseDir, "runtime", "assets"),
            Path.Combine(baseDir, "assets"),
            binaryDir ?? string.Empty
        };

        foreach (var dir in candidates)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            if (File.Exists(Path.Combine(dir, "geosite.dat")) || File.Exists(Path.Combine(dir, "geoip.dat")))
            {
                return dir;
            }
        }

        return binaryDir;
    }
}
