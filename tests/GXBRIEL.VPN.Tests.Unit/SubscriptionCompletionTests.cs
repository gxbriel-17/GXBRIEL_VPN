using System.Reflection;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Subscriptions;
using GXBRIEL.VPN.Domain.Models;
using Xunit;
namespace GXBRIEL.VPN.Tests.Unit;
public sealed class SubscriptionCompletionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompletionIsPublishedOnlyAfterSuccessfulSync(bool success)
    {
        var result = new SubscriptionSyncResult { IsSuccess = success, SubscriptionId = "sub" };
        var repo = Stub<ISubscriptionRepository>((m, _) => m.Name switch
        {
            "GetSubscriptionByIdAsync" => Task.FromResult<Subscription?>(new Subscription { Id = "sub" }),
            "SyncSubscriptionNodesAtomicAsync" => Task.FromResult(result),
            _ => throw new InvalidOperationException(m.Name)
        });
        var fetch = Stub<ISubscriptionFetcher>((_, _) => Task.FromResult(new SubscriptionFetchResult { StatusCode = 200, Content = "body" }));
        var parser = Stub<ISubscriptionParser>((_, _) => new SubscriptionParseResult { Nodes = [new ProxyNode()] });
        var service = new SubscriptionSyncService(repo, fetch, parser);
        var evt = typeof(SubscriptionSyncService).GetEvent("SyncCompleted");
        Assert.NotNull(evt);
        SubscriptionSyncResult? published = null;
        Action<SubscriptionSyncResult> handler = value => published = value;
        evt.AddEventHandler(service, handler);
        Assert.Same(result, await service.SyncSubscriptionAsync("sub"));
        if (success) Assert.Same(result, published); else Assert.Null(published);
    }
    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Proxy>();
        ((Proxy)(object)proxy).Handler = handler;
        return proxy;
    }
    public class Proxy : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args);
    }
}
