using System.Windows.Threading;

namespace GXBRIEL.VPN.App.ViewModels;

public partial class MainViewModel
{
    private HashSet<string>? _pendingSubscriptionChecks;
    private bool _drainingSubscriptionChecks;

    private void QueueSubscriptionCheck(string subscriptionId)
    {
        (_pendingSubscriptionChecks ??= new()).Add(subscriptionId);
        ScheduleSubscriptionChecks();
    }

    private void ScheduleSubscriptionChecks()
    {
        if (_pendingSubscriptionChecks is not { Count: > 0 } || _drainingSubscriptionChecks) return;
        if (IsBusy || IsConnecting || IsAnyTestingRunning || IsConnectionStartPending || IsConnectionStopping) return;
        _drainingSubscriptionChecks = true;
        var dispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _ = dispatcher.InvokeAsync(async () =>
        {
            var failed = false;
            try
            {
                if (IsBusy || IsConnecting || IsAnyTestingRunning || IsConnectionStartPending || IsConnectionStopping) return;
                if (!TestNewNodesAfterUpdate) _pendingSubscriptionChecks.Clear();
                await ReloadSubscriptionsAsync();
                await ReloadNodesAsync();
                if (IsBusy || IsConnecting || IsAnyTestingRunning || IsConnectionStartPending || IsConnectionStopping) return;
                var subscriptions = _pendingSubscriptionChecks.ToHashSet();
                _pendingSubscriptionChecks.ExceptWith(subscriptions);
                if (!TestNewNodesAfterUpdate) return;
                var nodes = Nodes.Where(n => subscriptions.Contains(n.DomainNode.SubscriptionId ?? "")).ToList();
                if (nodes.Count > 0) await RunTcpPingCoreAsync(nodes);
            }
            catch
            {
                failed = true;
                StatusMessage = "Не удалось выполнить проверку после обновления подписок. Повторите проверку вручную.";
            }
            finally
            {
                _drainingSubscriptionChecks = false;
                if (!failed) ScheduleSubscriptionChecks();
            }
        }, DispatcherPriority.ApplicationIdle);
    }
}
