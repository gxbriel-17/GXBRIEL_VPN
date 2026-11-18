using System.Collections.Concurrent;
using System.Net;
using System.Diagnostics;
using System.Net.NetworkInformation;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace GXBRIEL.VPN.Application.PrivateRoute;

public sealed class PrivateRouteOrchestrator : IPrivateRouteOrchestrator
{
    private readonly ISubscriptionRepository _subscriptionRepo;
    private readonly IPrivateRouteCompatibilityEvaluator _compatibilityEvaluator;
    private readonly IPrivateRouteConfigBuilder _configBuilder;
    private readonly ITorRuntimeManager _torManager;
    private readonly IPrivacyLockService _privacyLockService;
    private readonly IPrivateRouteHealthService _healthService;
    private readonly IDnsLeakGuard _dnsLeakGuard;
    private readonly ICorePackageManager _packageManager;
    private readonly IPortAllocator? _portAllocator;
    private readonly ISystemProxyManager? _proxyManager;
    private readonly IJobObjectFactory? _jobObjectFactory;
    private readonly PrivateRouteOptions _options;
    private readonly ILogger<PrivateRouteOrchestrator>? _logger;

    private readonly object _stateLock = new();
    private readonly HashSet<string> _failedNodeIds = new();
    private readonly ConcurrentDictionary<string, IPAddress> _entryAddressCache = new(StringComparer.OrdinalIgnoreCase);
    private PrivateRouteStatus _status = new();
    private Process? _activeSingBoxProcess;
    private IJobObject? _jobObject;
    private string? _activeConfigFile;
    private int _activeSocksPort = 17480;
    private bool _disposed;
    private CancellationTokenSource? _connectionCts;

    public event Action<PrivateRouteStatus>? StateChanged;

    public PrivateRouteStatus CurrentStatus
    {
        get
        {
            lock (_stateLock)
            {
                return new PrivateRouteStatus
                {
                    State = _status.State,
                    EntryNodeId = _status.EntryNodeId,
                    EntryNodeAddress = _status.EntryNodeAddress,
                    EntryNodeDisplayName = _status.EntryNodeDisplayName,
                    EntryNodeCountry = _status.EntryNodeCountry,
                    EntryProtocol = _status.EntryProtocol,
                    EntryConnected = _status.EntryConnected,
                    TorBootstrapPercent = _status.TorBootstrapPercent,
                    TorVerified = _status.TorVerified,
                    TorExitIp = _status.TorExitIp,
                    TorExitCountry = _status.TorExitCountry,
                    LastTorVerificationAt = _status.LastTorVerificationAt,
                    DnsProtected = _status.DnsProtected,
                    PrivacyLockActive = _status.PrivacyLockActive,
                    StatusMessage = _status.StatusMessage,
                    LastError = _status.LastError,
                    RecoveryAttempt = _status.RecoveryAttempt,
                    UpdatedAt = _status.UpdatedAt
                };
            }
        }
    }

    public PrivateRouteOrchestrator(
        ISubscriptionRepository subscriptionRepo,
        IPrivateRouteCompatibilityEvaluator compatibilityEvaluator,
        IPrivateRouteConfigBuilder configBuilder,
        ITorRuntimeManager torManager,
        IPrivacyLockService privacyLockService,
        IPrivateRouteHealthService healthService,
        IDnsLeakGuard dnsLeakGuard,
        ICorePackageManager packageManager,
        IPortAllocator? portAllocator = null,
        ISystemProxyManager? proxyManager = null,
        IJobObjectFactory? jobObjectFactory = null,
        PrivateRouteOptions? options = null,
        ILogger<PrivateRouteOrchestrator>? logger = null)
    {
        _subscriptionRepo = subscriptionRepo;
        _compatibilityEvaluator = compatibilityEvaluator;
        _configBuilder = configBuilder;
        _torManager = torManager;
        _privacyLockService = privacyLockService;
        _healthService = healthService;
        _dnsLeakGuard = dnsLeakGuard;
        _packageManager = packageManager;
        _portAllocator = portAllocator;
        _proxyManager = proxyManager;
        _jobObjectFactory = jobObjectFactory;
        try
        {
            _jobObject = _jobObjectFactory?.CreateJobObject();
        }
        catch { }
        _options = options ?? new PrivateRouteOptions();
        _logger = logger;

        CleanupTempConfigFiles();
        SubscribeSystemEvents();
    }

    public async Task StartAsync(string? entryNodeId = null, CancellationToken ct = default)
    {
        _connectionCts?.Cancel();
        _connectionCts?.Dispose();
        _connectionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _connectionCts.Token;

        lock (_stateLock)
        {
            if (_status.RecoveryAttempt == 0)
            {
                _failedNodeIds.Clear();
            }
        }

        await StartAttemptAsync(entryNodeId, token);
    }

    // Retries share the connection token. Re-entering StartAsync would cancel it.
    private async Task StartAttemptAsync(string? entryNodeId, CancellationToken token)
    {
        lock (_stateLock)
        {
            _status.EntryConnected = false;
            _status.TorVerified = false;
            _status.TorBootstrapPercent = 0;
            _status.TorExitIp = null;
            _status.TorExitCountry = null;
        }
        TransitionState(PrivateRouteState.Preparing, "Preparing Private Route subsystem...");

        try
        {
            // 0. Clean stale Tor and sing-box processes / lock files
            await StopSingBoxProcessAsync();
            _torManager.CleanStaleState();

            // 1. Locate Tor runtime
            var torExe = _torManager.LocateExecutable();
            if (string.IsNullOrEmpty(torExe) || !File.Exists(torExe))
            {
                TransitionError(PrivateRouteState.Failed, PrivateRouteErrorCategory.TorRuntimeMissing, "Tor executable (tor.exe) not found.");
                return;
            }

            var torDataDir = _torManager.GetDataDirectory();
            var (geoIpPath, geoIpv6Path) = _torManager.LocateGeoIpFiles();

            // 2. Select Entry Node
            TransitionState(PrivateRouteState.SelectingEntryNode, "Selecting compatible VPN entry node...");
            var entryNode = await ResolveEntryNodeAsync(entryNodeId, token);
            if (entryNode == null)
            {
                TransitionError(PrivateRouteState.Failed, PrivateRouteErrorCategory.UnsupportedNode, "No compatible VPN entry node found.");
                return;
            }

            var effectiveNode = entryNode.Clone();
            if (string.IsNullOrWhiteSpace(effectiveNode.Sni))
            {
                effectiveNode.Sni = entryNode.Address;
            }
            if (string.IsNullOrWhiteSpace(effectiveNode.Host))
            {
                effectiveNode.Host = entryNode.Address;
            }

            if (!System.Net.IPAddress.TryParse(entryNode.Address, out _))
            {
                try
                {
                    var address = await ResolveEntryAddressAsync(entryNode.Address, token);
                    effectiveNode.Address = address?.ToString()
                        ?? throw new InvalidOperationException("Entry address is unavailable under Privacy Lock.");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger?.LogWarning(ex, "Failed to resolve entry domain {Domain}. Marking node as failed.", entryNode.Address);
                    if (!string.IsNullOrEmpty(entryNode.Id))
                    {
                        _failedNodeIds.Add(entryNode.Id);
                    }
                    int currentAttempt;
                    lock (_stateLock)
                    {
                        _status.RecoveryAttempt++;
                        currentAttempt = _status.RecoveryAttempt;
                    }
                    if (currentAttempt <= _options.MaxRecoveryAttempts && !token.IsCancellationRequested)
                    {
                        TransitionState(PrivateRouteState.Reconnecting,
                            $"Не удалось разрешить адрес {entryNode.Address}. Переключение на резервный сервер...");
                        await Task.Delay(1000, token);
                        await StartAttemptAsync(null, token);
                        return;
                    }
                    TransitionError(PrivateRouteState.Failed, PrivateRouteErrorCategory.UnsupportedNode, $"DNS resolution failed for entry node: {entryNode.Address}");
                    return;
                }
            }

            lock (_stateLock)
            {
                _status.EntryNodeId = entryNode.Id;
                _status.EntryNodeAddress = effectiveNode.Address;
                _status.EntryNodeDisplayName = !string.IsNullOrWhiteSpace(entryNode.Remark) ? entryNode.Remark : $"{entryNode.Address}:{entryNode.Port}";
                _status.EntryNodeCountry = entryNode.CountryCode;
                _status.EntryProtocol = entryNode.Protocol;
            }

            // 3. Engage Privacy Lock (Fail-Closed BEFORE any network traffic)
            _logger?.LogInformation("Engaging Privacy Lock for entry IP {Address}", effectiveNode.Address);
            if (_privacyLockService.IsActive)
                await _privacyLockService.UpdateEntryServerAsync(effectiveNode.Address, token);
            else
                await _privacyLockService.EngageAsync(effectiveNode.Address, _options.AllowLan, token);
            lock (_stateLock) _status.PrivacyLockActive = _privacyLockService.IsActive;

            // 4. Activate DNS Leak Guard
            await _dnsLeakGuard.ActivateAsync(token);
            lock (_stateLock) _status.DnsProtected = _dnsLeakGuard.IsActive;

            // 5. Build sing-box configuration
            TransitionState(PrivateRouteState.StartingVpn, "Connecting to VPN entry node...");
            if (_portAllocator != null)
            {
                var ports = await _portAllocator.AllocatePortsAsync(1, token);
                _activeSocksPort = ports.Count > 0 ? ports[0] : 17480;
            }
            else
            {
                _activeSocksPort = 17480;
            }

            var configJson = await _configBuilder.BuildConfigJsonAsync(
                effectiveNode,
                _activeSocksPort,
                torExe,
                torDataDir,
                _options.AllowLan,
                geoIpPath,
                geoIpv6Path,
                token);

            var tempConfigDir = Path.Combine(Path.GetTempPath(), "GXBRIEL_VPN_PR");
            Directory.CreateDirectory(tempConfigDir);
            _activeConfigFile = Path.Combine(tempConfigDir, $"singbox_pr_{Guid.NewGuid():N}.json");
            await File.WriteAllTextAsync(_activeConfigFile, configJson, token);

            // 6. Validate configuration
            var (isValid, validationOutput) = await _configBuilder.ValidateConfigAsync(_activeConfigFile, token);
            if (!isValid)
            {
                await CleanupFailedStartupAsync(CancellationToken.None);
                TransitionError(PrivateRouteState.Failed, PrivateRouteErrorCategory.ConfigInvalid, $"Config validation failed: {validationOutput}");
                return;
            }

            // 7. Start sing-box orchestrating Tor over VPN
            TransitionState(PrivateRouteState.StartingTor, "Starting privacy network...");
            var singBoxExe = _packageManager.GetCoreExecutablePath("sing-box");
            if (string.IsNullOrEmpty(singBoxExe) || !File.Exists(singBoxExe))
            {
                await CleanupFailedStartupAsync(CancellationToken.None);
                TransitionError(PrivateRouteState.Failed, PrivateRouteErrorCategory.SingBoxMissing, "sing-box executable not found.");
                return;
            }

            await StartSingBoxProcessAsync(singBoxExe, _activeConfigFile);

            // 8. Monitor Tor bootstrap (0% -> 100%)
            TransitionState(PrivateRouteState.TorBootstrapping, "Building private route (Tor circuit bootstrap)...");
            var bootstrapped = await WaitForBootstrapAsync(token);
            if (!bootstrapped)
            {
                _logger?.LogWarning("Tor bootstrap failed/stalled for entry node {Id} ({Remark}).", effectiveNode.Id, effectiveNode.Remark);

                await StopSingBoxProcessAsync();
                _torManager.CleanStaleState();

                if (!string.IsNullOrEmpty(effectiveNode.Id))
                {
                    _failedNodeIds.Add(effectiveNode.Id);
                }

                int currentAttempt;
                lock (_stateLock)
                {
                    _status.RecoveryAttempt++;
                    currentAttempt = _status.RecoveryAttempt;
                }

                if (currentAttempt <= _options.MaxRecoveryAttempts && !token.IsCancellationRequested)
                {
                    TransitionState(PrivateRouteState.Reconnecting,
                        $"Сервер {effectiveNode.Remark} недоступен. Переключение на резервный сервер (попытка {currentAttempt}/{_options.MaxRecoveryAttempts})...");

                    await Task.Delay(1500, token);
                    await StartAttemptAsync(null, token);
                    return;
                }

                await CleanupFailedStartupAsync(CancellationToken.None);
                TransitionError(PrivateRouteState.Failed, PrivateRouteErrorCategory.TorBootstrapTimeout, "Не удалось построить цепь Tor через доступные серверы. Проверьте подписки или выберите другой узел.");
                return;
            }

            lock (_stateLock)
            {
                _status.EntryConnected = true;
                _status.TorBootstrapPercent = 100;
            }

            // 9. Verify Route End-to-End
            TransitionState(PrivateRouteState.VerifyingRoute, "Проверка интернет-связности через Tor...");
            var health = await _healthService.CheckAsync(_activeSocksPort, token);
            if (!health.AllHealthy)
            {
                await StopSingBoxProcessAsync();
                _torManager.CleanStaleState();
                if (!string.IsNullOrEmpty(effectiveNode.Id)) _failedNodeIds.Add(effectiveNode.Id);

                int currentAttempt;
                lock (_stateLock) { _status.RecoveryAttempt++; currentAttempt = _status.RecoveryAttempt; }
                if (currentAttempt <= _options.MaxRecoveryAttempts && !token.IsCancellationRequested)
                {
                    TransitionState(PrivateRouteState.Reconnecting, $"Верификация маршрута не удалась. Переключение на резервный сервер ({currentAttempt}/{_options.MaxRecoveryAttempts})...");
                    await Task.Delay(1500, token);
                    await StartAttemptAsync(null, token);
                    return;
                }

                await CleanupFailedStartupAsync(CancellationToken.None);
                TransitionError(PrivateRouteState.Blocked, PrivateRouteErrorCategory.TorRouteVerifyFailed, health.InternetFailureReason ?? "End-to-end verification failed.");
                return;
            }

            TransitionState(PrivateRouteState.VerifyingRoute, "Подтверждение Tor-выхода (проверка IP)...");
            var torVerify = await _healthService.VerifyTorAsync(_activeSocksPort, token);
            if (!torVerify.IsVerified)
            {
                await StopSingBoxProcessAsync();
                _torManager.CleanStaleState();
                if (!string.IsNullOrEmpty(effectiveNode.Id)) _failedNodeIds.Add(effectiveNode.Id);

                int currentAttempt;
                lock (_stateLock) { _status.RecoveryAttempt++; currentAttempt = _status.RecoveryAttempt; }
                if (currentAttempt <= _options.MaxRecoveryAttempts && !token.IsCancellationRequested)
                {
                    TransitionState(PrivateRouteState.Reconnecting, $"Сбой Tor-выхода на узле {effectiveNode.Remark}. Переключение на резерв ({currentAttempt}/{_options.MaxRecoveryAttempts})...");
                    await Task.Delay(1500, token);
                    await StartAttemptAsync(null, token);
                    return;
                }

                await CleanupFailedStartupAsync(CancellationToken.None);
                TransitionError(PrivateRouteState.Blocked, PrivateRouteErrorCategory.TorRouteVerifyFailed, torVerify.FailureReason ?? "Failed to verify Tor exit.");
                return;
            }

            // 10. SUCCESS -> Connected
            lock (_stateLock)
            {
                _status.State = PrivateRouteState.Connected;
                _status.TorVerified = true;
                _status.TorExitIp = torVerify.ExitIp;
                _status.TorExitCountry = torVerify.ExitCountry;
                _status.LastTorVerificationAt = DateTime.UtcNow;
                _status.StatusMessage = "Protected (VPN + Tor)";
                _status.LastError = PrivateRouteErrorCategory.None;
                _status.RecoveryAttempt = 0;
                _status.UpdatedAt = DateTime.UtcNow;
            }

            _logger?.LogInformation("Private Route CONNECTED successfully. Tor Exit IP: {ExitIp}", torVerify.ExitIp);

            if (_proxyManager != null)
            {
                try
                {
                    await _proxyManager.ApplyProxyAsync(_activeSocksPort, _activeSocksPort, null, token);
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Failed to apply Windows system proxy for Private Route.");
                }
            }

            NotifyStateChanged();
        }
        catch (OperationCanceledException)
        {
            _logger?.LogInformation("Private Route startup canceled.");
            await StopAsync();
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Unexpected error during Private Route startup.");
            await CleanupFailedStartupAsync(CancellationToken.None);
            TransitionError(PrivateRouteState.Failed, PrivateRouteErrorCategory.Unknown, ex.Message);
        }
    }

    private async Task CleanupFailedStartupAsync(CancellationToken ct = default)
    {
        await StopSingBoxProcessAsync();
        _torManager.CleanStaleState();

        if (_proxyManager != null)
        {
            try { await _proxyManager.RestoreSnapshotAsync(null, ct); } catch { }
        }

        if (!string.IsNullOrEmpty(_activeConfigFile) && File.Exists(_activeConfigFile))
        {
            try { File.Delete(_activeConfigFile); } catch { }
            _activeConfigFile = null;
        }

        try
        {
            await _dnsLeakGuard.DeactivateAsync(ct);
        }
        catch { }

        try
        {
            await _privacyLockService.DisengageAsync(ct);
        }
        catch { }

        if (_portAllocator != null && _activeSocksPort > 0)
        {
            try { _portAllocator.ReleasePorts(new[] { _activeSocksPort }); } catch { }
        }

        lock (_stateLock)
        {
            _status.PrivacyLockActive = _privacyLockService.IsActive;
            _status.DnsProtected = _dnsLeakGuard.IsActive;
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        TransitionState(PrivateRouteState.Stopping, "Stopping Private Route...");

        _connectionCts?.Cancel();

        // 0. Restore system proxy
        if (_proxyManager != null)
        {
            try { await _proxyManager.RestoreSnapshotAsync(null, ct); } catch { }
        }

        // 1. Stop sing-box and Tor process
        await StopSingBoxProcessAsync();
        _torManager.CleanStaleState();

        // 2. Clean up temporary config file
        if (!string.IsNullOrEmpty(_activeConfigFile) && File.Exists(_activeConfigFile))
        {
            try { File.Delete(_activeConfigFile); } catch { }
            _activeConfigFile = null;
        }

        // 3. Deactivate DNS protection
        try
        {
            await _dnsLeakGuard.DeactivateAsync(ct);
        }
        catch { }

        // 4. Disengage Privacy Lock
        try
        {
            await _privacyLockService.DisengageAsync(ct);
        }
        catch { }

        // 5. Release allocated port
        if (_portAllocator != null && _activeSocksPort > 0)
        {
            try { _portAllocator.ReleasePorts(new[] { _activeSocksPort }); } catch { }
        }

        _failedNodeIds.Clear();

        lock (_stateLock)
        {
            _status.State = PrivateRouteState.Disabled;
            _status.EntryConnected = false;
            _status.TorVerified = false;
            _status.TorExitIp = null;
            _status.TorExitCountry = null;
            _status.PrivacyLockActive = false;
            _status.DnsProtected = false;
            _status.TorBootstrapPercent = 0;
            _status.StatusMessage = "Private Route disabled.";
            _status.LastError = PrivateRouteErrorCategory.None;
            _status.RecoveryAttempt = 0;
            _status.UpdatedAt = DateTime.UtcNow;
        }

        _logger?.LogInformation("Private Route STOPPED successfully.");
        NotifyStateChanged();
    }

    public async Task TriggerRecoveryAsync(string reason, CancellationToken ct = default)
    {
        _logger?.LogWarning("Triggering Private Route recovery. Reason: {Reason}", reason);

        // FAIL-CLOSED: Immediately ensure traffic is blocked
        if (_proxyManager != null)
        {
            try { await _proxyManager.RestoreSnapshotAsync(null, ct); } catch { }
        }

        TransitionState(PrivateRouteState.Blocked, $"Protected traffic blocked: {reason}. Recovering...");

        lock (_stateLock)
        {
            _status.RecoveryAttempt++;
        }

        if (_status.RecoveryAttempt > _options.MaxRecoveryAttempts)
        {
            _logger?.LogError("Exceeded maximum recovery attempts ({Max}). Transitioning to Failed.", _options.MaxRecoveryAttempts);
            TransitionError(PrivateRouteState.Failed, PrivateRouteErrorCategory.EntryNodeFailed, "Private Route recovery failed after multiple attempts.");
            return;
        }

        await Task.Delay(_options.RecoveryDelay, ct);

        // Auto-select another compatible node (excluding the failed one)
        TransitionState(PrivateRouteState.Reconnecting, $"Reconnecting via alternate entry node (attempt {_status.RecoveryAttempt})...");
        await StartAsync(null, ct);
    }

    public async Task<PrivateRouteDiagnosticReport> RunDiagnosticsAsync(CancellationToken ct = default)
    {
        var report = new PrivateRouteDiagnosticReport();

        // Check 1: Tor runtime
        report.TorRuntimeAvailable = await _torManager.IsRuntimeAvailableAsync(ct);
        report.TorVersion = await _torManager.GetVersionAsync(ct);
        if (!report.TorRuntimeAvailable) report.Failures.Add("Tor runtime executable is missing or invalid.");

        // Check 2: sing-box available
        var singBoxExe = _packageManager.GetCoreExecutablePath("sing-box");
        report.SingBoxAvailable = !string.IsNullOrEmpty(singBoxExe) && File.Exists(singBoxExe);
        if (!report.SingBoxAvailable) report.Failures.Add("sing-box executable is missing.");

        // Check 3: Entry node compatibility
        var allNodes = await _subscriptionRepo.GetAllNodesAsync(ct);
        var compatibleNodes = _compatibilityEvaluator.FilterAndRank(allNodes);
        report.EntryCompatible = compatibleNodes.Count > 0;
        if (!report.EntryCompatible) report.Failures.Add("No compatible entry nodes found in subscriptions.");

        // Check 4 & 5: Current connection states
        lock (_stateLock)
        {
            report.EntryConnected = _status.EntryConnected;
            report.TorBootstrapped = _status.TorBootstrapPercent >= 100;
            report.DnsProtected = _status.DnsProtected;
            report.TorVerified = _status.TorVerified;
            report.ExitIp = _status.TorExitIp;
            report.ExitCountry = _status.TorExitCountry;
            report.ExitIpObtained = !string.IsNullOrWhiteSpace(_status.TorExitIp);
            report.PrivacyLockActive = _status.PrivacyLockActive;
            report.RouteIntegrityOk = _status.State == PrivateRouteState.Connected;
        }

        return report;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        UnsubscribeSystemEvents();
        await StopAsync();
        try
        {
            _jobObject?.Dispose();
            _jobObject = null;
        }
        catch { }
    }

    private async Task<ProxyNode?> ResolveEntryNodeAsync(string? nodeId, CancellationToken ct)
    {
        // 1. If a specific node was requested by caller
        if (!string.IsNullOrWhiteSpace(nodeId))
        {
            var node = await _subscriptionRepo.GetNodeByIdAsync(nodeId, ct);
            if (node != null && _compatibilityEvaluator.Evaluate(node).IsCompatible && !_failedNodeIds.Contains(node.Id))
            {
                var address = await ResolveEntryAddressAsync(node.Address, ct);
                if (address != null)
                {
                    return node;
                }
                _logger?.LogWarning("Requested entry node {Id} ({Remark}) address {Address} could not be resolved. Falling back to pool.",
                    node.Id, node.Remark, node.Address);
            }
        }

        // 2. Filter & rank compatible nodes from subscription pool, excluding failed nodes
        var allNodes = await _subscriptionRepo.GetAllNodesAsync(ct);
        var ranked = _compatibilityEvaluator.FilterAndRank(allNodes)
            .Where(n => !_failedNodeIds.Contains(n.Id))
            .ToList();

        // Direct probes are blocked by the existing entry allowlist. Keep the lock
        // engaged and let bootstrap verify the next entry after updating that allowlist.
        if (_privacyLockService.IsActive)
        {
            foreach (var candidate in ranked)
            {
                ct.ThrowIfCancellationRequested();
                if (await ResolveEntryAddressAsync(candidate.Address, ct) != null)
                    return candidate;
            }
            return null;
        }

        _logger?.LogInformation("Testing reachability for top entry node candidates out of {Count}...", ranked.Count);

        // Test top candidates (up to 20) with fast parallel batch TCP probes
        var candidatesToTest = ranked.Take(20).ToList();
        const int batchSize = 5;

        for (int i = 0; i < candidatesToTest.Count; i += batchSize)
        {
            ct.ThrowIfCancellationRequested();
            var batch = candidatesToTest.Skip(i).Take(batchSize).ToList();

            var probeTasks = batch.Select(async candidate =>
            {
                var reachable = await IsNodeReachableAsync(candidate.Address, candidate.Port, 1200, ct);
                return (Candidate: candidate, Reachable: reachable);
            }).ToList();

            var results = await Task.WhenAll(probeTasks);
            foreach (var res in results)
            {
                if (res.Reachable)
                {
                    _logger?.LogInformation("Selected live entry node: {Remark} ({Address}:{Port})", res.Candidate.Remark, res.Candidate.Address, res.Candidate.Port);
                    return res.Candidate;
                }

                _failedNodeIds.Add(res.Candidate.Id);
            }
        }

        // Return first untried candidate if any remain beyond top 20, or null
        return ranked.Skip(20).FirstOrDefault(n => !_failedNodeIds.Contains(n.Id));
    }

    private async Task<IPAddress?> ResolveEntryAddressAsync(string host, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (IPAddress.TryParse(host, out var literal)) return literal;
        if (_entryAddressCache.TryGetValue(host, out var cached)) return cached;
        // Never reopen system DNS while the private route is isolated.
        if (_privacyLockService.IsActive) return null;
        try
        {
            var dnsTask = Dns.GetHostAddressesAsync(host, ct);
            var completed = await Task.WhenAny(dnsTask, Task.Delay(1500, ct));
            if (completed != dnsTask) return null;
            var addresses = await dnsTask;
            var address = addresses.FirstOrDefault(ip => ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                ?? addresses.FirstOrDefault();
            if (address != null) _entryAddressCache[host] = address;
            return address;
        }
        catch
        {
            return null;
        }
    }

    private async Task<bool> IsNodeReachableAsync(string host, int port, int timeoutMs = 1200, CancellationToken ct = default)
    {
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            var address = await ResolveEntryAddressAsync(host, ct);
            if (address == null) return false;
            var connectTask = client.ConnectAsync(address, port, ct).AsTask();
            var completed = await Task.WhenAny(connectTask, Task.Delay(timeoutMs, ct));
            if (completed == connectTask && !connectTask.IsFaulted && !connectTask.IsCanceled)
            {
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private Task StartSingBoxProcessAsync(string binaryPath, string configPath)
    {
        var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = binaryPath,
                Arguments = $"run -c \"{configPath}\" --disable-color",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            },
            EnableRaisingEvents = true
        };

        proc.OutputDataReceived += (_, args) =>
        {
            if (!string.IsNullOrWhiteSpace(args.Data))
            {
                ProcessCoreLog(args.Data);
            }
        };

        proc.ErrorDataReceived += (_, args) =>
        {
            if (!string.IsNullOrWhiteSpace(args.Data))
            {
                ProcessCoreLog(args.Data);
            }
        };

        proc.Exited += async (_, _) =>
        {
            _logger?.LogWarning("sing-box process exited unexpectedly with code {Code}", proc.ExitCode);
            if (CurrentStatus.State == PrivateRouteState.Connected)
            {
                await TriggerRecoveryAsync($"Core process died (exit code {proc.ExitCode})");
            }
        };

        proc.Start();
        try
        {
            _jobObject?.AssignProcess(proc);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to assign sing-box process to JobObject.");
        }
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        _activeSingBoxProcess = proc;
        return Task.CompletedTask;
    }

    private void ProcessCoreLog(string logLine)
    {
        // Tor bootstrap progress pattern matching
        if (logLine.Contains("bootstrapped", StringComparison.OrdinalIgnoreCase))
        {
            // Example: "bootstrapped 45%"
            var match = System.Text.RegularExpressions.Regex.Match(logLine, @"bootstrapped\s+(\d+)%", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (match.Success && int.TryParse(match.Groups[1].Value, out var percent))
            {
                lock (_stateLock)
                {
                    _status.TorBootstrapPercent = percent;
                    _status.StatusMessage = $"Building private route (Tor {percent}%)...";
                }
                NotifyStateChanged();
            }
        }
    }

    private async Task<bool> WaitForBootstrapAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var timeout = TimeSpan.FromSeconds(_options.TorBootstrapTimeoutSeconds);

        while (sw.Elapsed < timeout && !ct.IsCancellationRequested)
        {
            int currentPercent;
            lock (_stateLock)
            {
                currentPercent = _status.TorBootstrapPercent;
                if (currentPercent >= 100)
                    return true;
            }

            if (_activeSingBoxProcess != null && _activeSingBoxProcess.HasExited)
            {
                _logger?.LogError("sing-box exited before Tor completed bootstrap.");
                return false;
            }

            // Descriptor downloads can legitimately keep the same percentage for
            // over a minute. Honor the configured bootstrap timeout instead of
            // aborting a working entry after 25 seconds without a percentage change.

            // Probe after 5 seconds in case Tor bootstrapped silently
            if (sw.Elapsed > TimeSpan.FromSeconds(5))
            {
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(4000);
                    var health = await _healthService.CheckAsync(_activeSocksPort, cts.Token);
                    if (health.AllHealthy)
                    {
                        lock (_stateLock)
                        {
                            _status.TorBootstrapPercent = 100;
                        }
                        return true;
                    }
                }
                catch { }
            }

            await Task.Delay(1000, ct);
        }

        ct.ThrowIfCancellationRequested();
        return false;
    }

    private async Task StopSingBoxProcessAsync()
    {
        if (_activeSingBoxProcess != null)
        {
            try
            {
                if (!_activeSingBoxProcess.HasExited)
                {
                    _activeSingBoxProcess.Kill(entireProcessTree: true);
                    await _activeSingBoxProcess.WaitForExitAsync();
                }
            }
            catch { }
            finally
            {
                _activeSingBoxProcess.Dispose();
                _activeSingBoxProcess = null;
            }
        }
    }

    private void TransitionState(PrivateRouteState newState, string message)
    {
        lock (_stateLock)
        {
            _status.State = newState;
            _status.StatusMessage = message;
            _status.UpdatedAt = DateTime.UtcNow;
            if (newState is PrivateRouteState.Preparing
                or PrivateRouteState.Reconnecting
                or PrivateRouteState.SelectingEntryNode
                or PrivateRouteState.StartingVpn
                or PrivateRouteState.StartingTor
                or PrivateRouteState.Disabled
                or PrivateRouteState.Failed
                or PrivateRouteState.Blocked)
            {
                _status.TorBootstrapPercent = 0;
            }
        }
        _logger?.LogInformation("Private Route state transition -> {State}: {Message}", newState, message);
        NotifyStateChanged();
    }

    private void TransitionError(PrivateRouteState newState, PrivateRouteErrorCategory category, string message)
    {
        lock (_stateLock)
        {
            _status.State = newState;
            _status.LastError = category;
            _status.StatusMessage = message;
            _status.UpdatedAt = DateTime.UtcNow;
        }
        _logger?.LogError("Private Route error: [{Category}] {Message}", category, message);
        NotifyStateChanged();
    }

    private void NotifyStateChanged()
    {
        var snapshot = CurrentStatus;
        StateChanged?.Invoke(snapshot);
    }

    private void SubscribeSystemEvents()
    {
        if (OperatingSystem.IsWindows())
        {
            NetworkChange.NetworkAddressChanged += OnNetworkChanged;
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }
    }

    private void UnsubscribeSystemEvents()
    {
        if (OperatingSystem.IsWindows())
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        }
    }

    private async void OnNetworkChanged(object? sender, EventArgs e)
    {
        try
        {
            if (CurrentStatus.State == PrivateRouteState.Connected)
            {
                _logger?.LogInformation("Network change detected (IP address change). Re-engaging lock and triggering recovery.");
                await TriggerRecoveryAsync("Network adapter configuration changed");
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error handling network change event.");
        }
    }

    private async void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        try
        {
            if (CurrentStatus.State == PrivateRouteState.Connected && !e.IsAvailable)
            {
                _logger?.LogWarning("Network connection lost. Blocking traffic.");
                TransitionState(PrivateRouteState.Blocked, "Network connection lost. Protected traffic blocked.");
            }
            else if (CurrentStatus.State == PrivateRouteState.Blocked && e.IsAvailable)
            {
                _logger?.LogInformation("Network connection restored. Recovering Private Route...");
                await TriggerRecoveryAsync("Network connection restored");
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error handling network availability change event.");
        }
    }

    private async void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        try
        {
            if (OperatingSystem.IsWindows() && e.Mode == PowerModes.Resume && CurrentStatus.State == PrivateRouteState.Connected)
            {
                _logger?.LogInformation("System resumed from sleep. Re-engaging Privacy Lock and recovering connection.");
                var entryIp = CurrentStatus.EntryNodeAddress;
                if (!string.IsNullOrEmpty(entryIp))
                {
                    try { await _privacyLockService.EngageAsync(entryIp, _options.AllowLan); } catch { }
                }
                await TriggerRecoveryAsync("System resumed from sleep");
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error handling power mode change event.");
        }
    }

    private static void CleanupTempConfigFiles()
    {
        try
        {
            var tempConfigDir = Path.Combine(Path.GetTempPath(), "GXBRIEL_VPN_PR");
            if (Directory.Exists(tempConfigDir))
            {
                foreach (var file in Directory.GetFiles(tempConfigDir, "singbox_pr_*.json"))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
        catch { }
    }
}
