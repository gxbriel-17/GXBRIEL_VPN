using System.Reflection;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.App.Services;
using GXBRIEL.VPN.App.ViewModels;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class RoutingInteractionTests
{
    [Theory]
    [InlineData("https://site.com/path", false)]
    [InlineData("site.com:443", false)]
    [InlineData("bad domain.com", false)]
    [InlineData("*.site.com", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData(" SITE.COM. ", true)]
    [InlineData("пример.рф", true)]
    public void DomainValidation(string input, bool valid) => Assert.Equal(valid, RoutingDomainInput.TryNormalize(input, out _));

    [Fact]
    public Task RuleChangesReloadAndReconfigureAndDuplicateUpdatesExistingRule() => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        var profile = new RoutingProfile { Id = "smart", PresetType = RoutingPresetType.SmartRussia };
        var rules = new List<RoutingRule>();
        var applied = new List<string>();
        Wire(model, profile, rules, applied);
        model.CustomDomainInput = "Example.COM";
        await model.AddCustomDomainRuleAsync();
        Assert.Single(rules);
        Assert.Single(model.CustomDomainRules);
        Assert.Equal("example.com", rules[0].MatchValue);
        model.CustomDomainInput = "example.com";
        model.CustomDomainTarget = "Direct";
        await model.AddCustomDomainRuleAsync();
        Assert.Single(rules);
        Assert.Equal(RoutingTarget.Direct, rules[0].Target);
        await model.RemoveCustomDomainRuleAsync(model.CustomDomainRules[0]);
        Assert.Empty(rules);
        Assert.Empty(model.CustomDomainRules);
        Assert.Equal(new[] { "smart", "smart", "smart" }, applied);
    });

    [Fact]
    public Task ApplicationsProfileCannotActivateWithoutTun() => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        var profile = new RoutingProfile { Id = "apps", Name = "Только приложения", PresetType = RoutingPresetType.SelectedApps };
        var applied = new List<string>();
        Wire(model, profile, [], applied);
        model.ConnectionMode = ConnectionMode.SystemProxy;
        await model.SelectRoutingPresetAsync("Apps");
        Assert.Empty(applied);
        Assert.Contains("TUN", model.StatusMessage);
    });

    [Fact]
    public Task SwitchingProfileReplacesVisibleRules() => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        var profile = new RoutingProfile { Id = "full", Name = "Весь трафик", PresetType = RoutingPresetType.FullVpn };
        var rules = new List<RoutingRule> { new() { Id = "new", IsUserCustom = true, MatchValue = "new.example" } };
        Wire(model, profile, rules, []);
        model.CustomDomainRules.Add(new("old", "old.example", "Напрямую"));
        await model.SelectRoutingPresetAsync("Full");
        Assert.Equal("new.example", Assert.Single(model.CustomDomainRules).Domain);
    });

    private static void Wire(MainViewModel model, RoutingProfile profile, List<RoutingRule> rules, List<string> applied)
    {
        var repository = DispatchProxy.Create<IRoutingProfileRepository, ProbeStub>();
        ((ProbeStub)(object)repository).Handler = (method, args) => method.Name switch
        {
            "GetDefaultProfileAsync" => Task.FromResult(profile),
            "GetAllProfilesAsync" => Task.FromResult<IReadOnlyList<RoutingProfile>>(new[] { profile }),
            "GetRulesByProfileIdAsync" => Task.FromResult<IReadOnlyList<RoutingRule>>(rules.ToList()),
            "SetDefaultProfileAsync" => Task.CompletedTask,
            "SaveRuleAsync" => Save((RoutingRule)args[0]!),
            "DeleteRuleAsync" => Delete((string)args[0]!),
            _ => throw new InvalidOperationException(method.Name)
        };
        Task Save(RoutingRule rule) { rules.RemoveAll(r => r.Id == rule.Id); rules.Add(rule); return Task.CompletedTask; }
        Task Delete(string id) { rules.RemoveAll(r => r.Id == id); return Task.CompletedTask; }
        var coordinator = DispatchProxy.Create<IConnectionCoordinator, ProbeStub>();
        ((ProbeStub)(object)coordinator).Handler = (_, args) => { applied.Add((string)args[0]!); return Task.CompletedTask; };
        PresentationFixture.Set(model, "_routingRepo", repository);
        PresentationFixture.Set(model, "_connectionCoordinator", coordinator);
    }
}
