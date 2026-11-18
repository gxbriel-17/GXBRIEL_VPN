using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GXBRIEL.VPN.App;
using GXBRIEL.VPN.App.ViewModels;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.App.Diagnostics;

public static class ScreenshotCapture
{
    public static void CaptureScreenshots(string outputDir)
    {
        try
        {
            Directory.CreateDirectory(outputDir);

            var vm = new MainViewModel();
            var win = new MainWindow
            {
                SuppressAutoInitialize = true,
                DataContext = vm,
                Width = 1100,
                Height = 740,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 50,
                Top = 50,
                ShowInTaskbar = false
            };

            win.Show();
            DoEvents();

            // Populate sample nodes if empty
            if (vm.Nodes.Count == 0)
            {
                var sampleNodes = new List<(ProxyNode, NodeHealth?, string)>
                {
                    (
                        new ProxyNode { Id = "node-nl-4758", Remark = "Netherlands-4758", Protocol = ProxyProtocol.Vless, Address = "194.36.178.43", Port = 443, Security = SecurityType.Reality, IsFavorite = true },
                        new NodeHealth { NodeId = "node-nl-4758", Status = NodeHealthStatus.Healthy, MedianRttMs = 77, LastRttMs = 77, P95RttMs = 82, JitterMs = 2, Score = 98, Confidence = 95, SampleCount = 10, LastTestedAt = DateTime.UtcNow },
                        "27.7 Mbps"
                    ),
                    (
                        new ProxyNode { Id = "node-nl-2410", Remark = "Netherlands-2410", Protocol = ProxyProtocol.Vless, Address = "194.36.178.44", Port = 443, Security = SecurityType.Reality, IsFavorite = true },
                        new NodeHealth { NodeId = "node-nl-2410", Status = NodeHealthStatus.Healthy, MedianRttMs = 81, LastRttMs = 81, P95RttMs = 88, JitterMs = 3, Score = 95, Confidence = 92, SampleCount = 8, LastTestedAt = DateTime.UtcNow },
                        "21.2 Mbps"
                    ),
                    (
                        new ProxyNode { Id = "node-cz-2432", Remark = "Czechia-2432", Protocol = ProxyProtocol.Vless, Address = "cz1.gxbriel.net", Port = 443, Security = SecurityType.Reality, IsFavorite = true },
                        new NodeHealth { NodeId = "node-cz-2432", Status = NodeHealthStatus.Healthy, MedianRttMs = 124, LastRttMs = 124, P95RttMs = 135, JitterMs = 4, Score = 88, Confidence = 85, SampleCount = 6, LastTestedAt = DateTime.UtcNow },
                        "—"
                    ),
                    (
                        new ProxyNode { Id = "node-pl-3459", Remark = "Poland-3459", Protocol = ProxyProtocol.Vless, Address = "pl1.gxbriel.net", Port = 443, Security = SecurityType.Reality },
                        new NodeHealth { NodeId = "node-pl-3459", Status = NodeHealthStatus.Healthy, MedianRttMs = 139, LastRttMs = 139, P95RttMs = 150, JitterMs = 5, Score = 84, Confidence = 80, SampleCount = 5, LastTestedAt = DateTime.UtcNow },
                        "—"
                    ),
                    (
                        new ProxyNode { Id = "node-uk-7435", Remark = "UK-7435", Protocol = ProxyProtocol.Vless, Address = "uk1.gxbriel.net", Port = 443, Security = SecurityType.Reality },
                        new NodeHealth { NodeId = "node-uk-7435", Status = NodeHealthStatus.Healthy, MedianRttMs = 142, LastRttMs = 142, P95RttMs = 155, JitterMs = 6, Score = 82, Confidence = 78, SampleCount = 12, LastTestedAt = DateTime.UtcNow },
                        "—"
                    ),
                    (
                        new ProxyNode { Id = "node-dead-01", Remark = "Frankfurt-Dead-Node", Protocol = ProxyProtocol.Vless, Address = "192.0.2.1", Port = 443, Security = SecurityType.Reality },
                        new NodeHealth { NodeId = "node-dead-01", Status = NodeHealthStatus.Dead, MedianRttMs = 0, LastRttMs = 0, P95RttMs = 0, JitterMs = 0, Score = 0, Confidence = 0, SampleCount = 3, LastFailureReason = "Connection timeout", LastTestedAt = DateTime.UtcNow },
                        "—"
                    )
                };

                foreach (var (pn, nh, spd) in sampleNodes)
                {
                    var item = new ProxyNodeItemViewModel(pn, nh);
                    item.Speed = spd;
                    vm.Nodes.Add(item);
                }

                vm.TotalNodesCount = vm.Nodes.Count;
                vm.HealthyNodesCount = vm.Nodes.Count(n => n.Status == "Работает");
                vm.DegradedNodesCount = 0;
                vm.QuarantinedNodesCount = 0;
                vm.ApplyNodeFilters();
            }

            // Ensure sample subscriptions
            if (vm.Subscriptions.Count == 0)
            {
                vm.Subscriptions.Add(new SubscriptionItemViewModel(new Subscription
                {
                    Id = "sub-main",
                    Name = "Vless-Global-Premium",
                    Url = "https://example.invalid/subscription/demo",
                    Enabled = true,
                    LastImportedNodeCount = 28,
                    LastHttpStatus = 200,
                    LastSuccessAt = DateTime.UtcNow.AddHours(-1),
                    NextUpdateAt = DateTime.UtcNow.AddHours(23)
                }));
            }

            // 01-home-disconnected.png
            win.Width = 1180;
            win.Height = 780;
            vm.CurrentScreen = "Home";
            vm.IsConnected = false;
            vm.IsConnecting = false;
            vm.ConnectionStateText = "Отключено";
            vm.SelectedServerLocationText = "AUTO · Рекомендуемый сервер";
            vm.TrafficDownText = "0.0 Мбит/с";
            vm.TrafficUpText = "0.0 Мбит/с";
            vm.ConnectionDurationText = "00:00:00";
            vm.CloseAllModals();
            DoEvents();
            SaveWindowVisual(win, Path.Combine(outputDir, "01-home-disconnected.png"));

            // 02-home-connected.png
            vm.IsConnected = true;
            vm.IsConnecting = false;
            vm.ConnectionStateText = "Подключено";
            vm.SelectedServerLocationText = "🇳🇱 Netherlands-4758 · 77 ms";
            vm.TrafficDownText = "27.7 Мбит/с";
            vm.TrafficUpText = "1.2 Мбит/с";
            vm.ConnectionDurationText = "00:14:32";
            DoEvents();
            SaveWindowVisual(win, Path.Combine(outputDir, "02-home-connected.png"));

            // 03-home-connecting.png
            vm.IsConnected = false;
            vm.IsConnecting = true;
            vm.ConnectionStateText = "Подключение...";
            vm.SelectedServerLocationText = "AUTO · Проверка маршрута...";
            DoEvents();
            SaveWindowVisual(win, Path.Combine(outputDir, "03-home-connecting.png"));
            vm.IsConnecting = false;

            // 04-servers.png
            vm.CurrentScreen = "Servers";
            vm.IsNodeDetailOpen = false;
            DoEvents();
            SaveWindowVisual(win, Path.Combine(outputDir, "04-servers.png"));

            // 05-server-details.png
            if (vm.FilteredNodes.Any())
            {
                vm.OpenNodeDetailCommand.Execute(vm.FilteredNodes.First());
            }
            DoEvents();
            SaveWindowVisual(win, Path.Combine(outputDir, "05-server-details.png"));
            vm.IsNodeDetailOpen = false;

            // 06-subscriptions.png
            vm.CurrentScreen = "Subscriptions";
            DoEvents();
            SaveWindowVisual(win, Path.Combine(outputDir, "06-subscriptions.png"));

            // 07-routing.png
            vm.CurrentScreen = "Routing";
            DoEvents();
            SaveWindowVisual(win, Path.Combine(outputDir, "07-routing.png"));

            // 08-settings-general.png
            vm.CurrentScreen = "Settings";
            vm.SelectSettingsSectionCommand.Execute("General");
            DoEvents();
            SaveWindowVisual(win, Path.Combine(outputDir, "08-settings-general.png"));

            // 09-settings-automation.png
            vm.CurrentScreen = "Settings";
            vm.SelectSettingsSectionCommand.Execute("Automation");
            DoEvents();
            SaveWindowVisual(win, Path.Combine(outputDir, "09-settings-automation.png"));

            // 10-settings-cores.png
            vm.CurrentScreen = "Settings";
            vm.SelectSettingsSectionCommand.Execute("Cores");
            if (vm.Cores.Count == 0 || vm.Cores.All(c => c.CurrentVersion == "—"))
            {
                vm.Cores.Clear();
                vm.Cores.Add(new CorePackageItemViewModel(new CorePackageMetadata
                {
                    CoreId = "xray",
                    DisplayName = "Xray-core",
                    ReleaseChannel = ReleaseChannel.Stable,
                    CurrentVersion = "26.7.28",
                    CandidateVersion = "26.7.28",
                    State = CoreInstallState.Installed,
                    LastVerifiedAt = DateTime.UtcNow
                }));
                vm.Cores.Add(new CorePackageItemViewModel(new CorePackageMetadata
                {
                    CoreId = "sing-box",
                    DisplayName = "sing-box",
                    ReleaseChannel = ReleaseChannel.Stable,
                    CurrentVersion = "1.13.19",
                    CandidateVersion = "1.13.19",
                    State = CoreInstallState.Installed,
                    LastVerifiedAt = DateTime.UtcNow
                }));
                vm.Cores.Add(new CorePackageItemViewModel(new CorePackageMetadata
                {
                    CoreId = "mihomo",
                    DisplayName = "Mihomo (Clash Meta)",
                    ReleaseChannel = ReleaseChannel.Stable,
                    CurrentVersion = "",
                    State = CoreInstallState.NotInstalled
                }));
                vm.Cores.Add(new CorePackageItemViewModel(new CorePackageMetadata
                {
                    CoreId = "v2ray",
                    DisplayName = "V2Ray (V2Fly)",
                    ReleaseChannel = ReleaseChannel.Stable,
                    CurrentVersion = "",
                    State = CoreInstallState.NotInstalled
                }));
                vm.Cores.Add(new CorePackageItemViewModel(new CorePackageMetadata
                {
                    CoreId = "hysteria2",
                    DisplayName = "Hysteria 2",
                    ReleaseChannel = ReleaseChannel.Stable,
                    CurrentVersion = "",
                    State = CoreInstallState.NotInstalled
                }));
                vm.Cores.Add(new CorePackageItemViewModel(new CorePackageMetadata
                {
                    CoreId = "naiveproxy",
                    DisplayName = "NaiveProxy",
                    ReleaseChannel = ReleaseChannel.Stable,
                    CurrentVersion = "",
                    State = CoreInstallState.NotInstalled
                }));
                vm.Cores.Add(new CorePackageItemViewModel(new CorePackageMetadata
                {
                    CoreId = "tuic",
                    DisplayName = "TUIC Client",
                    ReleaseChannel = ReleaseChannel.Stable,
                    CurrentVersion = "",
                    State = CoreInstallState.NotInstalled
                }));
                vm.Cores.Add(new CorePackageItemViewModel(new CorePackageMetadata
                {
                    CoreId = "juicity",
                    DisplayName = "Juicity",
                    ReleaseChannel = ReleaseChannel.Stable,
                    CurrentVersion = "",
                    State = CoreInstallState.NotInstalled
                }));
                vm.Cores.Add(new CorePackageItemViewModel(new CorePackageMetadata
                {
                    CoreId = "brook",
                    DisplayName = "Brook",
                    ReleaseChannel = ReleaseChannel.Stable,
                    CurrentVersion = "",
                    State = CoreInstallState.NotInstalled
                }));
                vm.Cores.Add(new CorePackageItemViewModel(new CorePackageMetadata
                {
                    CoreId = "mieru",
                    DisplayName = "Mieru",
                    ReleaseChannel = ReleaseChannel.Stable,
                    CurrentVersion = "",
                    State = CoreInstallState.NotInstalled
                }));
                vm.Cores.Add(new CorePackageItemViewModel(new CorePackageMetadata
                {
                    CoreId = "overtls",
                    DisplayName = "OverTLS",
                    ReleaseChannel = ReleaseChannel.Stable,
                    CurrentVersion = "",
                    State = CoreInstallState.NotInstalled
                }));
                vm.Cores.Add(new CorePackageItemViewModel(new CorePackageMetadata
                {
                    CoreId = "shadowquic",
                    DisplayName = "ShadowQUIC",
                    ReleaseChannel = ReleaseChannel.Stable,
                    CurrentVersion = "",
                    State = CoreInstallState.NotInstalled
                }));
                vm.Cores.Add(new CorePackageItemViewModel(new CorePackageMetadata
                {
                    CoreId = "hysteria",
                    DisplayName = "Hysteria v1",
                    ReleaseChannel = ReleaseChannel.Stable,
                    CurrentVersion = "",
                    State = CoreInstallState.NotInstalled
                }));
            }
            DoEvents();
            SaveWindowVisual(win, Path.Combine(outputDir, "10-settings-cores.png"));

            // 11-minimum-window.png (1020x660)
            win.Width = 1020;
            win.Height = 660;
            vm.CurrentScreen = "Home";
            vm.IsConnected = false;
            vm.IsConnecting = false;
            vm.ConnectionStateText = "Отключено";
            vm.SelectedServerLocationText = "AUTO · Рекомендуемый сервер";
            DoEvents();
            SaveWindowVisual(win, Path.Combine(outputDir, "11-minimum-window.png"));

            // 12-dpi-150.png (1180x780 at 144 DPI)
            win.Width = 1180;
            win.Height = 780;
            vm.CurrentScreen = "Servers";
            DoEvents();
            SaveWindowVisual(win, Path.Combine(outputDir, "12-dpi-150.png"), dpi: 144.0);

            win.Close();
        }
        catch (Exception ex)
        {
            var log = Path.Combine(Path.GetTempPath(), "screenshot_error.log");
            File.AppendAllText(log, $"[{DateTime.UtcNow:O}] {ex}\n");
            Console.Error.WriteLine(ex);
            throw;
        }
    }

    private static void DoEvents()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        Thread.Sleep(300);
    }

    private static void SaveWindowVisual(Window window, string filePath, double dpi = 96.0)
    {
        window.UpdateLayout();
        var width = Math.Max((int)window.ActualWidth, (int)window.Width);
        var height = Math.Max((int)window.ActualHeight, (int)window.Height);

        // Adjust pixel dimensions when rendered at different DPI
        int pixelWidth = (int)(width * (dpi / 96.0));
        int pixelHeight = (int)(height * (dpi / 96.0));

        var rtb = new RenderTargetBitmap(pixelWidth, pixelHeight, dpi, dpi, PixelFormats.Pbgra32);
        rtb.Render(window);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using (var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write))
        {
            encoder.Save(fs);
        }

        // ── Post-save validation ──────────────────────────────────────────
        ValidateScreenshot(filePath, pixelWidth, pixelHeight);
    }

    /// <summary>
    /// Reopens the saved PNG and asserts:
    ///   1. File exists and has non-zero size
    ///   2. Pixel dimensions match expected
    ///   3. Image is NOT near-uniform black (variance check)
    /// Throws InvalidOperationException with descriptive message on failure.
    /// </summary>
    private static void ValidateScreenshot(string filePath, int expectedWidth, int expectedHeight)
    {
        if (!File.Exists(filePath))
            throw new InvalidOperationException($"[SCREENSHOT VALIDATION] File not found: {filePath}");

        var fi = new FileInfo(filePath);
        if (fi.Length < 1024)
            throw new InvalidOperationException($"[SCREENSHOT VALIDATION] File too small ({fi.Length} bytes): {filePath}");

        // Reopen from disk to verify actual saved content
        BitmapSource bmp;
        using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read))
        {
            var decoder = new PngBitmapDecoder(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            bmp = decoder.Frames[0];
        }

        // Dimension check
        if (bmp.PixelWidth != expectedWidth || bmp.PixelHeight != expectedHeight)
            throw new InvalidOperationException(
                $"[SCREENSHOT VALIDATION] Dimension mismatch in {Path.GetFileName(filePath)}: " +
                $"expected {expectedWidth}x{expectedHeight}, got {bmp.PixelWidth}x{bmp.PixelHeight}");

        // Non-black variance check: sample every 8th pixel row and column
        var stride = bmp.PixelWidth * 4;
        var pixels = new byte[stride * bmp.PixelHeight];
        bmp.CopyPixels(pixels, stride, 0);

        long nonBlackPixels = 0;
        long totalSampled   = 0;
        const int step = 8;

        for (int y = 0; y < bmp.PixelHeight; y += step)
        {
            for (int x = 0; x < bmp.PixelWidth; x += step)
            {
                int idx = y * stride + x * 4;
                byte b = pixels[idx];
                byte g = pixels[idx + 1];
                byte r = pixels[idx + 2];
                // Pixel is "non-black" if any channel exceeds threshold 15
                if (r > 15 || g > 15 || b > 15) nonBlackPixels++;
                totalSampled++;
            }
        }

        // Require at least 5% non-black pixels (pure black UI is clearly invalid)
        double nonBlackRatio = totalSampled > 0 ? (double)nonBlackPixels / totalSampled : 0;
        if (nonBlackRatio < 0.05)
            throw new InvalidOperationException(
                $"[SCREENSHOT VALIDATION] Image appears near-uniform black " +
                $"({nonBlackRatio:P1} non-black, need ≥5%): {filePath}");
    }

    public static void CaptureAdaptiveHomeScreenshots(string outputDir)
    {
        Directory.CreateDirectory(outputDir);

        var vm = new MainViewModel();
        var win = new MainWindow
        {
            SuppressAutoInitialize = true,
            DataContext = vm,
            Width = 1024,
            Height = 768,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 50,
            Top = 50,
            ShowInTaskbar = false
        };

        win.Show();
        DoEvents();

        if (vm.Nodes.Count == 0)
        {
            var node1 = new ProxyNode { Id = "node-de-2799", Remark = "Relay-2799", Protocol = ProxyProtocol.Vless, Address = "de1.gxbriel.net", Port = 443, Security = SecurityType.Reality, IsFavorite = true };
            var health1 = new NodeHealth { NodeId = "node-de-2799", Status = NodeHealthStatus.Healthy, MedianRttMs = 38, LastRttMs = 38, P95RttMs = 42, Score = 98, Confidence = 95, SampleCount = 10, LastTestedAt = DateTime.UtcNow };
            var item1 = new ProxyNodeItemViewModel(node1, health1) { Speed = "45.2 Mbps" };
            vm.Nodes.Add(item1);

            var node2 = new ProxyNode { Id = "node-nl-4758", Remark = "Netherlands-4758", Protocol = ProxyProtocol.Vless, Address = "nl1.gxbriel.net", Port = 443, Security = SecurityType.Reality };
            var health2 = new NodeHealth { NodeId = "node-nl-4758", Status = NodeHealthStatus.Healthy, MedianRttMs = 45, LastRttMs = 45, P95RttMs = 50, Score = 95, Confidence = 90, SampleCount = 8, LastTestedAt = DateTime.UtcNow };
            var item2 = new ProxyNodeItemViewModel(node2, health2) { Speed = "38.0 Mbps" };
            vm.Nodes.Add(item2);

            vm.TotalNodesCount = vm.Nodes.Count;
            vm.HealthyNodesCount = vm.Nodes.Count;
            vm.ApplyNodeFilters();
        }

        var resolutions = new (int Width, int Height, string Name)[]
        {
            (706, 566, "compact"),
            (1366, 768, "regular"),
            (1920, 1080, "wide")
        };

        var states = new (string Name, Action<MainViewModel> Apply)[]
        {
            ("1_standard_off", v =>
            {
                v.CurrentScreen = "Home";
                v.IsConnected = false;
                v.IsConnecting = false;
                v.IsPrivateRouteMode = false;
                v.IsPrivateRouteBlocked = false;
                v.ConnectionStateText = "Отключено";
                v.ActiveNodeSummary = "✦ Рекомендуемый сервер";
            }),
            ("2_standard_connecting", v =>
            {
                v.CurrentScreen = "Home";
                v.IsConnected = false;
                v.IsConnecting = true;
                v.IsPrivateRouteMode = false;
                v.IsPrivateRouteBlocked = false;
                v.ConnectionStateText = "Подключение...";
                v.ActiveNodeSummary = "Relay-2799";
            }),
            ("3_standard_connected", v =>
            {
                v.CurrentScreen = "Home";
                v.IsConnected = true;
                v.IsConnecting = false;
                v.IsPrivateRouteMode = false;
                v.IsPrivateRouteBlocked = false;
                v.ConnectionStateText = "Подключено";
                v.ActiveNodeSummary = "Relay-2799";
                v.ActiveProtocolText = "VLESS Reality";
                v.ActiveLatencyText = "38 ms";
                v.ActiveLocationText = "Germany";
                v.ConnectionDurationText = "00:12:31";
                v.TrafficDownText = "3.2 МБ/с";
                v.TrafficUpText = "440 КБ/с";
                v.TrafficPeakSpeedText = "3.6 МБ/с";
                v.SessionDownloadedText = "1.4 ГБ";
            }),
            ("4_private_route_ready", v =>
            {
                v.CurrentScreen = "Home";
                v.IsConnected = false;
                v.IsConnecting = false;
                v.IsPrivateRouteMode = true;
                v.IsPrivateRouteBlocked = false;
                v.ConnectionStateText = "Private Route (Готов)";
                v.PrivateRouteEntrySummary = "Relay-2799 (Germany)";
                v.PrivateRouteTorExitCountry = "Switzerland";
                v.PrivateRouteTorExitIp = "185.220.101.5";
            }),
            ("5_private_route_connecting", v =>
            {
                v.CurrentScreen = "Home";
                v.IsConnected = false;
                v.IsConnecting = true;
                v.IsPrivateRouteMode = true;
                v.IsPrivateRouteBlocked = false;
                v.ConnectionStateText = "Private Route (Запуск...)";
                v.PrivateRouteEntrySummary = "Relay-2799 (Germany)";
                v.PrivateRouteTorExitCountry = "Определение...";
                v.PrivateRouteTorExitIp = "—";
            }),
            ("6_private_route_connected", v =>
            {
                v.CurrentScreen = "Home";
                v.IsConnected = true;
                v.IsConnecting = false;
                v.IsPrivateRouteMode = true;
                v.IsPrivateRouteBlocked = false;
                v.ConnectionStateText = "Защищено (Tor)";
                v.PrivateRouteEntrySummary = "Relay-2799 (Germany)";
                v.PrivateRouteTorExitCountry = "Switzerland";
                v.PrivateRouteTorExitIp = "185.220.101.5";
                v.ConnectionDurationText = "00:08:45";
                v.TrafficDownText = "1.1 МБ/с";
                v.TrafficUpText = "180 КБ/с";
                v.TrafficPeakSpeedText = "1.4 МБ/с";
                v.SessionDownloadedText = "380 МБ";
            }),
            ("7_error_blocked", v =>
            {
                v.CurrentScreen = "Home";
                v.IsConnected = false;
                v.IsConnecting = false;
                v.IsPrivateRouteMode = true;
                v.IsPrivateRouteBlocked = true;
                v.PrivateRouteBlockWarning = "Privacy Lock: прямой выход заблокирован во избежание утечки трафика мимо Tor";
                v.ConnectionStateText = "Заблокировано";
                v.PrivateRouteEntrySummary = "Relay-2799 (Germany)";
            })
        };

        foreach (var res in resolutions)
        {
            win.Width = res.Width;
            win.Height = res.Height;
            DoEvents();

            foreach (var state in states)
            {
                state.Apply(vm);
                DoEvents();
                var fileName = $"home_{res.Name}_{state.Name}.png";
                SaveWindowVisual(win, Path.Combine(outputDir, fileName));
            }
        }

        // Multi-resolution acceptance suite across all 10 target dimensions (Requirement 53)
        var multiRes = new (int Width, int Height, string Label)[]
        {
            (706, 566, "706x566"),
            (800, 600, "800x600"),
            (900, 700, "900x700"),
            (1024, 768, "1024x768"),
            (1280, 720, "1280x720"),
            (1366, 768, "1366x768"),
            (1440, 900, "1440x900"),
            (1600, 900, "1600x900"),
            (1920, 1080, "1920x1080"),
            (2560, 1440, "2560x1440")
        };

        states[2].Apply(vm); // standard_connected
        foreach (var mr in multiRes)
        {
            win.Width = mr.Width;
            win.Height = mr.Height;
            DoEvents();
            var fileName = $"res_{mr.Label}_connected.png";
            SaveWindowVisual(win, Path.Combine(outputDir, fileName));
        }

        win.Close();
    }
}
