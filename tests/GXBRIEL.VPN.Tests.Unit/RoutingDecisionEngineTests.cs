using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Routing;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public class RoutingDecisionEngineTests
{
    private readonly ICuratedServiceStore _serviceStore;
    private readonly RoutingDecisionEngine _engine;

    public RoutingDecisionEngineTests()
    {
        _serviceStore = new CuratedServiceStore();
        _engine = new RoutingDecisionEngine();
    }

    [Theory]
    [InlineData("192.168.1.1", RoutingTarget.Direct)]
    [InlineData("192.168.0.105", RoutingTarget.Direct)]
    [InlineData("10.0.0.1", RoutingTarget.Direct)]
    [InlineData("10.200.5.1", RoutingTarget.Direct)]
    [InlineData("172.16.0.1", RoutingTarget.Direct)]
    [InlineData("172.31.255.255", RoutingTarget.Direct)]
    [InlineData("127.0.0.1", RoutingTarget.Direct)]
    public void SmartRussia_LanAndLoopbackIps_RoutedDirect(string ip, RoutingTarget expected)
    {
        var profile = RoutingProfileFactory.CreateSmartRussiaProfile(_serviceStore);
        var decision = _engine.Evaluate(new RoutingInput { DestinationIp = ip }, profile);

        Assert.Equal(expected, decision.Target);
        Assert.True(decision.MatchedRulePriority >= 900, "LAN safety rules must have high priority (>=900)");
    }

    [Theory]
    [InlineData("tbank.ru", RoutingTarget.Direct)]
    [InlineData("auth.tbank.ru", RoutingTarget.Direct)]
    [InlineData("sberbank.ru", RoutingTarget.Direct)]
    [InlineData("online.sberbank.ru", RoutingTarget.Direct)]
    [InlineData("gosuslugi.ru", RoutingTarget.Direct)]
    [InlineData("esia.gosuslugi.ru", RoutingTarget.Direct)]
    [InlineData("yandex.ru", RoutingTarget.Direct)]
    [InlineData("ya.ru", RoutingTarget.Direct)]
    [InlineData("vk.com", RoutingTarget.Direct)]
    [InlineData("mail.ru", RoutingTarget.Direct)]
    [InlineData("ozon.ru", RoutingTarget.Direct)]
    [InlineData("wildberries.ru", RoutingTarget.Direct)]
    [InlineData("kinopoisk.ru", RoutingTarget.Direct)]
    public void SmartRussia_RussianServices_RoutedDirect(string domain, RoutingTarget expected)
    {
        var profile = RoutingProfileFactory.CreateSmartRussiaProfile(_serviceStore);
        var decision = _engine.Evaluate(new RoutingInput { DestinationHost = domain }, profile);

        Assert.Equal(expected, decision.Target);
    }

    [Theory]
    [InlineData("youtube.com", RoutingTarget.Proxy)]
    [InlineData("googlevideo.com", RoutingTarget.Proxy)]
    [InlineData("youtu.be", RoutingTarget.Proxy)]
    [InlineData("instagram.com", RoutingTarget.Proxy)]
    [InlineData("facebook.com", RoutingTarget.Proxy)]
    [InlineData("twitter.com", RoutingTarget.Proxy)]
    [InlineData("x.com", RoutingTarget.Proxy)]
    [InlineData("discord.com", RoutingTarget.Proxy)]
    [InlineData("discord.gg", RoutingTarget.Proxy)]
    [InlineData("openai.com", RoutingTarget.Proxy)]
    [InlineData("chatgpt.com", RoutingTarget.Proxy)]
    [InlineData("claude.ai", RoutingTarget.Proxy)]
    [InlineData("anthropic.com", RoutingTarget.Proxy)]
    [InlineData("docker.com", RoutingTarget.Proxy)]
    [InlineData("hub.docker.com", RoutingTarget.Proxy)]
    [InlineData("medium.com", RoutingTarget.Proxy)]
    [InlineData("notion.so", RoutingTarget.Proxy)]
    public void SmartRussia_BlockedAndProxiedServices_RoutedProxy(string domain, RoutingTarget expected)
    {
        var profile = RoutingProfileFactory.CreateSmartRussiaProfile(_serviceStore);
        var decision = _engine.Evaluate(new RoutingInput { DestinationHost = domain }, profile);

        Assert.Equal(expected, decision.Target);
    }

    [Fact]
    public void SmartRussia_AntiSpoofingSuffixCheck_DoesNotFalseMatch()
    {
        var profile = RoutingProfileFactory.CreateSmartRussiaProfile(_serviceStore);

        // "fake-tbank.ru" is NOT a subdomain of tbank.ru
        var decision = _engine.Evaluate(new RoutingInput { DestinationHost = "fake-tbank.ru" }, profile);

        // Should NOT match the tbank.ru rule -> Fallback target is Proxy
        Assert.Equal(RoutingTarget.Proxy, decision.Target);
    }

    [Fact]
    public void UserOverrideRule_TakesPrecedenceOverCuratedRule()
    {
        var profile = RoutingProfileFactory.CreateSmartRussiaProfile(_serviceStore);

        // Add explicit user override for youtube.com -> Direct (Priority 1500)
        profile.Rules.Insert(0, new RoutingRule
        {
            ProfileId = profile.Id,
            Priority = 1500,
            MatchType = RoutingMatchType.DomainSuffix,
            MatchValue = "youtube.com",
            Target = RoutingTarget.Direct,
            Description = "User override: YouTube direct",
            IsUserCustom = true,
            IsEnabled = true
        });

        var decision = _engine.Evaluate(new RoutingInput { DestinationHost = "youtube.com" }, profile);

        Assert.Equal(RoutingTarget.Direct, decision.Target);
        Assert.Equal(1500, decision.MatchedRulePriority);
    }

    [Fact]
    public void SelectedAppsProfile_ProcessesCorrectly()
    {
        var profile = RoutingProfileFactory.CreateSelectedAppsProfile(_serviceStore);

        // Discord process should be proxied
        var discordDecision = _engine.Evaluate(new RoutingInput { ProcessName = "Discord.exe", DestinationHost = "example.com" }, profile);
        Assert.Equal(RoutingTarget.Proxy, discordDecision.Target);

        // Telegram process should be proxied
        var tgDecision = _engine.Evaluate(new RoutingInput { ProcessName = "Telegram.exe", DestinationHost = "example.com" }, profile);
        Assert.Equal(RoutingTarget.Proxy, tgDecision.Target);

        // Any unspecified process or general traffic should fallback to Direct
        var notepadDecision = _engine.Evaluate(new RoutingInput { ProcessName = "notepad.exe", DestinationHost = "example.com" }, profile);
        Assert.Equal(RoutingTarget.Direct, notepadDecision.Target);
    }

    [Fact]
    public void FullVpnProfile_ProxiesAllExternalTraffic_WhilePreservingLan()
    {
        var profile = RoutingProfileFactory.CreateFullVpnProfile(_serviceStore);

        // LAN
        var lanDecision = _engine.Evaluate(new RoutingInput { DestinationIp = "192.168.1.1" }, profile);
        Assert.Equal(RoutingTarget.Direct, lanDecision.Target);

        // External Russian domain
        var yandexDecision = _engine.Evaluate(new RoutingInput { DestinationHost = "yandex.ru" }, profile);
        Assert.Equal(RoutingTarget.Proxy, yandexDecision.Target);

        // External foreign domain
        var googleDecision = _engine.Evaluate(new RoutingInput { DestinationHost = "google.com" }, profile);
        Assert.Equal(RoutingTarget.Proxy, googleDecision.Target);
    }

    [Fact]
    public void ExplainRoute_ProvidesDetailedStepByStepTrace()
    {
        var profile = RoutingProfileFactory.CreateSmartRussiaProfile(_serviceStore);
        var result = _engine.ExplainRoute("auth.tbank.ru", null, profile);

        Assert.NotNull(result);
        Assert.Equal("auth.tbank.ru", result.Query);
        Assert.Equal(RoutingTarget.Direct, result.Decision.Target);
        Assert.NotEmpty(result.EvaluationSteps);
        Assert.Contains(result.EvaluationSteps, s => s.Contains("[MATCH]"));
    }
}
