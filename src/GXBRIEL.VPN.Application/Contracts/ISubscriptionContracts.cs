using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Contracts;

public interface ISubscriptionFetcher
{
    Task<SubscriptionFetchResult> FetchAsync(
        Subscription subscription,
        string? localProxyEndpoint = null,
        CancellationToken ct = default);
}

public interface ISubscriptionFormatDetector
{
    SubscriptionFormat DetectFormat(string rawContent);
}

public interface ISubscriptionDocumentParser
{
    SubscriptionFormat Format { get; }
    bool CanParse(string rawContent, SubscriptionFormat detectedFormat);
    SubscriptionParseResult Parse(string rawContent, string? defaultSubscriptionName = null);
}

public interface ISubscriptionFormatRegistry
{
    void RegisterParser(ISubscriptionDocumentParser parser);
    ISubscriptionDocumentParser? GetParser(SubscriptionFormat format);
    SubscriptionParseResult ParseDocument(string rawContent, string? defaultSubscriptionName = null);
}

public interface ISubscriptionParser
{
    SubscriptionParseResult Parse(string rawContent, string? defaultSubscriptionName = null);
}

public interface ISubscriptionSanityPolicy
{
    (bool IsAcceptable, string? Reason) Evaluate(Subscription subscription, int newValidNodeCount);
}

public interface ISubscriptionRepository
{
    Task<IReadOnlyList<Subscription>> GetAllSubscriptionsAsync(CancellationToken ct = default);
    Task<Subscription?> GetSubscriptionByIdAsync(string id, CancellationToken ct = default);
    Task AddSubscriptionAsync(Subscription subscription, CancellationToken ct = default);
    Task UpdateSubscriptionAsync(Subscription subscription, CancellationToken ct = default);
    Task DeleteSubscriptionAsync(string id, CancellationToken ct = default);

    Task<IReadOnlyList<ProxyNode>> GetAllNodesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<ProxyNode>> GetNodesBySubscriptionAsync(string subscriptionId, CancellationToken ct = default);
    Task<ProxyNode?> GetNodeByIdAsync(string id, CancellationToken ct = default);
    Task<ProxyNode?> GetNodeByFingerprintAsync(string fingerprint, CancellationToken ct = default);
    Task<int> GetTotalNodeCountAsync(CancellationToken ct = default);

    Task AddNodeAsync(ProxyNode node, string? subscriptionId = null, CancellationToken ct = default);
    Task DeleteNodeAsync(string id, CancellationToken ct = default);

    Task<SubscriptionSyncResult> SyncSubscriptionNodesAtomicAsync(
        string subscriptionId,
        IReadOnlyList<ProxyNode> stagedNodes,
        SubscriptionFetchResult fetchResult,
        string? currentActiveNodeId = null,
        CancellationToken ct = default);
}

public interface ISubscriptionSyncService
{
    Task<SubscriptionSyncResult> SyncSubscriptionAsync(string subscriptionId, CancellationToken ct = default);
    Task<IReadOnlyList<SubscriptionSyncResult>> SyncAllAsync(bool onlyEnabled = true, CancellationToken ct = default);
}

public interface ISubscriptionScheduler : IAsyncDisposable, IDisposable
{
    Task StartAsync(CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);
    Task<SubscriptionSyncResult> TriggerUpdateNowAsync(string subscriptionId, CancellationToken ct = default);
}
