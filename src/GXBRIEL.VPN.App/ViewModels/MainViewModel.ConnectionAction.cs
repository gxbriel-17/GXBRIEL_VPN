using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace GXBRIEL.VPN.App.ViewModels;

public sealed partial class MainViewModel
{
    private CancellationTokenSource? _connectionAttemptCts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HomePowerCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelConnectionCommand))]
    private bool _isConnectionStartPending;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelConnectionCommand))]
    private bool _isConnectionCancellationRequested;

    [ObservableProperty]
    private bool _isConnectionStopping;

    public ICommand HomePowerCommand => IsConnectionStartPending ? CancelConnectionCommand : ToggleConnectionCommand;
    public bool IsHomeConnectionInProgress => IsConnectionStartPending || IsConnecting || IsConnectionStopping;
    public bool IsHomeConnectionVerified => IsDashboardInternetVerified && !IsConnectionStartPending && !IsConnectionStopping;
    public string ConnectionActionProgressText => IsConnectionCancellationRequested ? "Отменяем…"
        : IsConnectionStopping ? "Отключаемся…"
        : IsConnectionStartPending ? "Подключаемся…" : ConnectionProgressText;

    private bool CanToggleConnection() => !IsBusy &&
        (!IsAnyTestingRunning || IsConnected || IsConnecting || IsKillSwitchActive || (IsPrivateRouteMode && IsPrivateRouteBlocked));

    private bool CanCancelConnection() => IsConnectionStartPending && !IsConnectionCancellationRequested;

    [RelayCommand(CanExecute = nameof(CanCancelConnection))]
    private void CancelConnection()
    {
        if (!CanCancelConnection()) return;
        IsConnectionCancellationRequested = true;
        StatusMessage = "Отменяем подключение…";
        _connectionAttemptCts?.Cancel();
    }

    internal async Task StopConnectionForModeAsync(bool privateRoute)
    {
        if (privateRoute)
            await _privateRouteOrchestrator.StopAsync();
        else
        {
            await _connectionCoordinator.DisconnectAsync();
            IsKillSwitchActive = false;
        }
    }
}
