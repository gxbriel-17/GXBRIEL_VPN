using System.Reflection;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Diagnostics;
using Point = System.Windows.Point;
using GXBRIEL.VPN.App.ViewModels;
using GXBRIEL.VPN.Application.Contracts;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class TrafficRefreshTests
{
    [Fact]
    public Task AnimatedTrafficRendersInDashboard() => WpfHost.RunAsync(async () =>
    {
        var model = Create();
        model.IsConnected = true;
        model.TrafficDownText = "2,4 МБ/с";
        model.TrafficUpText = "128,0 КБ/с";
        model.SessionDownloadedText = "48,0 МБ";
        model.SessionUploadedText = "2,0 МБ";
        model.SessionTotalBytesText = "50,0 МБ";
        var start = DateTime.UtcNow.AddSeconds(-60);
        PresentationFixture.Set(model, "_downlinkHistory", new Queue<double>(Enumerable.Range(0, 121).Select(i => 1048576d * (1 + Math.Sin(i * .13)))));
        PresentationFixture.Set(model, "_uplinkHistory", new Queue<double>(Enumerable.Range(0, 121).Select(i => 131072d * (1 + Math.Cos(i * .09)))));
        PresentationFixture.Set(model, "_trafficSampleTimes", new Queue<DateTime>(Enumerable.Range(0, 121).Select(i => start.AddMilliseconds(500 * i))));
        var window = new GXBRIEL.VPN.App.MainWindow(model)
        { SuppressAutoInitialize = true, ShowActivated = false, ShowInTaskbar = false, Width = 1426, Height = 800 };
        var output = System.IO.Path.GetFullPath("../../../../artifacts/traffic-review");
        System.IO.Directory.CreateDirectory(output);
        try
        {
            window.Show();
            Invoke(model, "RenderTrafficGraph");
            window.UpdateLayout();
            Save(window, System.IO.Path.Combine(output, "traffic-before.png"));
            Invoke(model, "UpdateTrafficGraph", 2.4 * 1048576, 131072d);
            await Task.Delay(200);
            window.UpdateLayout();
            Save(window, System.IO.Path.Combine(output, "traffic-transition.png"));
            await Task.Delay(400);
            window.UpdateLayout();
            Save(window, System.IO.Path.Combine(output, "traffic-after.png"));
            Assert.All(model.TrafficDownLinePoints, p => Assert.InRange(p.Y, 0, 118));
            var timings = new List<double>();
            for (var run = 0; run < 10; run++)
            {
                Invoke(model, "PresentTrafficGraph", model.TrafficDownLinePoints, model.TrafficUpLinePoints, model.TrafficDownGraphPoints);
                PresentationFixture.Set(model, "_trafficAnimationStarted", Stopwatch.GetTimestamp() - Stopwatch.Frequency / 4);
                var watch = Stopwatch.StartNew();
                for (var frame = 0; frame < 100; frame++) Invoke(model, "AdvanceTrafficGraphAnimation");
                timings.Add(watch.Elapsed.TotalMilliseconds / 100);
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(output, "frame-cost-ms.json"), System.Text.Json.JsonSerializer.Serialize(timings));
        }
        finally { Invoke(model, "ResetTrafficGraph"); window.DataContext = null; window.Close(); }
    });

    private static void Save(System.Windows.Window window, string path)
    {
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = System.IO.File.Create(path);
        encoder.Save(file);
    }

    [Fact]
    public Task ChartMovesBetweenMeasurementsAndStopsWhenHidden() => WpfHost.RunAsync(async () =>
    {
        var model = Create();
        var initial = new PointCollection { new Point(0, 118), new Point(900, 118) };
        var next = new PointCollection { new Point(0, 118), new Point(450, 10), new Point(900, 59) };
        var area = new PointCollection { new Point(0, 118), new Point(900, 118) };
        model.TrafficDownLinePoints = initial;
        model.TrafficUpLinePoints = initial;
        Invoke(model, "PresentTrafficGraph", next, initial, area);
        try
        {
            if (System.Windows.SystemParameters.ClientAreaAnimation)
            {
                await Task.Delay(150);
                var middle = model.TrafficDownLinePoints[1].Y;
                Assert.InRange(middle, 10.01, 117.99);
                Assert.True(model.TrafficDownLinePoints.IsFrozen);
                await Task.Delay(600);
            }
            Assert.Equal(next, model.TrafficDownLinePoints);
            Invoke(model, "PresentTrafficGraph", initial, initial, area);
            model.IsWindowSuspended = true;
            Invoke(model, "AdvanceTrafficGraphAnimation");
            Assert.False(((DispatcherTimer?)Field(model, "_trafficAnimationTimer"))?.IsEnabled ?? false);
        }
        finally { Invoke(model, "ResetTrafficGraph"); }
    });

    [Fact]
    public Task SuccessfulPollUpdatesAllCountersFromSameSnapshot() => WpfHost.RunAsync(async () =>
    {
        var model = Create();
        var timer = new DispatcherTimer();
        PresentationFixture.Set(model, "_durationTimer", timer);
        PresentationFixture.Set(model, "_connectedAt", DateTime.UtcNow);
        Func<Task<TrafficSnapshot>> factory = () => Task.FromResult(new TrafficSnapshot(4096, 2048, 8192, 1024, true));
        var method = typeof(MainViewModel).GetMethod("PollTrafficAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        await (Task)method.Invoke(model, [timer, factory])!;
        Assert.Contains("8", model.TrafficDownText);
        Assert.Contains("4", model.SessionDownloadedText);
        Assert.Contains("2", model.SessionUploadedText);
        Assert.Contains("6", model.SessionTotalBytesText);
        Assert.Contains("8", model.TrafficPeakSpeedText);
        Assert.Equal(8192, Assert.Single((Queue<double>)Field(model, "_downlinkHistory")!));
        Invoke(model, "ResetTrafficGraph");
    });

    [Fact]
    public void MetricsRefreshAtLeastTwicePerSecond() => WpfHost.Run(() =>
    {
        var interval = (TimeSpan)typeof(MainViewModel).GetField("TrafficPollInterval", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        Assert.InRange(interval.TotalMilliseconds, 250, 500);
    });

    [Fact]
    public void SteadyTrafficStillAddsSamplesAndPreservesMinuteOfHistory() => WpfHost.Run(() =>
    {
        var model = Create();
        for (var i = 0; i < 121; i++)
        {
            Invoke(model, "UpdateTrafficGraph", 512d, 128d);
        }
        var history = (Queue<double>)Field(model, "_downlinkHistory")!;
        Assert.Equal(121, history.Count);
        Assert.All(history, sample => Assert.Equal(512d, sample));
        Invoke(model, "ResetTrafficGraph");
    });

    [Fact]
    public Task SlowPollDoesNotOverlapOrPublishAfterDisconnect() => WpfHost.RunAsync(async () =>
    {
        var model = Create();
        var timer = new DispatcherTimer();
        PresentationFixture.Set(model, "_durationTimer", timer);
        var pending = new TaskCompletionSource<TrafficSnapshot>();
        var calls = 0;
        Func<Task<TrafficSnapshot>> factory = () => { calls++; return pending.Task; };
        var method = typeof(MainViewModel).GetMethod("PollTrafficAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(method);
        var first = (Task)method.Invoke(model, [timer, factory])!;
        await (Task)method.Invoke(model, [timer, factory])!;
        Assert.Equal(1, calls);
        PresentationFixture.Set(model, "_durationTimer", null);
        pending.SetResult(new TrafficSnapshot(4096, 2048, 8192, 1024, true));
        await first;
        Assert.NotEqual("8,0 КБ/с", model.TrafficDownText);
        Assert.Equal("0.0 КБ/с", model.TrafficDownText);
        Assert.Empty((Queue<double>)Field(model, "_downlinkHistory")!);
    });

    private static MainViewModel Create()
    {
        var model = PresentationFixture.CreateModel();
        PresentationFixture.Set(model, "_downlinkHistory", new Queue<double>());
        PresentationFixture.Set(model, "_uplinkHistory", new Queue<double>());
        PresentationFixture.Set(model, "_trafficSampleTimes", new Queue<DateTime>());
        model.CurrentScreen = "Home";
        model.IsTrafficGraphVisible = true;
        return model;
    }
    private static object? Field(MainViewModel model, string name) => typeof(MainViewModel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(model);
    private static void Invoke(MainViewModel model, string name, params object[] args) => typeof(MainViewModel).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, args);
}
