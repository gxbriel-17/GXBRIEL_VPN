using GXBRIEL.VPN.App.Services;
using Xunit;
using System.Reflection;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class SubscriptionFormTests
{
    [Fact]
    public void EditingDeletedSubscriptionDoesNotCreateAnotherSubscription() => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        var repository = DispatchProxy.Create<ISubscriptionRepository, MissingSubscriptionRepository>();
        PresentationFixture.Set(model, "_repository", repository);
        PresentationFixture.Set(model, "_editingSubscriptionId", "deleted-subscription");
        PresentationFixture.Set(model, "_newSubUrl", "https://example.invalid/feed");
        PresentationFixture.Set(model, "_newSubName", "Demo");
        model.AddSubscriptionAsync().GetAwaiter().GetResult();
        Assert.Contains("уже удалена", model.SubscriptionFormError);
        Assert.False(model.IsBusy);
        Assert.Equal(new[] { "GetSubscriptionByIdAsync" }, ((MissingSubscriptionRepository)(object)repository).Calls);
    });

    [Theory]
    [InlineData("")]
    [InlineData("relative/path")]
    [InlineData("file:///C:/private.txt")]
    [InlineData("ftp://example.invalid/feed")]
    [InlineData("vless://example.invalid:443")]
    public void RejectsNonHttpSubscriptionBeforePersistence(string url) =>
        Assert.NotEmpty(SubscriptionFormValidation.Validate(url, 60));

    [Theory]
    [InlineData(-1)]
    [InlineData(525601)]
    [InlineData(int.MaxValue)]
    public void RejectsIntervalsThatWouldOverflowOrAreOutsideSupportedRange(int minutes) =>
        Assert.NotEmpty(SubscriptionFormValidation.Validate("https://example.invalid/feed", minutes));

    [Theory]
    [InlineData("https://example.invalid/feed", 0)]
    [InlineData(" http://example.invalid/feed ", 60)]
    [InlineData("https://example.invalid/feed", 525600)]
    public void AcceptsSupportedUrlAndInterval(string url, int minutes) =>
        Assert.Empty(SubscriptionFormValidation.Validate(url, minutes));
}

public class MissingSubscriptionRepository : DispatchProxy
{
    public List<string> Calls { get; } = new();
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        Calls.Add(targetMethod!.Name);
        if (targetMethod.Name == "GetSubscriptionByIdAsync") return Task.FromResult<Subscription?>(null);
        throw new InvalidOperationException("Unexpected repository write: " + targetMethod.Name);
    }
}
