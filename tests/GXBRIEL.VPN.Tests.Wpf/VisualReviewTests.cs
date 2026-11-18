using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GXBRIEL.VPN.App;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class VisualReviewTests
{
    private static string SourceLocation([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    [Theory]
    [InlineData("Servers", 706, 566, false)]
    [InlineData("Servers", 1020, 740, false)]
    [InlineData("Servers", 1360, 900, false)]
    [InlineData("Home", 1020, 740, false)]
    [InlineData("Home-Connected", 1020, 740, false)]
    [InlineData("Home-Connected", 1426, 718, false)]
    [InlineData("Routing", 706, 566, false)]
    [InlineData("Routing", 1360, 900, false)]
    [InlineData("Settings", 1020, 740, false)]
    [InlineData("Settings-Feedback", 706, 566, false)]
    [InlineData("Cores", 1360, 900, false)]
    [InlineData("Subscriptions", 706, 566, true)]
    public void RenderRealWindowWithIsolatedDemoData(string screen, int width, int height, bool modal) => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        PresentationFixture.Set(model, "_currentScreen", screen is "Cores" or "Settings-Feedback" ? "Settings" : screen == "Home-Connected" ? "Home" : screen);
        if (screen == "Settings-Feedback")
        {
            model.SettingsSaveStatusText = "Сохранено в 12:34:56";
            model.IsBusy = true;
            model.StatusMessage = "Создание снимка базы данных (VACUUM INTO)...";
            model.ShowToast("Настройки обновлены", "Параметры сохранены. Новые сетевые параметры используются при следующем подключении.", notifyTray: false);
        }
        if (screen == "Home-Connected")
        {
            var node = model.Nodes[0].DomainNode;
            node.CustomRemark = "Amsterdam 01";
            node.CountryCode = "NL";
            node.Security = GXBRIEL.VPN.Domain.Enums.SecurityType.Reality;
            model.SelectedNode = model.Nodes[0];
            PresentationFixture.Set(model, "_dashboardActiveNode", node);
            PresentationFixture.Set(model, "_dashboardConnectionState", GXBRIEL.VPN.Domain.Enums.ConnectionState.Connected);
            PresentationFixture.Set(model, "_activeRoutingPreset", "Умный режим");
            model.ConnectionStateText = "Подключено";
            model.IsConnected = true;
            model.ActiveProtocolText = "VLESS · Reality";
            model.ActiveLatencyText = "38 ms";
            model.ConnectionDurationText = "00:12:31";
            model.SessionTotalBytesText = "12,4 МБ";
            model.SessionDownloadedText = "11,2 МБ";
            model.SessionUploadedText = "1,2 МБ";
            model.TrafficDownText = "1,2 МБ/с";
            model.TrafficUpText = "84,2 КБ/с";
            model.TrafficPeakSpeedText = "2,7 МБ/с";
            model.IsTrafficGraphVisible = true;
            var down = new[] { .2, .35, .45, 1.1, .7, 1.5, 1.0, .8, .5, .6, 2.7, .9, .7, 1.3, .85, 1.6, .7, 1.2 };
            var up = new[] { .02, .04, .03, .07, .05, .08, .06, .05, .03, .04, .09, .06, .05, .07, .05, .09, .06, 84.2 / 1024 };
            PresentationFixture.Set(model, "_downlinkHistory", new Queue<double>(down.Select(value => value * 1048576)));
            PresentationFixture.Set(model, "_uplinkHistory", new Queue<double>(up.Select(value => value * 1048576)));
            PresentationFixture.Set(model, "_trafficSampleTimes", new Queue<DateTime>(Enumerable.Range(0, down.Length).Select(i => DateTime.UtcNow.AddSeconds(-2 * (down.Length - 1 - i)))));
            typeof(GXBRIEL.VPN.App.ViewModels.MainViewModel).GetMethod("RenderTrafficGraph", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(model, null);
            model.ShowToast("Подписка обновлена", "Доступно 24 сервера.", GXBRIEL.VPN.App.ViewModels.NotificationSeverity.Success, notifyTray: false);
            model.ShowToast("VPN подключён", "Нидерланды · Amsterdam 01", GXBRIEL.VPN.App.ViewModels.NotificationSeverity.Success, notifyTray: false);
            model.DismissToast();
        }
        if (screen == "Cores")
        {
            PresentationFixture.Set(model, "_selectedSettingsSection", "Cores");
            foreach (var (id, name) in new[] { ("xray", "Xray-core"), ("sing-box", "sing-box"),
                ("v2fly", "V2Ray (V2Fly)"), ("mihomo", "Mihomo (Clash Meta)"), ("hysteria2", "Hysteria 2") })
                model.Cores.Add(new(new() { CoreId = id, DisplayName = name }));
        }
        PresentationFixture.Set(model, "_isAddSubModalOpen", modal);
        PresentationFixture.Set(model, "_subModalTitle", "Добавить подписку");
        PresentationFixture.Set(model, "_subModalSubmitText", "Добавить");
        PresentationFixture.Set(model, "_newSubFetchMode", "Auto");
        PresentationFixture.Set(model, "_subscriptionFormError", modal ? "Введите полный URL подписки, начинающийся с https:// или http://." : "");
        var window = new MainWindow(model)
        {
            SuppressAutoInitialize = true, ShowActivated = false,
            Width = width, Height = height, ShowInTaskbar = false
        };
        try
        {
            window.Show();
            window.UpdateLayout();
            // Finish existing page transitions before capturing.
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background,
                (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
            Dispatcher.PushFrame(frame);
            timer.Stop();
            window.UpdateLayout();
            Assert.True(window.ActualWidth >= 706);
            Assert.True(window.ActualHeight >= 566);
            var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var root = new DirectoryInfo(Path.GetDirectoryName(SourceLocation())!);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "GXBRIEL_VPN.sln"))) root = root.Parent;
            Assert.NotNull(root);
            var output = Path.Combine(root!.FullName, "artifacts", "gui-improvements-20261017", "screenshots");
            Directory.CreateDirectory(output);
            using var stream = File.Create(Path.Combine(output, $"{screen.ToLowerInvariant()}-{width}x{height}{(modal ? "-modal" : "")}.png"));
            encoder.Save(stream);
        }
        finally { window.DataContext = null; window.Close(); }
    });
}
