using System.Windows;
using System.Windows.Threading;

namespace GXBRIEL.VPN.Tests.Wpf;

internal static class WpfHost
{
    private static readonly TaskCompletionSource<Dispatcher> Ready = new();

    static WpfHost()
    {
        var thread = new Thread(() =>
        {
            try
            {
                // App's startup is queued by WPF even without calling Run(). A plain Application
                // avoids the production single-instance check and proxy/firewall recovery in tests.
                var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                foreach (var dictionary in new[] { "Colors", "Typography", "Controls", "Home" })
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri($"pack://application:,,,/GXBRIEL_VPN;component/Styles/{dictionary}.xaml")
                    });
                Ready.SetResult(Dispatcher.CurrentDispatcher);
                Dispatcher.Run();
            }
            catch (Exception error) { Ready.TrySetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    internal static void Run(Action action) => Ready.Task.GetAwaiter().GetResult().Invoke(action);
    internal static Task RunAsync(Func<Task> action) => Ready.Task.GetAwaiter().GetResult().InvokeAsync(action).Task.Unwrap();
}
