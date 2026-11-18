using GXBRIEL.VPN.Application.Health;
using GXBRIEL.VPN.Domain.Enums;

namespace GXBRIEL.VPN.Tests.Unit;

public class MeasurementPresentationTests
{
    [Theory]
    [InlineData(ProbeFailureType.NoCompatibleCore, "Нет ядра")]
    [InlineData(ProbeFailureType.UnsupportedProtocol, "Не поддерживается")]
    [InlineData(ProbeFailureType.LocalInboundFailure, "Ошибка ядра")]
    [InlineData(ProbeFailureType.CoreLaunchFailure, "Ошибка ядра")]
    public void DistinguishesMissingCoreFromStartupError(ProbeFailureType failure, string expected)
        => Assert.Equal(expected, MeasurementPresentation.CoreStatus(failure));

    [Fact]
    public void MigratesBrokenDefaultAndPreservesCustomUrl()
    {
        Assert.Equal(MeasurementPresentation.DefaultSpeedUrl,
            MeasurementPresentation.NormalizeSpeedUrl("https://cachefly.cachefly.net/50mb.test"));
        Assert.Equal("https://example.com/test.bin", MeasurementPresentation.NormalizeSpeedUrl("https://example.com/test.bin"));
    }

    [Theory]
    [InlineData("UnexpectedContentType: text/html", "страницу вместо файла")]
    [InlineData("HTTP/429", "ограничил запросы")]
    [InlineData("CoreFailedToListen", "не открыло локальный порт")]
    public void ExplainsObservedFailures(string source, string expected)
        => Assert.Contains(expected, MeasurementPresentation.SpeedFailure(source));
}
