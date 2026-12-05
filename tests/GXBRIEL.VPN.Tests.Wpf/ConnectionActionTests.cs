using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GXBRIEL.VPN.App;
using GXBRIEL.VPN.App.ViewModels;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.PrivateRoute;
using GXBRIEL.VPN.Domain.Enums;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class ConnectionActionTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task CancelWaitsForStartupAndCleanupBeforeAllowingRetry(bool privateRoute, bool lateSuccess) => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        PresentationFixture.Set(model, "_isLoadingPreferences", false);
        PresentationFixture.Set(model, "_isPrivateRouteMode", false);
        model.IsPrivateRouteMode = privateRoute;
        var started = new TaskCompletionSource();
        var releaseStart = new TaskCompletionSource();
        var cleanupStarted = new TaskCompletionSource();
        var releaseCleanup = new TaskCompletionSource();
        CancellationToken receivedToken = default;
        var starts = 0;
        var stops = 0;
        async Task<bool> Start(CancellationToken token)
        {
            starts++;
            receivedToken = token;
            started.TrySetResult();
            if (starts == 1)
            {
                if (lateSuccess) await releaseStart.Task;
                else await Task.Delay(Timeout.Infinite, token);
            }
            return true;
        }
        async Task Stop()
        {
            stops++;
            cleanupStarted.TrySetResult();
            await releaseCleanup.Task;
        }
        object? Handle(MethodInfo method, object?[]? args) => method.Name switch
        {
            "ConnectAutoAsync" => Start((CancellationToken)args![1]!),
            "StartAsync" => Start((CancellationToken)args![1]!),
            "DisconnectAsync" or "StopAsync" => Stop(),
            "SetCountryFilter" => null,
            "get_CurrentStatus" => new ActiveConnectionStatus(),
            _ => throw new InvalidOperationException(method.Name)
        };
        PresentationFixture.Set(model, "_connectionCoordinator", Stub<IConnectionCoordinator>(Handle));
        PresentationFixture.Set(model, "_privateRouteOrchestrator", Stub<IPrivateRouteOrchestrator>(Handle));

        var running = model.ToggleConnectionCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(model.IsBusy);
        Assert.Same(model.CancelConnectionCommand, model.HomePowerCommand);
        Assert.True(model.HomePowerCommand.CanExecute(null));
        Assert.Equal("Нажмите, чтобы отменить", model.HomeCaptionText);
        model.HomePowerCommand.Execute(null);
        Assert.True(receivedToken.IsCancellationRequested);
        Assert.False(model.HomePowerCommand.CanExecute(null));
        Assert.Equal("Отменяем…", model.HomeHeadlineText);
        Assert.Equal("Отменяем…", model.ConnectionActionProgressText);
        releaseStart.TrySetResult();
        await cleanupStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(model.IsBusy);
        Assert.False(model.ToggleConnectionCommand.CanExecute(null));
        releaseCleanup.SetResult();
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, stops);
        Assert.False(model.IsBusy);
        Assert.False(model.IsConnectionStartPending);
        Assert.False(model.IsConnectionCancellationRequested);
        Assert.Equal("Подключение отменено.", model.StatusMessage);
        Assert.Same(model.ToggleConnectionCommand, model.HomePowerCommand);
        await model.ToggleConnectionCommand.ExecuteAsync(null);
        Assert.Equal(2, starts);
        Assert.False(receivedToken.IsCancellationRequested);
    });

    [Fact]
    public Task StartupErrorReleasesButtonForRetry() => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        PresentationFixture.Set(model, "_connectionCoordinator", Stub<IConnectionCoordinator>((method, _) => method.Name switch
        {
            "SetCountryFilter" => null,
            "ConnectAutoAsync" => Task.FromException<bool>(new InvalidOperationException("test failure")),
            _ => throw new InvalidOperationException(method.Name)
        }));
        await model.ToggleConnectionCommand.ExecuteAsync(null);
        Assert.Contains("test failure", model.StatusMessage);
        Assert.False(model.IsBusy);
        Assert.False(model.IsConnectionStartPending);
        Assert.True(model.HomePowerCommand.CanExecute(null));
    });

    [Fact]
    public Task DisconnectCannotBeRepeatedOrCancelledWhileCleanupRuns() => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        model.IsConnected = true;
        var cleanup = new TaskCompletionSource();
        var stops = 0;
        PresentationFixture.Set(model, "_connectionCoordinator", Stub<IConnectionCoordinator>((method, _) =>
        {
            Assert.Equal("DisconnectAsync", method.Name);
            stops++;
            return cleanup.Task;
        }));
        var running = model.ToggleConnectionCommand.ExecuteAsync(null);
        Assert.True(model.IsConnectionStopping);
        Assert.Equal("Отключаемся…", model.HomeHeadlineText);
        Assert.Equal("Отключаемся…", model.ConnectionActionProgressText);
        Assert.False(model.HomePowerCommand.CanExecute(null));
        Assert.False(model.CancelConnectionCommand.CanExecute(null));
        cleanup.SetResult();
        await running;
        Assert.Equal(1, stops);
        Assert.False(model.IsConnectionStopping);
        Assert.False(model.IsBusy);
    });

    [Fact]
    public Task ProtectionModeSwitchBlocksConflictingActionsAndExplainsReconnect() => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        PresentationFixture.Set(model, "_isLoadingPreferences", false);
        PresentationFixture.Set(model, "_isPrivateRouteMode", false);
        PresentationFixture.Set(model, "_trafficSampleTimes", new Queue<DateTime>());
        PresentationFixture.Set(model, "_downlinkHistory", new Queue<double>());
        PresentationFixture.Set(model, "_uplinkHistory", new Queue<double>());
        var releaseDisconnect = new TaskCompletionSource();
        PresentationFixture.Set(model, "_connectionCoordinator", Stub<IConnectionCoordinator>((method, _) => method.Name switch
        {
            "DisconnectAsync" => releaseDisconnect.Task,
            "get_CurrentStatus" => new ActiveConnectionStatus(),
            _ => throw new InvalidOperationException(method.Name)
        }));
        model.IsConnected = true;

        Assert.True(model.SetProtectionModeCommand.CanExecute("PrivateRoute"));
        var switching = model.SetProtectionModeCommand.ExecuteAsync("PrivateRoute");
        Assert.True(model.IsBusy);
        Assert.False(model.SetProtectionModeCommand.CanExecute("Standard"));
        Assert.Contains("останавливаем текущий VPN", model.StatusMessage, StringComparison.OrdinalIgnoreCase);

        releaseDisconnect.SetResult();
        await switching.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(model.IsPrivateRouteMode, model.StatusMessage);
        Assert.False(model.IsBusy);
        Assert.Contains("нажмите кнопку подключения", model.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.True(model.SetProtectionModeCommand.CanExecute("Standard"),
            $"Busy={model.IsBusy}, connecting={model.IsConnecting}, tests={model.IsAnyTestingRunning}, maintenance={model.IsCoreMaintenanceRunning}, pending={model.IsConnectionStartPending}, stopping={model.IsConnectionStopping}");
    });

    [Fact]
    public Task FailedCountrySwitchRestoresPreviousCountryAndLastKnownGoodNode() => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        var filters = new List<string?>();
        var nodeAttempts = new List<string>();
        var autoAttempts = 0;
        PresentationFixture.Set(model, "_connectionCoordinator", Stub<IConnectionCoordinator>((method, args) => method.Name switch
        {
            "DisconnectAsync" => Task.CompletedTask,
            "SetCountryFilter" => RecordFilter(args, filters),
            "ConnectAutoAsync" => Task.FromResult(++autoAttempts > 1),
            "ConnectNodeAsync" => RecordNodeAttempt(args, nodeAttempts),
            "get_CurrentStatus" => new ActiveConnectionStatus { StatusDetails = "Нет узлов в стране" },
            _ => throw new InvalidOperationException(method.Name)
        }));

        var reconnect = typeof(MainViewModel).GetMethod("ReconnectForCountryAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var task = (Task)reconnect.Invoke(model, ["NL", "JP", "node-previous"] )!;
        await task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("NL", model.SelectedCountryCode);
        Assert.Contains("NL", filters);
        Assert.Equal(["node-previous"], nodeAttempts);
        Assert.Contains("прежнее подключение", model.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(model.IsBusy);
    });

    [Fact]
    public Task PrivateRouteStartupUsesSelectedCountryForEntryNodeSelection() => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        model.IsPrivateRouteMode = true;
        model.SelectedCountryCode = "NL";
        string? appliedCountry = null;
        PresentationFixture.Set(model, "_privateRouteOrchestrator", Stub<IPrivateRouteOrchestrator>((method, args) => method.Name switch
        {
            "SetCountryFilter" => RecordCountry(args, value => appliedCountry = value),
            "StartAsync" => Task.CompletedTask,
            _ => throw new InvalidOperationException(method.Name)
        }));

        await model.ToggleConnectionCommand.ExecuteAsync(null);

        Assert.Equal("NL", appliedCountry);
        Assert.False(model.IsBusy);
        Assert.Contains("Private Route", model.StatusMessage, StringComparison.OrdinalIgnoreCase);
    });

    private static object? RecordCountry(object?[]? args, Action<string?> capture)
    {
        capture(args?[0] as string);
        return null;
    }

    private static object? RecordFilter(object?[]? args, List<string?> filters)
    {
        filters.Add(args?[0] as string);
        return null;
    }

    private static Task<bool> RecordNodeAttempt(object?[]? args, List<string> attempts)
    {
        attempts.Add((string)args![0]!);
        return Task.FromResult(true);
    }

    [Fact]
    public void UnrelatedBusyOperationDisablesConnectButton() => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        Assert.True(model.HomePowerCommand.CanExecute(null));
        model.IsBusy = true;
        Assert.False(model.HomePowerCommand.CanExecute(null));
        model.IsBusy = false;
        Assert.True(model.HomePowerCommand.CanExecute(null));
    });

    [Theory]
    [InlineData(706, 566)]
    [InlineData(1426, 718)]
    [InlineData(1920, 1080)]
    public Task StateTransitionsResetAnimationsAndKeepPeakAuraInsideWell(int width, int height) => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        model.CurrentScreen = "Home";
        var window = new MainWindow(model) { SuppressAutoInitialize = true, ShowActivated = false, ShowInTaskbar = false, Width = width, Height = height };
        try
        {
            window.Show();
            window.UpdateLayout();
            var spinner = (Border)window.FindName("ConnectingRadarRing");
            var aura = (Border)window.FindName("ConnectedAuraRing");
            var well = (FrameworkElement)window.FindName("HeroPowerWell");
            var button = (Button)window.FindName("PowerButton");
            for (var cycle = 0; cycle < 2; cycle++)
            {
                model.IsConnectionStartPending = true;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Same(model.CancelConnectionCommand, button.Command);
                Assert.Equal(Visibility.Visible, spinner.Visibility);
                Assert.Equal(Visibility.Collapsed, aura.Visibility);
                if (cycle == 0) SaveReview(window, "connecting", width, height);
                model.IsConnectionCancellationRequested = true;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal("Отменяем…", model.HomeHeadlineText);
                if (cycle == 0) SaveReview(window, "cancelling", width, height);
                model.IsConnectionCancellationRequested = false;
                model.IsConnectionStartPending = false;
                model.IsConnected = true;
                PresentationFixture.Set(model, "_dashboardConnectionState", ConnectionState.Connected);
                // Refresh after the fixture sets the coordinator's verified state.
                model.IsConnecting = true;
                model.IsConnecting = false;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, spinner.Visibility);
                Assert.Equal(0, ((RotateTransform)spinner.RenderTransform).Angle);
                Assert.Equal(Visibility.Visible, aura.Visibility);
                if (cycle == 0) SaveReview(window, "connected", width, height);
                var center = aura.TranslatePoint(new Point(aura.ActualWidth / 2, aura.ActualHeight / 2), well);
                Assert.InRange(Math.Abs(center.X - well.ActualWidth / 2), 0, 1);
                Assert.InRange(Math.Abs(center.Y - well.ActualHeight / 2), 0, 1);
                var peakRadius = (aura.ActualWidth + 24) * 1.12 / 2;
                Assert.True(center.X >= peakRadius - 1 && center.Y >= peakRadius - 1);
                Assert.True(center.X + peakRadius <= well.ActualWidth + 1 && center.Y + peakRadius <= well.ActualHeight + 1);
                model.IsConnectionStopping = true;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal("Отключаемся…", model.HomeHeadlineText);
                Assert.Equal(Visibility.Collapsed, aura.Visibility);
                Assert.Equal(1, ((ScaleTransform)aura.RenderTransform).ScaleX);
                if (cycle == 0) SaveReview(window, "disconnecting", width, height);
                model.IsConnected = false;
                model.IsConnectionStopping = false;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
        }
        finally { window.DataContext = null; window.Close(); }
    });

    private static void SaveReview(Window window, string state, int width, int height,
        [System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        window.UpdateLayout();
        var output = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(source)!, "../../artifacts/connection-cycle-review"));
        System.IO.Directory.CreateDirectory(output);
        foreach (var scale in new[] { 1.0, 1.25, 1.5 })
        {
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * scale), (int)Math.Ceiling(window.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(window);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = System.IO.File.Create(System.IO.Path.Combine(output, $"{state}-{width}x{height}-{scale * 100:0}.png"));
            encoder.Save(file);
        }
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var stub = DispatchProxy.Create<T, ConnectionProxy>();
        ((ConnectionProxy)(object)stub).Handler = handler;
        return stub;
    }

    public class ConnectionProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args);
    }
}
