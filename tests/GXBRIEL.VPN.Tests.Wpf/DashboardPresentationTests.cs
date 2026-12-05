using System.Reflection;
using GXBRIEL.VPN.App.ViewModels;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class DashboardPresentationTests
{
    [Theory]
    [InlineData(ConnectionState.Connected, true, false, "Проверен", true)]
    [InlineData(ConnectionState.Degraded, true, false, "Нестабильно", false)]
    [InlineData(ConnectionState.Verifying, false, true, "Проверяется", false)]
    [InlineData(ConnectionState.WaitingForNetwork, false, false, "Нет сети", false)]
    [InlineData(ConnectionState.Disconnected, false, false, "Нет проверки", false)]
    public void InternetStatusUsesVerifiedCoordinatorState(ConnectionState state, bool connected, bool connecting, string text, bool verified) => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        model.IsConnected = connected;
        model.IsConnecting = connecting;
        Invoke(model, "UpdateDashboardConnection", new ActiveConnectionStatus { State = state });
        Assert.Equal(text, model.DashboardInternetText);
        Assert.Equal(verified, model.IsDashboardInternetVerified);
        if (!verified) Assert.NotEqual("Доступ через VPN подтверждён", model.HeroStatusSubtitleText);
    });

    [Fact]
    public void ConfiguredKillSwitchDoesNotClaimRuntimeProtection() => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        PresentationFixture.Set(model, "_killSwitchEnabled", true);
        Assert.Equal("Ожидание", model.DashboardKillSwitchText);
        Assert.NotEqual("#34D399", model.DashboardKillSwitchColor);
        model.IsKillSwitchActive = true;
        Assert.Equal("Активен", model.DashboardKillSwitchText);
        Assert.Equal("Заблокирован", model.DashboardInternetText);
    });

    [Fact]
    public void PrivateRouteNeedsTorVerificationAndClearsItOnFailure() => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        model.IsPrivateRouteMode = true;
        model.IsConnected = true;
        model.PrivateRouteState = PrivateRouteState.Connected;
        Assert.False(model.IsDashboardInternetVerified);
        Assert.DoesNotContain("Защищено", model.HeroStatusTitleText);
        model.PrivateRouteTorVerified = true;
        Assert.True(model.IsDashboardInternetVerified);
        model.PrivateRouteState = PrivateRouteState.Failed;
        Assert.False(model.IsDashboardInternetVerified);
    });

    [Fact]
    public void ActiveServerWinsOverSelectedServerAndKeepsMetadataSeparate() => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        model.SelectedNode = model.Nodes[1]; // Germany is selected, but Netherlands is still active.
        model.IsConnected = true;
        var node = new ProxyNode { Remark = "NL · Amsterdam | Example provider", CountryCode = "NL", Protocol = ProxyProtocol.Vless, Security = SecurityType.Reality };
        Invoke(model, "UpdateDashboardConnection", new ActiveConnectionStatus { State = ConnectionState.Connected, ActiveNode = node });
        Assert.Equal("Нидерланды", model.ServerCountryTitle);
        Assert.Contains("Amsterdam", model.ServerNodeLabel);
        Assert.DoesNotContain("Vless", model.ServerNodeLabel);
        Assert.Equal("VLESS · Reality", model.ServerProtocolLabel);
        model.IsConnected = false;
        Assert.Equal("Германия", model.ServerCountryTitle);
    });

    [Fact]
    public void DegradedPrivateRouteDoesNotClaimThatAllowedTrafficIsBlocked() => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        model.IsPrivateRouteMode = true;
        Invoke(model, "OnPrivateRouteStateChanged", new PrivateRouteStatus { State = PrivateRouteState.Degraded, PrivacyLockActive = true, TorVerified = true });
        Assert.True(model.IsConnected);
        Assert.False(model.IsPrivateRouteBlocked);
        Assert.Equal("Нестабильно", model.DashboardInternetText);
        Assert.Equal("Нестабильно", model.HeroStatusTitleText);
        Assert.False(model.IsDashboardInternetVerified);
        model.DismissToast();
    });

    [Fact]
    public void PrivateRouteDoesNotReusePreviousStandardServerMetadata() => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        model.IsConnected = true;
        Invoke(model, "UpdateDashboardConnection", new ActiveConnectionStatus { State = ConnectionState.Connected, ActiveNode = new ProxyNode { CountryCode = "DE", Remark = "Old Frankfurt server" } });
        model.IsPrivateRouteMode = true;
        Invoke(model, "UpdateDashboardPrivateRoute", new PrivateRouteStatus { EntryNodeDisplayName = "Amsterdam entry", EntryNodeCountry = "NL", EntryProtocol = ProxyProtocol.Trojan });
        Assert.Equal("Нидерланды", model.ServerCountryTitle);
        Assert.Equal("Amsterdam entry", model.ServerNodeLabel);
        Assert.Equal("TROJAN", model.ServerProtocolLabel);
        Assert.Equal("Пинг —", model.ServerLatencyLabel);
    });

    [Fact]
    public void GraphUsesElapsedTimeAndOneScaleForBothDirections() => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        model.CurrentScreen = "Home";
        model.IsTrafficGraphVisible = true;
        var start = new DateTime(2026, 10, 25, 0, 0, 0, DateTimeKind.Utc);
        PresentationFixture.Set(model, "_downlinkHistory", new Queue<double>(new double[] { 0, 1048576, 2097152 }));
        PresentationFixture.Set(model, "_uplinkHistory", new Queue<double>(new double[] { 0, 3145728, 4194304 }));
        PresentationFixture.Set(model, "_trafficSampleTimes", new Queue<DateTime>(new[] { start, start.AddSeconds(2), start.AddSeconds(10) }));
        Invoke(model, "RenderTrafficGraph");
        Assert.Equal(4194304, model.GraphMaximumBytesPerSecond);
        Assert.Equal("МБ/с", model.GraphSpeedUnitText);
        Assert.Equal("4", model.GraphScaleTopText);
        Assert.Equal("2", model.GraphScaleMiddleText);
        Assert.Equal("−1 мин", model.GraphHistoryStartText);
        Assert.Equal("−30 с", model.GraphHistoryMiddleText);
        Assert.Contains(model.TrafficDownLinePoints, point => Math.Abs(point.X - 780) < 0.01);
        Assert.Equal(900, model.TrafficDownLinePoints[^1].X);
        Invoke(model, "ResetTrafficGraph");
        Assert.Empty(model.TrafficDownLinePoints);
        Assert.Equal("Начало", model.GraphHistoryStartText);
    });

    private static void Invoke(MainViewModel model, string name, params object[] args) =>
        typeof(MainViewModel).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(model, args);
}
