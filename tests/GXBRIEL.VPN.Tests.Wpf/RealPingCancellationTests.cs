using System.Reflection;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class RealPingCancellationTests
{
    [Fact]
    public Task StopReachesBatchAndClearsRunningRows() => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        var pending = new TaskCompletionSource<IReadOnlyDictionary<string, NodeProbeResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken batchToken = default;
        var probe = DispatchProxy.Create<INodeProbeExecutor, ProbeStub>();
        ((ProbeStub)(object)probe).Handler = (method, args) =>
        {
            Assert.Equal("ProbeNodesBatchAsync", method.Name);
            batchToken = (CancellationToken)args[3]!;
            batchToken.Register(() => pending.TrySetCanceled(batchToken));
            return pending.Task;
        };
        var health = DispatchProxy.Create<INodeHealthEngine, ProbeStub>();
        ((ProbeStub)(object)health).Handler = (_, _) => Task.CompletedTask;
        PresentationFixture.Set(model, "_probeExecutor", probe);
        PresentationFixture.Set(model, "_healthEngine", health);
        var run = model.TestTcpPingBatchCommand.ExecuteAsync(null);
        try
        {
            Assert.True(model.IsTesting);
            Assert.True(batchToken.CanBeCanceled);
            await model.CancelTestingAsync();
            await run.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(batchToken.IsCancellationRequested);
            Assert.False(model.IsAnyTestingRunning);
            Assert.Empty(model.TestProgressText);
            Assert.All(model.Nodes, n => Assert.False(n.IsTesting));
            Assert.Contains("остановлена", model.StatusMessage);
        }
        finally { pending.TrySetCanceled(); await run; }
    });

    [Fact]
    public Task StopDoesNotReportCompletionUntilWorkerStops() => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        var pending = new TaskCompletionSource<IReadOnlyDictionary<string, NodeProbeResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = DispatchProxy.Create<INodeProbeExecutor, ProbeStub>();
        ((ProbeStub)(object)probe).Handler = (_, _) => pending.Task;
        var health = DispatchProxy.Create<INodeHealthEngine, ProbeStub>();
        ((ProbeStub)(object)health).Handler = (_, _) => Task.CompletedTask;
        PresentationFixture.Set(model, "_probeExecutor", probe);
        PresentationFixture.Set(model, "_healthEngine", health);
        var run = model.TestTcpPingBatchCommand.ExecuteAsync(null);
        try
        {
            await model.CancelTestingAsync();
            Assert.True(model.IsTesting);
            Assert.Equal("Отмена тестирования...", model.StatusMessage);
        }
        finally { pending.TrySetCanceled(); await run; }
    });
}

public class ProbeStub : DispatchProxy
{
    public Func<MethodInfo, object?[], object?> Handler { get; set; } = null!;
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args!);
}
