using System.Windows.Threading;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class LargeCatalogResponsivenessTests
{
    [Fact]
    public Task LoadingTwentyThousandNodesAllowsDispatcherToRun() => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        var nodes = Enumerable.Range(0, 20000).Select(i => new ProxyNode
        { Id = i.ToString(), Remark = "Relay " + i, Address = "server.example", Port = 443 }).ToList();
        var repository = System.Reflection.DispatchProxy.Create<ISubscriptionRepository, ProbeStub>();
        ((ProbeStub)(object)repository).Handler = (_, _) => Task.FromResult<IReadOnlyList<ProxyNode>>(nodes);
        var health = System.Reflection.DispatchProxy.Create<IHealthSampleRepository, ProbeStub>();
        ((ProbeStub)(object)health).Handler = (_, _) => Task.FromResult<IReadOnlyDictionary<string, NodeHealth>>(new Dictionary<string, NodeHealth>());
        var coordinator = System.Reflection.DispatchProxy.Create<IConnectionCoordinator, ProbeStub>();
        ((ProbeStub)(object)coordinator).Handler = (method, _) => method.Name == "get_CurrentStatus" ? new ActiveConnectionStatus() : null;
        PresentationFixture.Set(model, "_repository", repository);
        PresentationFixture.Set(model, "_healthRepo", health);
        PresentationFixture.Set(model, "_connectionCoordinator", coordinator);
        int ticks = 0;
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(1), DispatcherPriority.Normal,
            (_, _) => ticks++, Dispatcher.CurrentDispatcher);
        try
        {
            await model.ReloadNodesAsync();
            Assert.Equal(20000, model.Nodes.Count);
            Assert.Equal(20000, model.FilteredNodes.Count);
            Assert.True(ticks > 0, "UI dispatcher must process input while node presentation is prepared.");
        }
        finally { timer.Stop(); }
    });
}
