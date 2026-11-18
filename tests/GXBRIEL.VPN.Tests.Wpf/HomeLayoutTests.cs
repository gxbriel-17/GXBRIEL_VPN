using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GXBRIEL.VPN.App;
using GXBRIEL.VPN.App.ViewModels;
using GXBRIEL.VPN.Domain.Enums;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class HomeLayoutTests
{
    [Theory]
    [InlineData(706, 566, false, true)]
    [InlineData(800, 600, false, true)]
    [InlineData(1024, 768, false, true)]
    [InlineData(1280, 720, false, true)]
    [InlineData(1366, 768, false, true)]
    [InlineData(1426, 718, false, true)]
    [InlineData(1920, 1080, false, true)]
    [InlineData(1024, 768, true, true)]
    [InlineData(1426, 718, true, true)]
    [InlineData(1024, 768, false, false)]
    [InlineData(1426, 718, false, false)]
    public void HomeFillsViewportAndKeepsControlsInsideCards(int width, int height, bool privateRoute, bool connected) => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        PresentationFixture.Set(model, "_activeRoutingPreset", "Умный режим");
        model.CurrentScreen = "Home";
        model.IsConnected = connected;
        model.IsConnecting = false;
        model.IsPrivateRouteMode = privateRoute;
        model.IsTrafficGraphVisible = true;
        model.ConnectionStateText = privateRoute ? "Защищено (Tor)" : connected ? "Подключено" : "Отключено";
        model.ActiveNodeSummary = "NL · Amsterdam | Premium Reality | Длинное название сервера";
        model.ActiveProtocolText = "VLESS";
        model.ActiveLatencyText = "38 ms";
        model.ActiveLocationText = "Нидерланды";
        model.ConnectionDurationText = "00:12:31";
        model.TrafficDownText = "3,2 МБ/с";
        model.TrafficUpText = "440 КБ/с";
        model.TrafficPeakSpeedText = "3,6 МБ/с";
        model.SessionDownloadedText = "1,4 ГБ";
        model.SessionUploadedText = "82 МБ";
        model.SessionTotalBytesText = "1,5 ГБ";
        model.PrivateRouteEntrySummary = "Amsterdam · VLESS Reality";
        model.PrivateRouteTorExitCountry = "Швейцария";
        model.PrivateRouteTorExitIp = "—";
        PresentationFixture.Set(model, "_dashboardConnectionState", connected ? ConnectionState.Connected : ConnectionState.Disconnected);
        PresentationFixture.Set(model, "_dashboardActiveNode", model.Nodes[0].DomainNode);
        model.Nodes[0].DomainNode.Remark = "NL · Amsterdam | Premium Reality | Длинное название сервера";
        model.Nodes[0].DomainNode.CountryCode = "NL";
        model.SelectedNode = model.Nodes[0];
        model.PrivateRouteState = privateRoute ? PrivateRouteState.Connected : PrivateRouteState.Disabled;
        model.PrivateRouteTorVerified = privateRoute && connected;
        model.PrivateRoutePrivacyLockActive = privateRoute;
        if (privateRoute)
        {
            PresentationFixture.Set(model, "_dashboardPrivateEntryName", "Amsterdam · VLESS Reality");
            PresentationFixture.Set(model, "_dashboardPrivateEntryCountry", "NL");
            PresentationFixture.Set(model, "_dashboardPrivateEntryProtocol", (ProxyProtocol?)ProxyProtocol.Vless);
        }
        model.GraphMaximumBytesPerSecond = 4194304;
        model.GraphHistoryStartText = "−58 с";
        model.GraphHistoryMiddleText = "−29 с";
        model.TrafficDownLinePoints = new PointCollection { new(0, 109), new(75, 108), new(125, 80), new(175, 95), new(225, 60), new(275, 75), new(325, 95), new(400, 103), new(450, 28), new(490, 85), new(550, 98), new(625, 70), new(675, 90), new(725, 54), new(800, 92), new(900, 105) };
        model.TrafficDownGraphPoints = new PointCollection(model.TrafficDownLinePoints);
        model.TrafficDownGraphPoints.Add(new Point(900, 118));
        model.TrafficDownGraphPoints.Add(new Point(0, 118));
        model.TrafficUpLinePoints = new PointCollection { new(0, 113), new(125, 110), new(225, 106), new(325, 111), new(450, 102), new(550, 109), new(675, 107), new(800, 110), new(900, 113) };
        model.ClearNotificationsCommand.Execute(null);
        model.ShowToast("Подключение", "Проверяем доступность сети через VPN.", notifyTray: false);
        model.ShowToast("Список серверов обновлён", "Подписка синхронизирована. Доступно 24 сервера.", NotificationSeverity.Success, notifyTray: false);
        model.ShowToast("VPN подключён", "Нидерланды · VLESS · 38 ms", NotificationSeverity.Success, notifyTray: false);
        if (!connected)
        {
            model.ClearNotificationsCommand.Execute(null);
            model.TrafficDownText = model.TrafficUpText = model.TrafficPeakSpeedText = "0 Б/с";
            model.SessionDownloadedText = model.SessionUploadedText = "0 Б";
            model.SessionTotalBytesText = "0 Б";
            model.ConnectionDurationText = "00:00:00";
            model.GraphMaximumBytesPerSecond = 1024;
            model.GraphHistoryStartText = "Начало";
            model.GraphHistoryMiddleText = "";
            model.TrafficDownLinePoints = model.TrafficDownGraphPoints = model.TrafficUpLinePoints = new PointCollection();
        }
        model.DismissToast();
        var window = new MainWindow(model) { SuppressAutoInitialize = true, ShowActivated = false, ShowInTaskbar = false, Width = width, Height = height };
        try
        {
            window.Show();
            Settle(window);
            var home = (ScrollViewer)window.FindName("HomeScrollViewer");
            var hero = (FrameworkElement)window.FindName("HeroZone");
            var secondary = (FrameworkElement)window.FindName("SecondaryZone");
            var power = (FrameworkElement)window.FindName("PowerButton");
            var status = (FrameworkElement)window.FindName("HeroStatusArea");
            Assert.True(home.ScrollableWidth < 1);
            AssertInside(power, hero);
            AssertInside(status, hero);
            if (width >= 1024)
            {
                Assert.True(home.ScrollableHeight < 1, $"Outer page scrolls by {home.ScrollableHeight}px at {width}x{height}");
                Assert.InRange(Math.Abs(hero.ActualHeight - secondary.ActualHeight), 0, 1);
                Assert.InRange(Math.Abs(hero.TranslatePoint(new Point(), home).Y - secondary.TranslatePoint(new Point(), home).Y), 0, 1);
            }
            SaveScreenshot(window, $"home-{width}x{height}-{(privateRoute ? "private-route" : connected ? "connected" : "disconnected")}.png");

            if (width >= 1024 && !privateRoute)
            {
                var telemetry = (FrameworkElement)window.FindName("TrafficTelemetryCard");
                var expandedHeight = telemetry.ActualHeight;
                model.IsTrafficGraphVisible = false;
                Settle(window);
                Assert.True(telemetry.ActualHeight < expandedHeight, "Hiding the graph must release unused card space.");
                Assert.True(home.ScrollableHeight < 1);
                if (width == 1426 && connected) SaveScreenshot(window, "home-1426x718-graph-hidden.png");
                model.IsTrafficGraphVisible = true;
                Settle(window);
            }

            // A long history must scroll inside its own card without growing the page.
            for (var i = 0; i < 30; i++) model.ShowToast($"Событие {i}", "Изменение состояния VPN", notifyTray: false);
            model.DismissToast();
            model.OpenNotificationCenterCommand.Execute(null);
            Settle(window);
            var events = (ScrollViewer)window.FindName("EventsScrollViewer");
            Assert.True(events.ScrollableHeight > 0);
            if (width >= 1024) Assert.True(home.ScrollableHeight < 1);
            if (width == 1426 && connected && !privateRoute) SaveScreenshot(window, "notifications-1426x718.png");
            model.CloseNotificationCenterCommand.Execute(null);
        }
        finally { window.DataContext = null; window.Close(); }
    });

    private static void AssertInside(FrameworkElement child, FrameworkElement parent)
    {
        var bounds = child.TransformToAncestor(parent).TransformBounds(new Rect(child.RenderSize));
        Assert.True(bounds.Top >= 0 && bounds.Bottom <= parent.ActualHeight + 1, $"{child.Name} clipped vertically: {bounds} in {parent.ActualHeight}");
        Assert.True(bounds.Left >= 0 && bounds.Right <= parent.ActualWidth + 1, $"{child.Name} clipped horizontally: {bounds} in {parent.ActualWidth}");
    }

    private static void Settle(Window window)
    {
        window.UpdateLayout();
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(450), DispatcherPriority.Background, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        timer.Stop();
        window.UpdateLayout();
    }

    private static void SaveScreenshot(Window window, string name, [System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        var root = new DirectoryInfo(Path.GetDirectoryName(source)!);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "GXBRIEL_VPN.sln"))) root = root.Parent;
        var output = Path.Combine(root!.FullName, "artifacts", "layout-fill-review");
        Directory.CreateDirectory(output);
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(output, name));
        encoder.Save(file);
    }
}
