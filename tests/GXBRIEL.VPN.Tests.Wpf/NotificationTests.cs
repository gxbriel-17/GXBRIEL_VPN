using GXBRIEL.VPN.App.ViewModels;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class NotificationTests
{
    [Fact]
    public void DisabledSystemNotificationsStillAppearInApp() => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        model.NotificationsEnabled = false;
        var dispatched = 0;
        model.NotificationDispatched += (_, _, _) => dispatched++;
        model.ShowToast("Проверка", "Сообщение");
        Assert.True(model.IsToastVisible);
        Assert.Equal("Проверка", model.Notifications[0].Title);
        Assert.Equal(0, dispatched);
        model.DismissToast();
        Assert.False(model.IsToastVisible);
    });

    [Fact]
    public void RepeatedNotificationsAreSuppressedAndHistoryIsBounded() => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        model.ClearNotificationsCommand.Execute(null);
        model.ShowToast("Повтор", "Сообщение", notifyTray: false);
        model.ShowToast("Повтор", "Сообщение", notifyTray: false);
        Assert.Single(model.Notifications);
        for (var i = 0; i < 40; i++) model.ShowToast($"Событие {i}", "Сообщение", notifyTray: false);
        Assert.Equal(30, model.Notifications.Count);
        Assert.Equal("Событие 39", model.Notifications[0].Title);
        model.DismissToast();
    });

    [Fact]
    public void ErrorNotificationDoesNotExposeRawStatusCredentials() => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        model.StatusMessage = "Ошибка обновления подписки: https://example.invalid/private-token";
        Assert.Equal(NotificationSeverity.Error, model.ToastSeverity);
        Assert.DoesNotContain("private-token", model.ToastMessage);
        model.DismissToast();
    });
}
