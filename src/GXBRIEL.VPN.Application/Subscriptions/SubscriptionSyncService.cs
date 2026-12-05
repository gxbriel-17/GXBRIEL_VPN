using System.Diagnostics;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Domain.Security;

namespace GXBRIEL.VPN.Application.Subscriptions;

public sealed class SubscriptionSyncService : ISubscriptionSyncService
{
    private readonly ISubscriptionRepository _repository;
    private readonly ISubscriptionFetcher _fetcher;
    private readonly ISubscriptionParser _parser;
    private readonly ISubscriptionSanityPolicy _sanityPolicy;
    private readonly Func<string?>? _proxyEndpointProvider;

    public SubscriptionSyncService(
        ISubscriptionRepository repository,
        ISubscriptionFetcher fetcher,
        ISubscriptionParser parser,
        ISubscriptionSanityPolicy? sanityPolicy = null,
        Func<string?>? proxyEndpointProvider = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _fetcher = fetcher ?? throw new ArgumentNullException(nameof(fetcher));
        _parser = parser ?? throw new ArgumentNullException(nameof(parser));
        _sanityPolicy = sanityPolicy ?? new SubscriptionSanityPolicy();
        _proxyEndpointProvider = proxyEndpointProvider;
    }

    public event Action<SubscriptionSyncResult>? SyncCompleted;

    public async Task<SubscriptionSyncResult> SyncSubscriptionAsync(string subscriptionId, CancellationToken ct = default)
    {
        var result = await SyncSubscriptionCoreAsync(subscriptionId, ct);
        if (result.IsSuccess) SyncCompleted?.Invoke(result);
        return result;
    }

    private async Task<SubscriptionSyncResult> SyncSubscriptionCoreAsync(string subscriptionId, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var sub = await _repository.GetSubscriptionByIdAsync(subscriptionId, ct);
        if (sub == null)
        {
            return new SubscriptionSyncResult
            {
                IsSuccess = false,
                SubscriptionId = subscriptionId,
                ErrorType = SubscriptionErrorType.UnknownNetworkError,
                ErrorMessage = "Подписка не найдена в базе данных.",
                Duration = sw.Elapsed
            };
        }

        var unprotectedUrl = SecretProtector.Unprotect(sub.Url).Trim();
        if (unprotectedUrl.StartsWith("local://", StringComparison.OrdinalIgnoreCase)
            || unprotectedUrl.StartsWith("clipboard://", StringComparison.OrdinalIgnoreCase))
        {
            var localNodes = await _repository.GetNodesBySubscriptionAsync(subscriptionId, ct);
            return new SubscriptionSyncResult
            {
                IsSuccess = true,
                SubscriptionId = subscriptionId,
                ImportedNodeCount = localNodes.Count,
                Duration = sw.Elapsed
            };
        }

        var localProxyEndpoint = _proxyEndpointProvider?.Invoke();

        // 1. Fetch remote content with dynamic proxy endpoint discovery
        var fetchResult = await _fetcher.FetchAsync(sub, localProxyEndpoint, ct);

        // 2. If 304 Not Modified
        if (fetchResult.IsNotModified)
        {
            var existingNodes = await _repository.GetNodesBySubscriptionAsync(subscriptionId, ct);
            if (existingNodes.Count > 0)
            {
                return await _repository.SyncSubscriptionNodesAtomicAsync(subscriptionId, [], fetchResult, null, ct);
            }

            // If 304 but nodes were deleted/purged locally, force a full refresh without conditional headers
            var fullSub = new Subscription
            {
                Id = sub.Id,
                Name = sub.Name,
                Url = sub.Url,
                Enabled = sub.Enabled,
                FetchMode = sub.FetchMode,
                ETag = null,
                LastModified = null
            };
            fetchResult = await _fetcher.FetchAsync(fullSub, localProxyEndpoint, ct);
        }

        // 3. If Fetch Failed (e.g. 404, 500, timeout, DNS failure, connection reset)
        if (!fetchResult.IsSuccess)
        {
            sub.LastAttemptAt = DateTime.UtcNow;
            sub.LastHttpStatus = fetchResult.StatusCode;
            sub.LastErrorType = fetchResult.ErrorType;
            sub.LastErrorMessage = fetchResult.ErrorMessage;
            sub.UpdatedAt = DateTime.UtcNow;
            await _repository.UpdateSubscriptionAsync(sub, ct);

            return new SubscriptionSyncResult
            {
                IsSuccess = false,
                SubscriptionId = subscriptionId,
                PreviousNodeCount = sub.LastImportedNodeCount,
                ErrorType = fetchResult.ErrorType,
                ErrorMessage = fetchResult.ErrorMessage,
                Duration = sw.Elapsed
            };
        }

        // 4. Parse content
        var parseResult = _parser.Parse(fetchResult.Content ?? string.Empty, sub.Name);

        // 5. Sanity checks against accidental empty / massive drops
        var (isAcceptable, sanityReason) = _sanityPolicy.Evaluate(sub, parseResult.ParsedCount);
        if (!isAcceptable)
        {
            sub.LastAttemptAt = DateTime.UtcNow;
            sub.LastHttpStatus = fetchResult.StatusCode;
            sub.LastErrorType = parseResult.ParsedCount == 0 ? SubscriptionErrorType.EmptySubscription : SubscriptionErrorType.SanityCheckRejected;
            sub.LastErrorMessage = sanityReason;
            sub.UpdatedAt = DateTime.UtcNow;
            await _repository.UpdateSubscriptionAsync(sub, ct);

            return new SubscriptionSyncResult
            {
                IsSuccess = false,
                SubscriptionId = subscriptionId,
                PreviousNodeCount = sub.LastImportedNodeCount,
                ImportedNodeCount = parseResult.ParsedCount,
                ErrorType = sub.LastErrorType,
                ErrorMessage = sanityReason,
                Duration = sw.Elapsed
            };
        }

        // 6. Atomic DB Sync
        return await _repository.SyncSubscriptionNodesAtomicAsync(subscriptionId, parseResult.Nodes, fetchResult, null, ct);
    }

    public async Task<IReadOnlyList<SubscriptionSyncResult>> SyncAllAsync(bool onlyEnabled = true, CancellationToken ct = default)
    {
        var subscriptions = await _repository.GetAllSubscriptionsAsync(ct);
        var results = new List<SubscriptionSyncResult>();

        foreach (var sub in subscriptions)
        {
            if (onlyEnabled && !sub.Enabled)
                continue;

            var result = await SyncSubscriptionAsync(sub.Id, ct);
            results.Add(result);
        }

        return results;
    }
}
