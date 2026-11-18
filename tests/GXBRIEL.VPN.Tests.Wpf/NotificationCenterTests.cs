using System.Windows;
using System.Windows.Input;
using GXBRIEL.VPN.App;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class NotificationCenterTests
{
    [Fact]
    public void EscapeClosesNotificationCenterBeforeClearingSearch() => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        PresentationFixture.Set(model, "_searchQuery", "keep this search");
        var window = new MainWindow(model) { SuppressAutoInitialize = true, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            model.OpenNotificationCenterCommand.Execute(null);
            window.UpdateLayout();
            Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("NotificationCenter")).Visibility);
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            window.RaiseEvent(key);
            Assert.True(key.Handled);
            Assert.False(model.IsNotificationCenterOpen);
            Assert.Equal("keep this search", model.SearchQuery);
        }
        finally { window.DataContext = null; window.Close(); }
    });

    [Fact]
    public void NavigationClosesNotificationCenterWithoutDeletingHistory() => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        model.ShowToast("Подключено", "Соединение установлено", notifyTray: false);
        model.DismissToast();
        model.OpenNotificationCenterCommand.Execute(null);
        model.CurrentScreen = "Settings";
        Assert.False(model.IsNotificationCenterOpen);
        Assert.Single(model.Notifications);
    });
}
