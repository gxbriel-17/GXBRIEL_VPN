using System;
using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Application.Contracts;

namespace GXBRIEL.VPN.App.ViewModels;

public enum NotificationSeverity
{
    Info,
    Success,
    Warning,
    Error
}

public sealed partial class MainViewModel
{
    public sealed record NotificationEntry(string Title, string Message, string Icon, string Color, string Time);
    public ObservableCollection<NotificationEntry> Notifications { get; } = new();
    private string? _lastNotificationKey;
    private DateTime _lastNotificationAt;

    [ObservableProperty]
    private string _settingsSaveStatusText = "Изменения сохраняются автоматически";

    // Keep transient progress in the status bar; only outcomes belong in history.
    public string ActivityStatusText => IsCoreMaintenanceRunning ? CoreMaintenanceStatusText
        : IsAnyTestingRunning && !string.IsNullOrWhiteSpace(TestProgressText) ? TestProgressText
        : IsUpdatingApp ? AppUpdateProgressText : StatusMessage;

    partial void OnCoreMaintenanceStatusTextChanged(string value) => OnPropertyChanged(nameof(ActivityStatusText));
    partial void OnTestProgressTextChanged(string value) => OnPropertyChanged(nameof(ActivityStatusText));
    partial void OnAppUpdateProgressTextChanged(string value) => OnPropertyChanged(nameof(ActivityStatusText));

    partial void OnIsBusyChanged(bool value) => RefreshActivityFeedback();
    partial void OnIsTestingChanged(bool value) => RefreshActivityFeedback();
    partial void OnIsSpeedTestingChanged(bool value) => RefreshActivityFeedback();
    partial void OnIsUpdatingAppChanged(bool value) => RefreshActivityFeedback();
    partial void OnIsCoreMaintenanceRunningChanged(bool value) => RefreshActivityFeedback();
    partial void OnIsDiagnosticsRunningChanged(bool value) => RefreshActivityFeedback();

    private void RefreshActivityFeedback()
    {
        OnPropertyChanged(nameof(ActivityStatusText));
        OnPropertyChanged(nameof(IsAnyActivityRunning));
        SetProtectionModeCommand.NotifyCanExecuteChanged();
        RunHousekeepingPreviewCommand.NotifyCanExecuteChanged();
        ExecuteHousekeepingCommand.NotifyCanExecuteChanged();
        UpdateGeoFilesCommand.NotifyCanExecuteChanged();
        BackupDatabaseCommand.NotifyCanExecuteChanged();
        ExportDiagnosticsCommand.NotifyCanExecuteChanged();
        EmergencyNetworkResetCommand.NotifyCanExecuteChanged();
        CheckCoreUpdatesCommand.NotifyCanExecuteChanged();
        InstallMinimalCoresCommand.NotifyCanExecuteChanged();
        InstallAllSupportedCoresCommand.NotifyCanExecuteChanged();
        UpdateInstalledCoresCommand.NotifyCanExecuteChanged();
        InstallOrUpdateCoreCommand.NotifyCanExecuteChanged();
        DownloadCorePackageCommand.NotifyCanExecuteChanged();
        RepairCoreCommand.NotifyCanExecuteChanged();
        RollbackCoreCommand.NotifyCanExecuteChanged();
        TogglePinCoreCommand.NotifyCanExecuteChanged();
    }

    private bool CanRunSettingsMaintenance => !IsAnyActivityRunning;

    private bool CanRunEmergencyReset => !IsBusy;

    private bool CanPinCore(CorePackageItemViewModel? core) => CanRunSettingsMaintenance
        && core is { HasAdapter: true, IsInstalled: true, IsPinned: false };

    [RelayCommand]
    private void OpenConnectionSettings()
    {
        DismissToast();
        SelectedSettingsSection = "Connection";
        CurrentScreen = "Settings";
    }

    [RelayCommand]
    private void OpenSettingsFromToast()
    {
        DismissToast();
        CurrentScreen = "Settings";
    }

    private void ReportSettingsSaveFailure()
    {
        SettingsSaveStatusText = "Не удалось сохранить изменения. Проверьте доступ к папке данных.";
        ShowToast("Настройки не сохранены", "Проверьте доступ к папке данных и свободное место на диске. Изменения могут потеряться после перезапуска.", NotificationSeverity.Error);
    }

    [RelayCommand]
    private void ClearNotifications() => Notifications.Clear();

    partial void OnStatusMessageChanged(string value)
    {
        OnPropertyChanged(nameof(ActivityStatusText));
        if (string.IsNullOrWhiteSpace(value)) return;
        if (value.StartsWith("Ошибка", StringComparison.OrdinalIgnoreCase) || value.StartsWith("Не удалось", StringComparison.OrdinalIgnoreCase))
            ShowToast("Операция не выполнена", "Проверьте настройки и подключение к сети. Подробности доступны в настройках и диагностике.", NotificationSeverity.Error);
        else if ((value.StartsWith("Подписка", StringComparison.OrdinalIgnoreCase) && (value.Contains("обновлена") || value.Contains("добавлена"))) || value.StartsWith("Синхронизация завершена", StringComparison.OrdinalIgnoreCase))
            ShowToast("Подписки обновлены", "Список серверов актуализирован.", NotificationSeverity.Success);
        else if (value.StartsWith("Применён DNS-профиль", StringComparison.Ordinal) || value.StartsWith("URL для тестирования серверов сброшены", StringComparison.Ordinal))
            ShowToast("Настройки обновлены", "Параметры сохранены. Новые сетевые параметры используются при следующем подключении или проверке.", NotificationSeverity.Success, notifyTray: false);
        else if (value.StartsWith("Резервная копия создана", StringComparison.Ordinal))
            ShowToast("Резервная копия готова", "Снимок базы данных сохранён в каталоге резервных копий.", NotificationSeverity.Success);
        else if (value.StartsWith("Диагностика собрана", StringComparison.Ordinal))
            ShowToast("Диагностика готова", "Архив отчёта сохранён в папке данных. Откройте её в разделе «Диагностика».", NotificationSeverity.Success);
        else if (value.StartsWith("Фоновая очистка базы данных завершена", StringComparison.Ordinal))
            ShowToast("Очистка завершена", "Устаревшие данные и временные файлы обработаны.", NotificationSeverity.Success, notifyTray: false);
        else if (value.StartsWith("Базы геоданных успешно обновлены", StringComparison.Ordinal))
            ShowToast("Geo-базы обновлены", "Загрузка геоданных завершена. Подробности — в строке состояния.", NotificationSeverity.Success);
        else if (value.StartsWith("Проверка сетевых ядер завершена", StringComparison.Ordinal))
            ShowToast("Проверка ядер завершена", "Доступные версии и действия показаны в разделе «Ядра».", NotificationSeverity.Success, notifyTray: false);
        else if (value.StartsWith("Ядро ", StringComparison.Ordinal) && !value.EndsWith("...", StringComparison.Ordinal))
            ShowToast("Обслуживание ядра завершено", "Результат операции показан в строке состояния и разделе «Ядра».", NotificationSeverity.Success, notifyTray: false);
        else if (value.StartsWith("Выбран профиль автоматизации", StringComparison.Ordinal))
            ShowToast("Профиль автоматики применён", "Параметры выбора и переключения серверов обновлены.", NotificationSeverity.Success, notifyTray: false);
        else if (value.StartsWith("Нет установленных поддерживаемых ядер", StringComparison.Ordinal))
            ShowToast("Нечего обновлять", "Сначала установите поддерживаемое ядро: нажмите «Минимум» в разделе «Ядра».", NotificationSeverity.Info, notifyTray: false);
        else if (value.StartsWith("Предпросмотр очистки готов", StringComparison.Ordinal))
            ShowToast("Анализ завершён", "Оценка очистки показана в разделе «Автоматизация». Данные ещё не удалены.", notifyTray: false);
    }
    [ObservableProperty]
    private bool _isToastVisible;

    [ObservableProperty]
    private string _toastTitle = string.Empty;

    [ObservableProperty]
    private string _toastMessage = string.Empty;

    [ObservableProperty]
    private NotificationSeverity _toastSeverity = NotificationSeverity.Info;

    [ObservableProperty]
    private string _toastIcon = "ℹ";

    [ObservableProperty]
    private string _toastBorderBrush = "#6366F1";

    [ObservableProperty]
    private string _toastBackgroundBrush = "#1B172E";

    [ObservableProperty]
    private string _toastIconColor = "#818CF8";

    public event Action<string, string, NotificationSeverity>? NotificationDispatched;

    private DispatcherTimer? _toastDismissTimer;
    private ConnectionState _lastObservedConnectionState = ConnectionState.Disconnected;
    private string? _lastObservedNodeId;
    private bool _lastObservedKillSwitch;
    private PrivateRouteState _lastObservedPrivateRouteState = PrivateRouteState.Disabled;

    public void ShowToast(string title, string message, NotificationSeverity severity = NotificationSeverity.Info, int durationMs = 4500, bool notifyTray = true)
    {
        DispatchToUi(() =>
        {
            var key = title + "\n" + message;
            if (_lastNotificationKey == key && DateTime.UtcNow - _lastNotificationAt < TimeSpan.FromSeconds(8)) return;
            _lastNotificationKey = key;
            _lastNotificationAt = DateTime.UtcNow;
            ToastTitle = title;
            ToastMessage = message;
            ToastSeverity = severity;

            switch (severity)
            {
                case NotificationSeverity.Success:
                    ToastIcon = "✓";
                    ToastBorderBrush = "#10B981";
                    ToastBackgroundBrush = "#14261E";
                    ToastIconColor = "#34D399";
                    break;
                case NotificationSeverity.Warning:
                    ToastIcon = "⚠";
                    ToastBorderBrush = "#F59E0B";
                    ToastBackgroundBrush = "#2B2011";
                    ToastIconColor = "#FBBF24";
                    break;
                case NotificationSeverity.Error:
                    ToastIcon = "✕";
                    ToastBorderBrush = "#EF4444";
                    ToastBackgroundBrush = "#2B1417";
                    ToastIconColor = "#F87171";
                    break;
                case NotificationSeverity.Info:
                default:
                    ToastIcon = "ℹ";
                    ToastBorderBrush = "#6366F1";
                    ToastBackgroundBrush = "#1B172E";
                    ToastIconColor = "#818CF8";
                    break;
            }

            IsToastVisible = true;
            Notifications.Insert(0, new NotificationEntry(title, message, ToastIcon, ToastIconColor, DateTime.Now.ToString("HH:mm")));
            while (Notifications.Count > 30) Notifications.RemoveAt(Notifications.Count - 1);

            _toastDismissTimer?.Stop();
            _toastDismissTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(durationMs)
            };
            _toastDismissTimer.Tick += (s, e) =>
            {
                _toastDismissTimer?.Stop();
                IsToastVisible = false;
            };
            if (severity != NotificationSeverity.Error) _toastDismissTimer.Start();

            if (notifyTray && NotificationsEnabled)
            {
                NotificationDispatched?.Invoke(title, message, severity);
            }
        });
    }

    [RelayCommand]
    public void DismissToast()
    {
        _toastDismissTimer?.Stop();
        IsToastVisible = false;
    }

    [RelayCommand]
    public void TriggerTestNotification()
    {
        ShowToast("Проверка уведомлений", "Тестовое уведомление: система оповещений GXBRIEL VPN работает корректно!", NotificationSeverity.Success);
    }

    public void OnConnectionStateChangedForNotifications(ActiveConnectionStatus status)
    {
        var oldState = _lastObservedConnectionState;
        _lastObservedConnectionState = status.State;
        if (oldState == ConnectionState.Connected && status.State == ConnectionState.Connected &&
            _lastObservedNodeId != null && status.ActiveNode != null && _lastObservedNodeId != status.ActiveNode.Id)
            ShowToast("Сервер изменён", "VPN переключён на другой сервер.", NotificationSeverity.Success);
        _lastObservedNodeId = status.ActiveNode?.Id;

        if (oldState != status.State)
        {
            if (status.State == ConnectionState.Connected)
            {
                var srvName = status.ActiveNode?.DisplayName ?? "Сервер";
                var lat = status.CurrentLatencyMs > 0 ? $" ({status.CurrentLatencyMs} ms)" : "";
                ShowToast("VPN Подключен", $"{srvName}{lat} · Защита активна", NotificationSeverity.Success);
            }
            else if ((oldState == ConnectionState.Connected || oldState == ConnectionState.Degraded) &&
                     (status.State == ConnectionState.Disconnected || status.State == ConnectionState.Stopping))
            {
                var trafficSummary = !string.IsNullOrWhiteSpace(SessionTotalTrafficShortText) ? $" · {SessionTotalTrafficShortText}" : "";
                ShowToast("VPN Отключен", $"Сессия завершена ({ConnectionDurationText}){trafficSummary}", NotificationSeverity.Info);
            }
            else if (status.State == ConnectionState.FailingOver)
            {
                ShowToast("Автопереключение", "Текущий сервер недоступен. Подбор резервного узла...", NotificationSeverity.Warning);
            }
            else if (status.State == ConnectionState.Error)
            {
                ShowToast("Ошибка подключения", "Проверьте сеть и выбранный сервер. Подробности доступны в диагностике.", NotificationSeverity.Error);
            }
            else if (status.State == ConnectionState.Degraded || status.State == ConnectionState.WaitingForNetwork)
            {
                ShowToast("Соединение нестабильно", status.State == ConnectionState.WaitingForNetwork ? "Ожидаем восстановления сети." : "Качество соединения снизилось. Можно выбрать другой сервер.", NotificationSeverity.Warning);
            }
            else if (status.State == ConnectionState.Connecting || status.State == ConnectionState.Verifying)
            {
                ShowToast("Подключение", status.State == ConnectionState.Verifying ? "Проверяем доступность сети через VPN." : "Устанавливаем соединение с сервером.", notifyTray: false);
            }
        }

        if (status.KillSwitchActive && !_lastObservedKillSwitch)
        {
            ShowToast("Privacy Lock активирован", "Прямой интернет заблокирован во избежание утечки трафика", NotificationSeverity.Warning);
        }
        _lastObservedKillSwitch = status.KillSwitchActive;
    }

    public void OnPrivateRouteStatusChangedForNotifications(PrivateRouteStatus status)
    {
        var oldState = _lastObservedPrivateRouteState;
        _lastObservedPrivateRouteState = status.State;

        if (oldState != status.State)
        {
            if (status.State == PrivateRouteState.Connected)
            {
                var exitInfo = !string.IsNullOrWhiteSpace(status.TorExitCountry) ? $" (Выход: {status.TorExitCountry})" : "";
                if (status.PrivacyLockActive)
                {
                    ShowToast("Private Route активен", $"Туннель VPN + Tor построен{exitInfo}", NotificationSeverity.Success);
                }
                else
                {
                    ShowToast("Private Route активен (без WFP Lock)", $"Туннель VPN + Tor построен{exitInfo}. Запустите от администратора для аппаратной блокировки утечек.", NotificationSeverity.Warning, 6500);
                }
            }
            else if (status.State == PrivateRouteState.Failed)
            {
                ShowToast("Private Route ошибка", "Сбой построения маршрута через Tor", NotificationSeverity.Error);
            }
            else if (status.State == PrivateRouteState.Blocked)
            {
                ShowToast("Privacy Lock активен", "Трафик изолирован политикой fail-closed", NotificationSeverity.Warning);
            }
        }
    }
}
