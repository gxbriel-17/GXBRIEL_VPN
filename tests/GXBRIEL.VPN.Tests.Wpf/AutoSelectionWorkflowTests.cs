using System.Reflection;
using System.Windows.Controls;
using GXBRIEL.VPN.App;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class AutoSelectionWorkflowTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConnectionCommandsAreDisabledWhileTestsRun(bool speed) => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        model.CurrentScreen = "Home";
        var window = new MainWindow(model) { SuppressAutoInitialize = true, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            window.UpdateLayout();
            var power = (Button)window.FindName("PowerButton");
            Assert.True(power.IsEnabled);
            if (speed) model.IsSpeedTesting = true;
            else model.IsTesting = true;
            Assert.False(model.ToggleConnectionCommand.CanExecute(null));
            Assert.False(model.ConnectBestServerCommand.CanExecute(null));
            Assert.False(power.IsEnabled);
            model.IsTesting = model.IsSpeedTesting = false;
            Assert.True(power.IsEnabled);
        }
        finally { window.DataContext = null; window.Close(); }
    });

    [Fact]
    public Task BestServerUsesAutoCoordinatorInsteadOfCachedUiPing() => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        model.Nodes[0].Status = "Работает";
        model.Nodes[0].LatencyVal = 1;
        model.Nodes[0].SpeedVal = 10;
        PresentationFixture.Set(model, "_selectedCountryCode", "GB");
        var automatic = 0;
        var manual = 0;
        string? country = null;
        var coordinator = DispatchProxy.Create<IConnectionCoordinator, ConnectionActionTests.ConnectionProxy>();
        ((ConnectionActionTests.ConnectionProxy)(object)coordinator).Handler = (method, args) =>
        {
            switch (method.Name)
            {
                case "get_CurrentStatus": return new ActiveConnectionStatus();
                case "SetCountryFilter": country = (string?)args![0]; return null;
                case "ConnectAutoAsync": automatic++; return Task.FromResult(false);
                case "ConnectNodeAsync": manual++; return Task.FromResult(false);
                default: throw new InvalidOperationException(method.Name);
            }
        };
        PresentationFixture.Set(model, "_connectionCoordinator", coordinator);
        await model.ConnectBestServerCommand.ExecuteAsync(null);
        Assert.Equal(1, automatic);
        Assert.Equal(0, manual);
        Assert.Equal("GB", country);
        Assert.False(model.IsBusy);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PowerUsesConfiguredSelectionMode(bool auto) => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        PresentationFixture.Set(model, "_autoSelectEnabled", auto);
        PresentationFixture.Set(model, "_selectedNode", model.Nodes[0]);
        var automatic = 0;
        var manual = 0;
        var coordinator = DispatchProxy.Create<IConnectionCoordinator, ConnectionActionTests.ConnectionProxy>();
        ((ConnectionActionTests.ConnectionProxy)(object)coordinator).Handler = (method, args) =>
        {
            switch (method.Name)
            {
                case "get_CurrentStatus": return new ActiveConnectionStatus();
                case "SetCountryFilter": return null;
                case "ConnectAutoAsync": automatic++; return Task.FromResult(false);
                case "ConnectNodeAsync":
                    Assert.Equal(model.Nodes[0].Id, (string?)args![0]);
                    manual++;
                    return Task.FromResult(false);
                default: throw new InvalidOperationException(method.Name);
            }
        };
        PresentationFixture.Set(model, "_connectionCoordinator", coordinator);
        await model.ToggleConnectionCommand.ExecuteAsync(null);
        Assert.Equal(auto ? 1 : 0, automatic);
        Assert.Equal(auto ? 0 : 1, manual);
        Assert.False(model.IsBusy);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ManualTestsCannotStartDuringConnection(bool combined) => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        model.IsBusy = true;
        model.StatusMessage = "Подключаемся…";
        var calls = 0;
        var executor = DispatchProxy.Create<INodeProbeExecutor, ProbeStub>();
        ((ProbeStub)(object)executor).Handler = (_, _) =>
        {
            calls++;
            return Task.FromResult<IReadOnlyDictionary<string, NodeProbeResult>>(new Dictionary<string, NodeProbeResult>());
        };
        PresentationFixture.Set(model, "_probeExecutor", executor);
        if (combined) await model.TestPingAndSpeedCommand.ExecuteAsync(null);
        else await model.TestTcpPingBatchCommand.ExecuteAsync(null);
        Assert.Equal(0, calls);
        Assert.False(model.IsAnyTestingRunning);
        Assert.Equal("Подключаемся…", model.StatusMessage);
    });
}
