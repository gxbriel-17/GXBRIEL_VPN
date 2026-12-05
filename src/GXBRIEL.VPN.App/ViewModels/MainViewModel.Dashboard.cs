using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Helpers;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.App.ViewModels;

public sealed partial class MainViewModel
{
    private ConnectionState _dashboardConnectionState = ConnectionState.Disconnected;
    private ProxyNode? _dashboardActiveNode;
    private string? _dashboardPrivateEntryName;
    private string? _dashboardPrivateEntryCountry;
    private ProxyProtocol? _dashboardPrivateEntryProtocol;
    private readonly Queue<DateTime> _trafficSampleTimes = new();

    [ObservableProperty]
    private bool _isNotificationCenterOpen;

    [RelayCommand]
    private void OpenNotificationCenter() => IsNotificationCenterOpen = true;

    [RelayCommand]
    private void CloseNotificationCenter() => IsNotificationCenterOpen = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GraphScaleTopText))]
    [NotifyPropertyChangedFor(nameof(GraphScaleMiddleText))]
    [NotifyPropertyChangedFor(nameof(GraphSpeedUnitText))]
    private double _graphMaximumBytesPerSecond = 1024;

    [ObservableProperty]
    private string _graphHistoryStartText = "Начало";

    [ObservableProperty]
    private string _graphHistoryMiddleText = "";

    private ProxyNode? DashboardNode => IsConnected || IsConnecting ? (IsPrivateRouteMode ? null : _dashboardActiveNode) : SelectedNode?.DomainNode;
    private string DashboardCountryCode => CountryFlagResolver.ResolveCountryCode(IsPrivateRouteMode && !string.IsNullOrWhiteSpace(_dashboardPrivateEntryName)
        ? _dashboardPrivateEntryCountry ?? _dashboardPrivateEntryName : DashboardNode?.CountryCode);

    public string ServerSelectionCaption => IsPrivateRouteMode ? "Входной сервер" : "Сервер VPN";

    public string ServerCountryTitle
    {
        get
        {
            var code = DashboardCountryCode;
            return code is "GX" or "XX" ? (DashboardNode == null && string.IsNullOrWhiteSpace(_dashboardPrivateEntryName) ? "Автовыбор сервера" : "Страна не определена")
                : CountryFlagResolver.GetCountryName(code);
        }
    }

    public string ServerNodeLabel => CountryFlagResolver.CleanDisplayName(
        IsPrivateRouteMode && !string.IsNullOrWhiteSpace(_dashboardPrivateEntryName) ? _dashboardPrivateEntryName
        : DashboardNode?.DisplayName ?? (IsConnected ? (IsPrivateRouteMode ? "Входной узел не определён" : "Активный VPN-сервер") : "Автовыбор лучшего узла"));

    public string ServerFlagSource => "/GXBRIEL_VPN;component/Assets/Flags/" +
        DashboardCountryCode + ".png";

    public string ServerProtocolLabel => IsPrivateRouteMode && (IsConnected || IsConnecting)
        ? _dashboardPrivateEntryProtocol?.ToString().ToUpperInvariant() ?? "Протокол —" : DashboardNode is { } node
        ? node.Protocol.ToString().ToUpperInvariant() + (node.Security == SecurityType.Reality ? " · Reality" : "")
        : IsConnected ? "Протокол —" : "AUTO";

    public string ServerLatencyLabel => !IsPrivateRouteMode && IsConnected && !string.IsNullOrWhiteSpace(ActiveLatencyText) && ActiveLatencyText != "—" ? ActiveLatencyText : "Пинг —";

    private bool DashboardBlocked => IsPrivateRouteMode
        ? PrivateRoutePrivacyLockActive && PrivateRouteState is not (PrivateRouteState.Connected or PrivateRouteState.Degraded)
        : IsKillSwitchActive && !IsConnected;

    public bool IsDashboardInternetVerified => IsPrivateRouteMode
        ? PrivateRouteState == PrivateRouteState.Connected && PrivateRouteTorVerified && !IsPrivateRouteBlocked
        : _dashboardConnectionState == ConnectionState.Connected && IsConnected;

    public string DashboardConnectionText => DashboardBlocked || IsPrivateRouteBlocked ? "Заблокировано"
        : !IsPrivateRouteMode && _dashboardConnectionState == ConnectionState.Verifying ? "Туннель готов"
        : !IsPrivateRouteMode && _dashboardConnectionState == ConnectionState.WaitingForNetwork ? "Нет сети"
        : !IsPrivateRouteMode && _dashboardConnectionState == ConnectionState.Error ? "Ошибка"
        : !IsPrivateRouteMode && _dashboardConnectionState == ConnectionState.Stopping ? "Отключение"
        : IsConnected ? "Подключено" : IsConnecting ? "Подключение" : "Отключено";

    public string DashboardInternetText => DashboardBlocked || IsPrivateRouteBlocked ? "Заблокирован"
        : IsDashboardInternetVerified ? "Проверен"
        : IsPrivateRouteMode && PrivateRouteState == PrivateRouteState.Degraded || !IsPrivateRouteMode && _dashboardConnectionState == ConnectionState.Degraded ? "Нестабильно"
        : !IsPrivateRouteMode && _dashboardConnectionState == ConnectionState.WaitingForNetwork ? "Нет сети"
        : IsConnecting ? "Проверяется" : "Нет проверки";

    public string DashboardKillSwitchText => IsPrivateRouteMode
        ? (PrivateRoutePrivacyLockActive ? "Активен" : "Ожидание")
        : IsKillSwitchActive ? "Активен" : KillSwitchEnabled ? "Ожидание" : "Выключен";

    public string DashboardKillSwitchHint => IsPrivateRouteMode
        ? (PrivateRoutePrivacyLockActive ? "Privacy Lock включён для приватного маршрута." : "Privacy Lock пока не активирован.")
        : IsKillSwitchActive ? "Система сообщает об активной блокировке Kill Switch."
        : KillSwitchEnabled ? "Включён в настройках. Активация блокировки пока не подтверждена."
        : "Kill Switch выключен в настройках.";
    public string DashboardKillSwitchCaption => IsPrivateRouteMode ? "Privacy Lock" : "Kill Switch";
    public string DashboardInternetCaption => IsPrivateRouteMode ? "Доступ Tor" : "Доступ VPN";

    public string DashboardConnectionColor => IsConnected ? "#34D399" : IsConnecting ? "#FBBF24" : "#94A3B8";
    public string DashboardInternetColor => IsDashboardInternetVerified ? "#34D399"
        : DashboardBlocked || IsPrivateRouteBlocked || !IsPrivateRouteMode && _dashboardConnectionState is ConnectionState.WaitingForNetwork or ConnectionState.Error ? "#F87171" : IsConnected || IsConnecting ? "#FBBF24" : "#94A3B8";
    public string DashboardKillSwitchColor => (IsPrivateRouteMode ? PrivateRoutePrivacyLockActive : IsKillSwitchActive)
        ? "#34D399" : (IsPrivateRouteMode || KillSwitchEnabled) ? "#FBBF24" : "#94A3B8";

    public string DashboardProtectionSummary => DashboardBlocked || IsPrivateRouteBlocked ? "Маршрут заблокирован"
        : IsDashboardInternetVerified ? (IsPrivateRouteMode ? "Доступ через Tor подтверждён" : "Доступ через VPN подтверждён")
        : IsConnecting ? "Проверяем доступ через маршрут…"
        : IsConnected ? "Доступ ещё не подтверждён" : "VPN сейчас не используется";

    public string HomeHeadlineText => IsConnectionCancellationRequested ? "Отменяем…"
        : IsConnectionStopping ? "Отключаемся…"
        : IsConnectionStartPending ? "Подключаемся…"
        : DashboardBlocked || IsPrivateRouteBlocked ? "Маршрут заблокирован"
        : IsDashboardInternetVerified ? (IsPrivateRouteMode ? "Приватный маршрут" : "Вы подключены")
        : IsConnecting ? "Подключаемся…" : IsConnected ? "Проверяем доступ" : IsPrivateRouteMode ? "Приватный маршрут" : "Подключите VPN";

    public string HomeCaptionText => IsConnectionCancellationRequested || IsConnectionStopping ? "Дождитесь завершения"
        : IsConnectionStartPending ? "Нажмите, чтобы отменить"
        : IsConnected ? "Нажмите, чтобы отключиться"
        : IsConnecting ? "Устанавливаем соединение"
        : DashboardBlocked || IsPrivateRouteBlocked ? "Нажмите кнопку или «Снять блокировку», чтобы отключить"
        : "Нажмите кнопку для подключения";

    public string HomePowerHint => IsConnectionCancellationRequested ? "Отменяем подключение…"
        : IsConnectionStopping ? "Отключаем VPN…"
        : IsConnectionStartPending ? "Отменить подключение"
        : IsConnected || IsKillSwitchActive || IsConnecting || (IsPrivateRouteMode && (IsPrivateRouteBlocked || PrivateRoutePrivacyLockActive))
            ? (IsPrivateRouteMode ? "Отключить Private Route" : "Отключить VPN")
            : (IsPrivateRouteMode ? "Запустить Private Route (VPN + Tor)" : "Подключить VPN");
    public string HomeConnectionModeText => ConnectionMode == ConnectionMode.Tun ? "TUN" : "Прокси";
    public string HomeServerHint => $"{ServerNodeLabel}\n{ServerProtocolLabel} · {ServerLatencyLabel}";
    public string HomeLockCaption => IsPrivateRouteMode ? "Изоляция маршрута" : "Защита при разрыве";
    public string HomeInternetCaption => IsPrivateRouteMode ? "Интернет через Tor" : "Интернет через VPN";
    public string HomeConnectionDetail => IsConnected ? (IsPrivateRouteMode ? "VPN и Tor активны" : ConnectionMode == ConnectionMode.Tun ? "VPN-туннель активен" : "Прокси-режим активен") : IsConnecting ? "Устанавливаем соединение" : "Туннель выключен";
    public string HomeInternetDetail => IsDashboardInternetVerified ? "Проверка пройдена" : IsConnecting ? "Проверяем доступ" : "Прямой доступ к сети";
    public string HomeLockDetail => (IsPrivateRouteMode ? PrivateRoutePrivacyLockActive : IsKillSwitchActive) ? "Блокировка активна"
        : IsPrivateRouteMode || KillSwitchEnabled ? "Ожидает активации" : "Можно включить в настройках";

    private double GraphSpeedDivisor => GraphMaximumBytesPerSecond >= 1048576 ? 1048576 : GraphMaximumBytesPerSecond >= 1024 ? 1024 : 1;
    public string GraphSpeedUnitText => GraphSpeedDivisor == 1048576 ? "МБ/с" : GraphSpeedDivisor == 1024 ? "КБ/с" : "Б/с";
    public string GraphScaleTopText => (GraphMaximumBytesPerSecond / GraphSpeedDivisor).ToString("0.#", CultureInfo.CurrentCulture);
    public string GraphScaleMiddleText => (GraphMaximumBytesPerSecond / GraphSpeedDivisor / 2).ToString("0.#", CultureInfo.CurrentCulture);

    private void UpdateDashboardConnection(ActiveConnectionStatus status)
    {
        _dashboardConnectionState = status.State;
        _dashboardActiveNode = status.ActiveNode;
        NotifyDashboardPresentation();
    }

    private void UpdateDashboardPrivateRoute(PrivateRouteStatus status)
    {
        _dashboardPrivateEntryName = status.EntryNodeDisplayName;
        _dashboardPrivateEntryCountry = status.EntryNodeCountry;
        _dashboardPrivateEntryProtocol = status.EntryProtocol;
        NotifyDashboardPresentation();
    }

    // Refresh presentation properties when their source state changes, including settings and selection.
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsBusy) or nameof(IsConnecting) or nameof(IsAnyTestingRunning)
            or nameof(IsConnectionStartPending) or nameof(IsConnectionStopping))
            ScheduleSubscriptionChecks();
        if (e.PropertyName is nameof(IsBusy) or nameof(IsConnecting) or nameof(IsAnyTestingRunning)
            or nameof(IsConnectionStartPending) or nameof(IsConnectionStopping) or nameof(IsCoreMaintenanceRunning))
            SetProtectionModeCommand.NotifyCanExecuteChanged();
        if (e.PropertyName is nameof(IsAnyTestingRunning) or nameof(IsPrivateRouteBlocked) or nameof(IsPrivateRouteMode))
        {
            ToggleConnectionCommand.NotifyCanExecuteChanged();
            ConnectBestServerCommand.NotifyCanExecuteChanged();
        }
        if (e.PropertyName == nameof(CurrentScreen)) IsNotificationCenterOpen = false;
        if (e.PropertyName is nameof(ConnectionProgressText) or nameof(IsConnectionStartPending) or nameof(IsConnectionCancellationRequested) or nameof(IsConnectionStopping)
            or nameof(IsConnected) or nameof(IsConnecting) or nameof(IsPrivateRouteMode)
            or nameof(IsKillSwitchActive) or nameof(KillSwitchEnabled) or nameof(IsPrivateRouteBlocked)
            or nameof(PrivateRouteState) or nameof(PrivateRouteTorVerified) or nameof(PrivateRoutePrivacyLockActive)
            or nameof(SelectedNode) or nameof(ActiveLatencyText) or nameof(ActiveProtocolText) or nameof(ConnectionMode))
            NotifyDashboardPresentation();
    }

    private void NotifyDashboardPresentation()
    {
        foreach (var name in new[] { nameof(ServerSelectionCaption), nameof(ServerCountryTitle), nameof(ServerNodeLabel),
            nameof(ServerFlagSource), nameof(ServerProtocolLabel), nameof(ServerLatencyLabel), nameof(DashboardConnectionText),
            nameof(DashboardInternetText), nameof(DashboardKillSwitchText), nameof(DashboardKillSwitchHint), nameof(DashboardConnectionColor),
            nameof(DashboardInternetColor), nameof(DashboardKillSwitchColor), nameof(DashboardProtectionSummary), nameof(IsDashboardInternetVerified),
            nameof(DashboardKillSwitchCaption), nameof(DashboardInternetCaption), nameof(HeroStatusTitleText), nameof(HeroStatusSubtitleText),
            nameof(HomeHeadlineText), nameof(HomeCaptionText), nameof(HomePowerHint), nameof(ConnectionActionProgressText), nameof(IsHomeConnectionInProgress), nameof(IsHomeConnectionVerified), nameof(HomeConnectionModeText), nameof(HomeServerHint),
            nameof(HomeLockCaption), nameof(HomeInternetCaption), nameof(HomeConnectionDetail), nameof(HomeInternetDetail), nameof(HomeLockDetail) }) OnPropertyChanged(name);
    }
}
