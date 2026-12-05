using System.Collections.Concurrent;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Domain.Security;

namespace GXBRIEL.VPN.Application.Subscriptions;

public sealed class SubscriptionScheduler : ISubscriptionScheduler
{
    private readonly ISubscriptionRepository _repository;
    private readonly ISubscriptionSyncService _syncService;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _subscriptionLocks = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _schedulerLoopTask;
    private bool _disposed;

    public SubscriptionScheduler(
        ISubscriptionRepository repository,
        ISubscriptionSyncService syncService)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _syncService = syncService ?? throw new ArgumentNullException(nameof(syncService));
    }

    public Task StartAsync(CancellationToken ct = default)
    {
        if (_schedulerLoopTask == null)
        {
            _schedulerLoopTask = Task.Run(() => RunSchedulerLoopAsync(_cts.Token), _cts.Token);
        }
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        _cts.Cancel();
        if (_schedulerLoopTask != null)
        {
            try
            {
                await _schedulerLoopTask.WaitAsync(TimeSpan.FromSeconds(3), ct);
            }
            catch { }
        }
    }

    public async Task<SubscriptionSyncResult> TriggerUpdateNowAsync(string subscriptionId, CancellationToken ct = default)
    {
        var subLock = _subscriptionLocks.GetOrAdd(subscriptionId, _ => new SemaphoreSlim(1, 1));
        await subLock.WaitAsync(ct);
        try
        {
            return await _syncService.SyncSubscriptionAsync(subscriptionId, ct);
        }
        finally
        {
            subLock.Release();
        }
    }

    private async Task RunSchedulerLoopAsync(CancellationToken ct)
    {
        // Initial delay on startup
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var subscriptions = await _repository.GetAllSubscriptionsAsync(ct);
                var now = DateTime.UtcNow;

                foreach (var sub in subscriptions)
                {
                    if (!sub.Enabled) continue;
                    if (sub.UpdateIntervalMinutes <= 0) continue; // 0 = manual only, do not auto update
                    var rawUrl = SecretProtector.Unprotect(sub.Url).Trim();
                    if (rawUrl.StartsWith("local://", StringComparison.OrdinalIgnoreCase)
                        || rawUrl.StartsWith("clipboard://", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var isDue = sub.NextUpdateAt == null || sub.NextUpdateAt <= now;
                    if (isDue)
                    {
                        // Fire and coordinate via async lock (non-blocking for other subs)
                        _ = UpdateSubscriptionWithLockAsync(sub, ct);
                    }
                }

                // Check interval
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private async Task UpdateSubscriptionWithLockAsync(Subscription sub, CancellationToken ct)
    {
        var subLock = _subscriptionLocks.GetOrAdd(sub.Id, _ => new SemaphoreSlim(1, 1));
        if (!await subLock.WaitAsync(0, ct))
        {
            // Already updating, skip duplicate invocation
            return;
        }

        try
        {
            var result = await _syncService.SyncSubscriptionAsync(sub.Id, ct);
            
            // Adjust NextUpdateAt in case of transient failure backoff (only if auto-update is configured)
            if (!result.IsSuccess)
            {
                var freshSub = await _repository.GetSubscriptionByIdAsync(sub.Id, ct);
                if (freshSub != null && freshSub.UpdateIntervalMinutes > 0)
                {
                    var backoffMinutes = CalculateBackoffMinutes(result.ErrorType, freshSub.UpdateIntervalMinutes);
                    freshSub.NextUpdateAt = DateTime.UtcNow.AddMinutes(backoffMinutes);
                    await _repository.UpdateSubscriptionAsync(freshSub, ct);
                }
            }
        }
        catch
        {
            // Scheduler background loop ignores unhandled errors in individual updates
        }
        finally
        {
            subLock.Release();
        }
    }

    private static int CalculateBackoffMinutes(SubscriptionErrorType errorType, int normalIntervalMinutes)
    {
        return errorType switch
        {
            SubscriptionErrorType.HttpNotFound => normalIntervalMinutes, // 404 should not retry rapidly
            SubscriptionErrorType.HttpUnauthorized => normalIntervalMinutes,
            SubscriptionErrorType.HttpForbidden => normalIntervalMinutes,
            SubscriptionErrorType.Timeout => 5, // Transient, retry in 5m
            SubscriptionErrorType.NetworkUnavailable => 2, // Network down, retry in 2m
            SubscriptionErrorType.DnsFailure => 3,
            SubscriptionErrorType.TlsFailure => 10,
            SubscriptionErrorType.HttpRateLimited => 15,
            _ => 10
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _cts.Dispose();
        foreach (var l in _subscriptionLocks.Values)
        {
            l.Dispose();
        }
        _subscriptionLocks.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None);
        Dispose();
    }
}
