using System.Reflection;
using GXBRIEL.VPN.App.ViewModels;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class SubscriptionCheckQueueTests
{
    [Theory]
    [InlineData("busy")]
    [InlineData("testing")]
    [InlineData("connecting")]
    public Task DeferredCheckRunsOnceForUpdatedSubscription(string activity) => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        model.TestNewNodesAfterUpdate = true;
        var nodes = new List<ProxyNode>
        {
            new() { Id = "updated", SubscriptionId = "sub", Address = "example.invalid", Port = 443 },
            new() { Id = "other", SubscriptionId = "other", Address = "example.invalid", Port = 443 }
        };
        var repo = Stub<ISubscriptionRepository>((m, _) => m.Name switch
        {
            "GetAllSubscriptionsAsync" => Task.FromResult<IReadOnlyList<Subscription>>([]),
            "GetAllNodesAsync" => Task.FromResult<IReadOnlyList<ProxyNode>>(nodes),
            _ => throw new InvalidOperationException(m.Name)
        });
        var health = Stub<IHealthSampleRepository>((_, _) => Task.FromResult<IReadOnlyDictionary<string, NodeHealth>>(new Dictionary<string, NodeHealth>()));
        var started = new TaskCompletionSource<IReadOnlyList<ProxyNode>>();
        var finish = new TaskCompletionSource<IReadOnlyDictionary<string, NodeProbeResult>>();
        var calls = 0;
        var probe = Stub<INodeProbeExecutor>((_, args) =>
        {
            calls++;
            started.TrySetResult((IReadOnlyList<ProxyNode>)args[0]!);
            return finish.Task;
        });
        PresentationFixture.Set(model, "_repository", repo);
        PresentationFixture.Set(model, "_healthRepo", health);
        PresentationFixture.Set(model, "_probeExecutor", probe);
        if (activity == "busy") model.IsBusy = true;
        if (activity == "testing") model.IsTesting = true;
        if (activity == "connecting") model.IsConnecting = true;
        var queue = typeof(MainViewModel).GetMethod("QueueSubscriptionCheck", BindingFlags.Instance | BindingFlags.NonPublic)!;
        queue.Invoke(model, ["sub"]);
        queue.Invoke(model, ["sub"]);
        Assert.Equal(1, Pending(model));
        Assert.False(started.Task.IsCompleted);
        model.IsBusy = model.IsTesting = model.IsConnecting = false;
        try
        {
            var tested = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("updated", Assert.Single(tested).Id);
            Assert.True(model.IsTesting);
            Assert.False(model.ToggleConnectionCommand.CanExecute(null));
            Assert.Equal(1, calls);
            var window = new GXBRIEL.VPN.App.MainWindow(model)
            { SuppressAutoInitialize = true, ShowActivated = false, ShowInTaskbar = false };
            try
            {
                model.CurrentScreen = "Home";
                window.Show();
                window.UpdateLayout();
                Assert.False(((System.Windows.Controls.Button)window.FindName("PowerButton")).IsEnabled);
            }
            finally { window.DataContext = null; window.Close(); }
        }
        finally
        {
            finish.TrySetCanceled();
            while (model.IsTesting) await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        Assert.Equal(0, Pending(model));
    });

    private static T Stub<T>(Func<MethodInfo, object?[], object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, ProbeStub>();
        ((ProbeStub)(object)proxy).Handler = handler;
        return proxy;
    }

    [Fact]
    public Task BusyUpdateKeepsCheckQueuedUntilIdle() => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        model.TestNewNodesAfterUpdate = true;
        model.IsBusy = true;
        var queue = typeof(MainViewModel).GetMethod("QueueSubscriptionCheck", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(queue);
        queue.Invoke(model, ["sub"]);
        Assert.Equal(1, Pending(model));
        Assert.False(model.IsAnyTestingRunning);
        model.TestNewNodesAfterUpdate = false;
        model.IsBusy = false;
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Assert.Equal(0, Pending(model));
    });

    private static int Pending(MainViewModel model) => ((System.Collections.Generic.HashSet<string>)typeof(MainViewModel)
        .GetField("_pendingSubscriptionChecks", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(model)!).Count;
}
