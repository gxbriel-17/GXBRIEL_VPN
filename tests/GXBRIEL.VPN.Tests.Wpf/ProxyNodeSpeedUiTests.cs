using GXBRIEL.VPN.App.ViewModels;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class ProxyNodeSpeedUiTests
{
    private static ProxyNode CreateTestNode() => new()
    {
        Id = "test-1",
        Remark = "Test Node",
        Address = "127.0.0.1",
        Port = 443,
        Protocol = ProxyProtocol.Vless,
        Transport = TransportType.Tcp,
        Security = SecurityType.Reality
    };

    [Fact]
    public void CalculateQualityStatus_ZeroOrNegativeSpeed_ReturnsProblem()
    {
        var quality = ProxyNodeItemViewModel.CalculateQualityStatus(50, 0.0, DateTime.UtcNow);
        Assert.Equal("Проблема", quality);

        var qualityNeg = ProxyNodeItemViewModel.CalculateQualityStatus(50, -1.0, DateTime.UtcNow);
        Assert.Equal("Проблема", qualityNeg);
    }

    [Fact]
    public void SpeedColor_ZeroSpeed_ReturnsRed()
    {
        var vm = new ProxyNodeItemViewModel(CreateTestNode())
        {
            Speed = "0.0 МБ/с",
            SpeedVal = 0.0
        };

        Assert.Equal("#EF4444", vm.SpeedColor);
    }

    [Fact]
    public void SpeedColor_ErrorSpeed_ReturnsRed()
    {
        var vm = new ProxyNodeItemViewModel(CreateTestNode())
        {
            Speed = "Ошибка",
            SpeedVal = -1.0
        };

        Assert.Equal("#EF4444", vm.SpeedColor);
    }

    [Fact]
    public void UpdateHealth_PingOnlyTested_SpeedNotTested_NodeRemainsWorking()
    {
        var vm = new ProxyNodeItemViewModel(CreateTestNode());
        var health = new NodeHealth
        {
            NodeId = "test-1",
            Status = NodeHealthStatus.Healthy,
            LastRttMs = 80,
            SpeedMbps = 0.0,
            LastTestedAt = DateTime.UtcNow,
            SampleCount = 1,
            LastFailureReason = null
        };

        vm.UpdateHealth(health);

        Assert.Equal("Работает", vm.Status);
        Assert.Equal("—", vm.Speed);
        Assert.Equal(-1.0, vm.SpeedVal);
        Assert.NotEqual("Проблема", vm.QualityStatus);
    }

    [Fact]
    public void UpdateHealth_SpeedZeroFailure_MarksNodeUnavailableWithProblemQuality()
    {
        var vm = new ProxyNodeItemViewModel(CreateTestNode());
        var health = new NodeHealth
        {
            NodeId = "test-1",
            Status = NodeHealthStatus.Dead,
            LastRttMs = 80,
            SpeedMbps = 0.0,
            LastTestedAt = DateTime.UtcNow,
            SampleCount = 1,
            LastFailureReason = "Скорость 0 Mbps (нет передачи данных)"
        };

        vm.UpdateHealth(health);

        Assert.Equal("Недоступен", vm.Status);
        Assert.Equal("Проблема", vm.QualityStatus);
        Assert.Equal("0.0 МБ/с", vm.Speed);
        Assert.Equal(0.0, vm.SpeedVal);
        Assert.Equal("#EF4444", vm.SpeedColor);
    }
}
