using System;

using System.CodeDom.Compiler;

using System.Collections;

using System.Collections.Concurrent;

using System.Collections.Generic;

using System.Collections.ObjectModel;

using System.ComponentModel;

using System.Diagnostics;

using System.Diagnostics.CodeAnalysis;

using System.IO;

using System.IO.Compression;

using System.Linq;

using System.Net.Http;

using System.Security.Principal;

using System.Text;

using System.Text.Json;

using System.Threading;

using System.Threading.Tasks;

using System.Windows;

using System.Windows.Data;

using System.Windows.Media;

using System.Windows.Threading;

using CommunityToolkit.Mvvm.ComponentModel;

using CommunityToolkit.Mvvm.Input;

using GXBRIEL.VPN.App.Services;

using GXBRIEL.VPN.Application.Automation;

using GXBRIEL.VPN.Application.Contracts;

using GXBRIEL.VPN.Application.Coordination;

using GXBRIEL.VPN.Application.Health;

using GXBRIEL.VPN.Application.Housekeeping;

using GXBRIEL.VPN.Application.PrivateRoute;

using GXBRIEL.VPN.Application.Routing;

using GXBRIEL.VPN.Application.Scoring;

using GXBRIEL.VPN.Application.Selection;

using GXBRIEL.VPN.Application.Subscriptions;

using GXBRIEL.VPN.Application.Telemetry;

using GXBRIEL.VPN.Application.Updates;

using GXBRIEL.VPN.CoreAdapters.Adapters;

using GXBRIEL.VPN.CoreAdapters.Compatibility;

using GXBRIEL.VPN.CoreAdapters.PackageManager;

using GXBRIEL.VPN.CoreAdapters.PrivateRoute;

using GXBRIEL.VPN.CoreAdapters.Registry;

using GXBRIEL.VPN.CoreAdapters.Selection;

using GXBRIEL.VPN.Domain.Enums;

using GXBRIEL.VPN.Domain.Helpers;

using GXBRIEL.VPN.Domain.Models;

using GXBRIEL.VPN.Infrastructure.Database;

using GXBRIEL.VPN.Infrastructure.Environment;

using GXBRIEL.VPN.Infrastructure.Health;

using GXBRIEL.VPN.Infrastructure.PrivateRoute;

using GXBRIEL.VPN.Infrastructure.Subscriptions;

using GXBRIEL.VPN.Windows.Diagnostics;

using GXBRIEL.VPN.Windows.JobObjects;

using GXBRIEL.VPN.Windows.PrivacyLock;

using GXBRIEL.VPN.Windows.Proxy;

using GXBRIEL.VPN.Windows.Startup;

using GXBRIEL.VPN.Windows.Tun;

using Microsoft.Data.Sqlite;

using Microsoft.Extensions.Logging.Abstractions;

using Microsoft.Win32;

using Point = System.Windows.Point;

using Clipboard = System.Windows.Clipboard;

using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

using SaveFileDialog = Microsoft.Win32.SaveFileDialog;



namespace GXBRIEL.VPN.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable

{

    public enum LayoutBreakpoint

    {

        Compact,

        Regular,

        Wide

    }



    public sealed record CountryChoice(string Code, string Name, string FlagEmoji = "\ud83c\udf10", int Count = 0, string DisplayText = "", string? FlagIconSource = null)

    {

        public string FlagIconSource { get; init; } = (!string.IsNullOrEmpty(FlagIconSource)) ? FlagIconSource : (string.IsNullOrEmpty(Code) ? "/GXBRIEL_VPN;component/Assets/Flags/GX.png" : ("/GXBRIEL_VPN;component/Assets/Flags/" + CountryFlagResolver.NormalizeIso(Code) + ".png"));

    }



    private const string DefaultSpeedTestUrl = "https://cachefly.cachefly.net/50mb.test";

    private const string DefaultRealDelayUrl = "https://www.google.com/generate_204";

    private readonly DatabaseBootstrap _bootstrap;

    private readonly ISubscriptionRepository _repository;

    private readonly ISubscriptionSyncService _syncService;

    private readonly IHealthSampleRepository _healthRepo;

    private readonly ICorePackageManager _packageManager;

    private readonly INodeProbeExecutor _probeExecutor;

    private readonly INodeHealthEngine _healthEngine;

    private readonly IConnectionCoordinator _connectionCoordinator;

    private readonly ISystemProxyManager _systemProxyManager;

    private readonly IAppEnvironment _appEnvironment;

    private readonly IDatabaseBackupService _backupService;

    private readonly IApplicationUpdateService _appUpdateService;

    private readonly IRoutingProfileRepository _routingRepo;

    private readonly IRoutingDecisionEngine _routingDecisionEngine;

    private readonly IHousekeepingService _housekeepingService;

    private readonly IAutomationCoordinator _automationCoordinator;

    private readonly INodeQuarantineService _quarantineService;

    private readonly ISubscriptionScheduler _subscriptionScheduler;

    private readonly IStartupManager _startupManager;

    private readonly IDesiredStateService _desiredStateService;

    private readonly IAppLifecycleCoordinator _appLifecycleCoordinator;

    private readonly NodeScoringEngine _scoringEngine;

    private readonly HealthAggregator _aggregator;

    private readonly SafePortAllocator _portAllocator;

    private readonly SubscriptionParser _subscriptionParser;

    private readonly ITrafficTelemetryProvider _trafficTelemetryProvider;

    private readonly IPrivateRouteOrchestrator _privateRouteOrchestrator;

    private readonly HttpClient _httpClient = new();

    private readonly CancellationTokenSource _disposeCts = new();

    private Action<SubscriptionSyncResult>? _syncCompletedHandler;

    private Task? _initializationTask;

    private volatile bool _disposed;

    private volatile bool _shutdownCompleted;

    private CancellationTokenSource? _testCts;

    private CancellationTokenSource? _searchFilterDebounceCts;

    private CancellationTokenSource? _savePrefsDebounceCts;
    private DispatcherTimer? _periodicHealthTimer;

    private ApplicationUpdateManifest? _latestManifest;

    private DispatcherTimer? _durationTimer;

    private DateTime _connectedAt;

    [ObservableProperty]

    private string _currentScreen = "Home";

    [ObservableProperty]

    private string _selectedSettingsSection = "General";

    [ObservableProperty]

    private string _appVersionText = GetAssemblyVersionText();

    private static string GetAssemblyVersionText()
    {
        var raw = typeof(MainViewModel).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(raw))
        {
            var plusIndex = raw.IndexOf('+');
            return plusIndex > 0 ? raw[..plusIndex] : raw;
        }
        return typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "0.18.0";
    }

    private void ObserveBackgroundTask(Func<Task> work, string context)
    {
        if (_disposed) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                await DispatchToUiAsync(() => StatusMessage = $"{context}: {ex.Message}");
            }
        }, _disposeCts.Token);
    }

    [ObservableProperty]

    [NotifyPropertyChangedFor("InterfaceWindowWidth")]

    [NotifyPropertyChangedFor("InterfaceWindowHeight")]

    private int _interfaceScalePercent = 100;

    [ObservableProperty]

    private int _mixedConcurrency = 10;

    [ObservableProperty]

    private string _distributionModeText = "Beta";

    [ObservableProperty]

    private string _statusMessage = "Готов к работе";

    [ObservableProperty]

    [NotifyPropertyChangedFor("IsAnyActivityRunning")]

    [NotifyCanExecuteChangedFor("ConnectBestServerCommand")]

    [NotifyCanExecuteChangedFor(nameof(ToggleConnectionCommand))]
    private bool _isBusy;

    [ObservableProperty]

    [NotifyPropertyChangedFor("IsAnyTestingRunning")]

    [NotifyPropertyChangedFor("IsAnyActivityRunning")]

    [NotifyCanExecuteChangedFor("DeleteDeadNodesCommand", new string[] { "DeleteNodeCommand" })]

    private bool _isTesting;

    [ObservableProperty]

    private string _testProgressText = string.Empty;

    [ObservableProperty]

    [NotifyPropertyChangedFor("IsCompactLayout")]

    [NotifyPropertyChangedFor("IsRegularLayout")]

    [NotifyPropertyChangedFor("IsWideLayout")]

    [NotifyPropertyChangedFor("SidebarWidth")]

    [NotifyPropertyChangedFor("MainContainerMaxWidth")]

    private LayoutBreakpoint _currentBreakpoint = LayoutBreakpoint.Regular;

    [ObservableProperty]

    private double _windowActualWidth = 1020.0;

    [ObservableProperty]

    [NotifyPropertyChangedFor("HeroStatusTitleText")]

    [NotifyPropertyChangedFor("HeroStatusSubtitleText")]

    [NotifyPropertyChangedFor("IsDisconnectedIdle")]

    [NotifyPropertyChangedFor("ConnectionSummaryText")]

    [NotifyPropertyChangedFor("SessionTrafficSummaryText")]

    private bool _isConnected;

    [ObservableProperty]

    [NotifyPropertyChangedFor("HeroStatusTitleText")]

    [NotifyPropertyChangedFor("HeroStatusSubtitleText")]

    [NotifyPropertyChangedFor("IsDisconnectedIdle")]

    [NotifyPropertyChangedFor("ConnectionProgressText")]

    [NotifyCanExecuteChangedFor("ConnectBestServerCommand")]

    private bool _isConnecting;

    [ObservableProperty]

    [NotifyPropertyChangedFor("HeroStatusTitleText")]

    [NotifyPropertyChangedFor("HeroStatusSubtitleText")]

    private string _connectionStateText = "Отключено";

    [ObservableProperty]

    [NotifyPropertyChangedFor("HeroStatusSubtitleText")]

    [NotifyPropertyChangedFor("ConnectionProgressText")]

    private string _connectionDetailsText = string.Empty;

    [ObservableProperty]

    [NotifyPropertyChangedFor("ActiveRoutingModeSummary")]

    [NotifyPropertyChangedFor("SystemReadyStatusText")]

    [NotifyPropertyChangedFor("IsSmartRoutingActive")]

    [NotifyPropertyChangedFor("IsFullRoutingActive")]

    [NotifyPropertyChangedFor("IsAppsRoutingActive")]

    private string _activeRoutingPreset = "Умный режим";

    [ObservableProperty]

    [NotifyPropertyChangedFor("ConnectionSummaryText")]

    private string _activeNodeSummary = "Будет выбран автоматически (AUTO)";

    [ObservableProperty]

    [NotifyPropertyChangedFor("ConnectionSummaryText")]

    private string _selectedServerLocationText = "✦ Рекомендуемый сервер";

    [ObservableProperty]

    private string _activeServerFlagIconSource = "/GXBRIEL_VPN;component/Assets/Flags/GX.png";

    [ObservableProperty]

    private bool _hasActiveServerFlag;

    [ObservableProperty]

    private bool _hasNoFilteredNodes;

    [ObservableProperty]

    private bool _hasNoSubscriptions;

    [ObservableProperty]

    private string _trafficDownText = "0.0 КБ/с";

    [ObservableProperty]

    private string _trafficUpText = "0.0 КБ/с";

    [ObservableProperty]

    [NotifyPropertyChangedFor("SessionTrafficSummaryText")]

    [NotifyPropertyChangedFor("SessionDownloadedSubtext")]

    [NotifyPropertyChangedFor("SessionTotalTrafficText")]

    private string _sessionDownloadedText = "0 Б";

    [ObservableProperty]

    [NotifyPropertyChangedFor("SessionTrafficSummaryText")]

    [NotifyPropertyChangedFor("SessionUploadedSubtext")]

    [NotifyPropertyChangedFor("SessionTotalTrafficText")]

    private string _sessionUploadedText = "0 Б";

    [ObservableProperty]

    [NotifyPropertyChangedFor("SessionTrafficSummaryText")]

    [NotifyPropertyChangedFor("SessionTotalTrafficShortText")]

    private string _sessionTotalBytesText = "0 Б";

    [ObservableProperty]

    private PointCollection _trafficDownGraphPoints = new PointCollection();

    [ObservableProperty]

    private PointCollection _trafficDownLinePoints = new PointCollection();

    [ObservableProperty]

    private PointCollection _trafficUpLinePoints = new PointCollection();

    [ObservableProperty]

    private string _trafficPeakSpeedText = "0 Б/с";

    [ObservableProperty]

    private bool _isWindowSuspended;

    [ObservableProperty]

    [NotifyPropertyChangedFor("TrafficGraphToggleText")]

    private bool _isTrafficGraphVisible = true;

    [ObservableProperty]

    private string _selectedCoreFilter = "Supported";

    private readonly Queue<double> _downlinkHistory = new Queue<double>();

    private readonly Queue<double> _uplinkHistory = new Queue<double>();

    private const int GraphHistoryCapacity = 121;

    private static readonly TimeSpan TrafficPollInterval = TimeSpan.FromMilliseconds(500);


    private double _peakBytesPerSec;

    [ObservableProperty]

    private string _activeLocationText = "—";

    [ObservableProperty]

    private string _activeProtocolText = "—";

    [ObservableProperty]

    private string _activeCoreText = "Xray Core";

    [ObservableProperty]

    private string _activeScoreText = "—";

    [ObservableProperty]

    private string _activeConfidenceText = "—";

    [ObservableProperty]

    private string _activePortText = "10808 (SOCKS5)";

    [ObservableProperty]

    [NotifyPropertyChangedFor("SessionTrafficSummaryText")]

    private string _connectionDurationText = "00:00:00";

    [ObservableProperty]

    private string _activeLatencyText = "—";

    [ObservableProperty]

    private bool _isConnectionDetailsExpanded;

    [ObservableProperty]

    private bool _isTunRequiredWarningVisible;

    [ObservableProperty]

    private string _searchQuery = string.Empty;

    [ObservableProperty]

    private string _selectedFilterChip = "All";

    [ObservableProperty]

    private int _totalNodesCount;

    [ObservableProperty]

    private string _serverListSummary = "Показано 0 из 0";

    [ObservableProperty]

    [NotifyPropertyChangedFor("SystemReadyStatusText")]

    private int _healthyNodesCount;

    [ObservableProperty]

    private int _degradedNodesCount;

    [ObservableProperty]

    private int _quarantinedNodesCount;

    [ObservableProperty]

    private bool _autoPurgeDeadOnTest;

    [ObservableProperty]

    private ProxyNodeItemViewModel? _selectedNode;

    [ObservableProperty]

    private bool _isNodeDetailOpen;

    [ObservableProperty]

    private string _selectedNodeDetailRemark = string.Empty;

    [ObservableProperty]

    private string _selectedNodeDetailAddress = string.Empty;

    [ObservableProperty]

    private string _selectedNodeDetailProtocol = string.Empty;

    [ObservableProperty]

    private string _selectedNodeDetailMedian = "-";

    [ObservableProperty]

    private string _selectedNodeDetailP95 = "-";

    [ObservableProperty]

    private string _selectedNodeDetailJitter = "-";

    [ObservableProperty]

    private string _selectedNodeDetailSpeed = "—";

    [ObservableProperty]

    private string _selectedNodeDetailStatus = "Неизвестно";

    [ObservableProperty]

    private string _newSubName = string.Empty;

    [ObservableProperty]

    private string _newSubUrl = string.Empty;

    [ObservableProperty]

    private string _newSubFetchMode = "Auto";

    [ObservableProperty]

    private int _newSubUpdateIntervalMinutes;

    [ObservableProperty]

    private string _subModalTitle = "Добавить подписку";

    [ObservableProperty]

    private string _subModalSubmitText = "Добавить";

    [ObservableProperty]

    private string? _editingSubscriptionId;

    [ObservableProperty]

    private bool _isAddSubModalOpen;

    [ObservableProperty]

    private string _subscriptionFormError = string.Empty;

    [ObservableProperty]

    private string _addSubFormatPreviewText = "Формат: Ожидание ввода ссылки...";

    [ObservableProperty]

    private string _addSubPreviewDetailsText = "Вставьте ссылку подписки для предпросмотра серверов";

    [ObservableProperty]

    private bool _isAddSubPreviewReady;

    [ObservableProperty]

    private SubscriptionItemViewModel? _selectedSubscription;

    [ObservableProperty]
    private string _explainDomainInput = "youtube.com";

    [ObservableProperty]
    private string _explainProcessInput = string.Empty;

    [ObservableProperty]
    private string _explainTargetText = "ЧЕРЕЗ VPN";

    [ObservableProperty]
    private string _explainReasonText = "Введите домен, URL или IP (например, youtube.com или 192.168.1.1) и нажмите «Проверить».";

    [ObservableProperty]
    private string _explainStepsText = string.Empty;

    [ObservableProperty]
    private bool _explainIsError;

    [ObservableProperty]
    private bool _explainHasQuickDomain;

    private string _lastExplainedDomain = string.Empty;

    [ObservableProperty]
    private bool _isExplainResultVisible;

    [ObservableProperty]
    private string _geoResourcesStatusText = "Geo-базы: проверка...";

    [ObservableProperty]
    private string _customAppExecutableInput = string.Empty;

    [ObservableProperty]
    private string _customAppTarget = "Proxy";

    [ObservableProperty]
    private string _appRoutingFeedback = string.Empty;

    [ObservableProperty]
    private bool _isLoadingApps;

    [ObservableProperty]
    private DiscoveredApplication? _selectedDiscoveredApp;

    [ObservableProperty]
    private bool _customDomainIsError;

    public ObservableCollection<RoutingApplication> ProfileApplications { get; } = new();
    public ObservableCollection<DiscoveredApplication> AvailableApps { get; } = new();
    private readonly RoutingResourceProvider _routingResourceProvider = new(NullLogger<RoutingResourceProvider>.Instance);
    private readonly ApplicationDiscoveryService _appDiscoveryService = new(NullLogger<ApplicationDiscoveryService>.Instance);

    [ObservableProperty]

    private string _directDnsText = "1.1.1.1, 8.8.8.8, 77.88.8.8 (Yandex DNS)";

    [ObservableProperty]

    private string _proxyDnsText = "https://1.1.1.1/dns-query (Cloudflare DoH)";

    [ObservableProperty]

    private string _customDomainInput = string.Empty;

    [ObservableProperty]

    private string _customDomainTarget = "Proxy";

    [ObservableProperty]

    private string _customDomainFeedback = string.Empty;

    [ObservableProperty]

    private string _selectedAutomationPreset = "Баланс (Рекомендуется)";

    [ObservableProperty]

    private bool _autoSelectEnabled = true;

    [ObservableProperty]

    private bool _autoFailoverEnabled = true;

    [ObservableProperty]

    private bool _backgroundHealthEnabled = true;

    [ObservableProperty]

    private bool _subscriptionAutoUpdateEnabled = true;

    [ObservableProperty]

    private bool _testNewNodesAfterUpdate = true;

    [ObservableProperty]

    private bool _excludeDeadFromAuto = true;

    [ObservableProperty]

    private bool _housekeepingEnabled = true;

    [ObservableProperty]

    private string _housekeepingPreviewText = string.Empty;

    [ObservableProperty]

    private bool _isHousekeepingPreviewVisible;

    [ObservableProperty]

    private CorePackageItemViewModel? _selectedCore;

    [ObservableProperty]

    private string _coreInstallRootText = Path.Combine(AppContext.BaseDirectory, "runtime", "cores");

    [ObservableProperty]

    private string _coreMaintenanceStatusText = "Для REALITY: Xray / sing-box. V2Ray — для узлов без REALITY. Другие пакеты можно скачать без активации.";

    [ObservableProperty]

    [NotifyPropertyChangedFor("IsAnyActivityRunning")]

    private bool _isCoreMaintenanceRunning;

    [ObservableProperty]

    private string _selectedChannelText = "Beta";

    [ObservableProperty]

    private string _appUpdateStatusText = "Локальная сборка: обновление выполняется через scripts\\build-local.ps1.";

    [ObservableProperty]

    private bool _hasAppUpdate;

    [ObservableProperty]

    [NotifyPropertyChangedFor("IsAnyActivityRunning")]

    private bool _isUpdatingApp;

    [ObservableProperty]

    private string _appUpdateProgressText = string.Empty;

    [ObservableProperty]

    private string _candidateAppVersion = string.Empty;

    [ObservableProperty]

    private string _candidateAppNotes = string.Empty;

    [ObservableProperty]

    private bool _startWithWindows;

    [ObservableProperty]

    private bool _startMinimized;

    [ObservableProperty]

    private bool _closeToTray = true;

    [ObservableProperty]

    private bool _notificationsEnabled = true;

    [ObservableProperty]

    [NotifyPropertyChangedFor("ActiveRoutingModeSummary")]

    [NotifyPropertyChangedFor("IsTunModeActive")]

    [NotifyPropertyChangedFor("IsSystemProxyModeActive")]

    private ConnectionMode _connectionMode;

    [ObservableProperty]

    private string _connectionModeText = "Системный прокси (WinINet / Без прав администратора)";

    [ObservableProperty]

    [NotifyPropertyChangedFor("KillSwitchStatusText")]

    [NotifyPropertyChangedFor("KillSwitchBadgeBackground")]

    [NotifyPropertyChangedFor("KillSwitchBadgeForeground")]

    private bool _killSwitchEnabled;

    [ObservableProperty]

    [NotifyPropertyChangedFor("KillSwitchStatusText")]

    [NotifyPropertyChangedFor("KillSwitchBadgeBackground")]

    [NotifyPropertyChangedFor("KillSwitchBadgeForeground")]

    [NotifyPropertyChangedFor("HeroStatusTitleText")]

    [NotifyPropertyChangedFor("HeroStatusSubtitleText")]

    [NotifyPropertyChangedFor("IsDisconnectedIdle")]

    private bool _isKillSwitchActive;

    [ObservableProperty]

    private bool _isGroupingByCountry;

    [ObservableProperty]

    private string _currentSortColumn = "Default";

    [ObservableProperty]

    private string _currentSortDirection = "Ascending";

    [ObservableProperty]

    private string _speedTestUrl = "https://cachefly.cachefly.net/50mb.test";

    [ObservableProperty]

    private string _realDelayUrl = "https://www.google.com/generate_204";

    [ObservableProperty]

    [NotifyPropertyChangedFor("IsAnyTestingRunning")]

    [NotifyPropertyChangedFor("IsAnyActivityRunning")]

    [NotifyCanExecuteChangedFor("DeleteDeadNodesCommand", new string[] { "DeleteNodeCommand" })]

    private bool _isSpeedTesting;

    [ObservableProperty]

    [NotifyPropertyChangedFor("ActiveProtectionModeSummary")]

    [NotifyPropertyChangedFor("IsStandardModeActive")]

    [NotifyPropertyChangedFor("HeroStatusTitleText")]

    [NotifyPropertyChangedFor("HeroStatusSubtitleText")]

    [NotifyPropertyChangedFor("IsDisconnectedIdle")]

    [NotifyPropertyChangedFor("IsPrivateRouteBootstrapping")]

    private bool _isPrivateRouteMode;

    [ObservableProperty]

    [NotifyPropertyChangedFor("IsPrivateRouteBootstrapping")]

    private PrivateRouteState _privateRouteState;

    [ObservableProperty]

    private bool _privateRouteAllowLan = true;

    [ObservableProperty]

    private string _privateRouteTorVersionText = "Tor Expert Bundle";

    [ObservableProperty]

    private string _privateRouteTorDataDir = @"%LocalAppData%\GXBRIEL_VPN\tor";

    public bool IsPrivateRouteBootstrapping => IsPrivateRouteMode && (PrivateRouteState is PrivateRouteState.Preparing or PrivateRouteState.SelectingEntryNode or PrivateRouteState.StartingVpn or PrivateRouteState.StartingTor or PrivateRouteState.TorBootstrapping or PrivateRouteState.VerifyingRoute or PrivateRouteState.Reconnecting);

    partial void OnPrivateRouteAllowLanChanged(bool value)
    {
        _privateRouteOrchestrator?.SetAllowLan(value);
        if (!_isLoadingPreferences) SaveCurrentPreferences();
    }

    [ObservableProperty]

    private string _privateRouteStateText = "Отключено";

    [ObservableProperty]

    private int _privateRouteTorBootstrapPercent;

    [ObservableProperty]

    private string _privateRouteTorExitIp = "—";

    [ObservableProperty]

    private string _privateRouteTorExitCountry = "—";

    [ObservableProperty]

    private bool _privateRouteTorVerified;

    [ObservableProperty]

    [NotifyPropertyChangedFor("PrivateRouteLockStatusText")]

    private bool _privateRoutePrivacyLockActive;

    [ObservableProperty]

    [NotifyPropertyChangedFor("PrivateRouteDnsStatusText")]

    private bool _privateRouteDnsProtected;

    [ObservableProperty]

    private string _privateRouteStatusMessage = "Готов к запуску";

    [ObservableProperty]

    private string _privateRouteBlockWarning = string.Empty;

    [ObservableProperty]

    [NotifyPropertyChangedFor("HeroStatusTitleText")]

    [NotifyPropertyChangedFor("HeroStatusSubtitleText")]

    [NotifyPropertyChangedFor("IsDisconnectedIdle")]

    private bool _isPrivateRouteBlocked;

    [ObservableProperty]

    private string _privateRouteEntrySummary = "—";

    [ObservableProperty]

    [NotifyPropertyChangedFor("HasDiagnosticWarnings")]

    [NotifyPropertyChangedFor("HasDiagnosticFailures")]

    private PrivateRouteDiagnosticReport? _privateRouteDiagnosticsReport;

    public bool HasDiagnosticWarnings => PrivateRouteDiagnosticsReport?.Warnings?.Count > 0;

    public bool HasDiagnosticFailures => PrivateRouteDiagnosticsReport?.Failures?.Count > 0;

    [ObservableProperty]

    private bool _isDiagnosticsRunning;

    [ObservableProperty]

    private bool _isDiagnosticModalOpen;

    [ObservableProperty]

    private bool _isOnboardingOpen;

    [ObservableProperty]

    private int _onboardingStep = 1;

    private bool _isLoadingPreferences;

    [ObservableProperty]

    private string _selectedCountryCode = "";

    private bool _refreshingCountryChoices;
    private bool _isRestoringCountrySelection;
    private string _lastSelectedCountryCode = string.Empty;

    public BatchObservableCollection<ProxyNodeItemViewModel> Nodes { get; } = new BatchObservableCollection<ProxyNodeItemViewModel>();

    public BatchObservableCollection<ProxyNodeItemViewModel> FilteredNodes { get; } = new BatchObservableCollection<ProxyNodeItemViewModel>();

    public ObservableCollection<SubscriptionItemViewModel> Subscriptions { get; } = new ObservableCollection<SubscriptionItemViewModel>();

    public BatchObservableCollection<CorePackageItemViewModel> Cores { get; } = new BatchObservableCollection<CorePackageItemViewModel>();

    public ObservableCollection<int> InterfaceScaleOptions { get; } = new ObservableCollection<int>

    {

        100,

        125,

        150

    };

    public ObservableCollection<int> MixedConcurrencyOptions { get; } = new ObservableCollection<int>

    {

        4,

        6,

        8,

        10,

        12,

        16

    };



    public double InterfaceWindowWidth

    {

        get

        {

            int interfaceScalePercent = InterfaceScalePercent;

            int num;

            if (interfaceScalePercent >= 150)

            {

                num = 1360;

            }

            else

            {

                num = ((interfaceScalePercent < 125) ? 1020 : 1200);

            }



            return num;

        }

    }



    public double InterfaceWindowHeight

    {

        get

        {

            int interfaceScalePercent = InterfaceScalePercent;

            int num;

            if (interfaceScalePercent >= 150)

            {

                num = 900;

            }

            else

            {

                num = ((interfaceScalePercent < 125) ? 740 : 820);

            }



            return num;

        }

    }



    public string LocalBuildFolder => Path.Combine(AppContext.BaseDirectory);



    public bool IsAnyTestingRunning

    {

        get

        {

            if (!IsTesting)

            {

                return IsSpeedTesting;

            }



            return true;

        }

    }



    private bool CanEditServers => !IsAnyTestingRunning;



    public bool IsAnyActivityRunning =>
        IsBusy || IsTesting || IsSpeedTesting || IsCoreMaintenanceRunning || IsUpdatingApp || IsDiagnosticsRunning;



    public bool IsCompactLayout => CurrentBreakpoint == LayoutBreakpoint.Compact;

    public bool IsRegularLayout => CurrentBreakpoint == LayoutBreakpoint.Regular;

    public bool IsWideLayout => CurrentBreakpoint == LayoutBreakpoint.Wide;

    public double SidebarWidth => IsCompactLayout ? 72 : 208;

    public double MainContainerMaxWidth => IsWideLayout ? 1200 : (IsCompactLayout ? 740 : 960);



    public string HeroStatusTitleText

    {

        get

        {

            if (IsConnected)

            {

                if (!IsPrivateRouteMode)

                {

                    return ConnectionStateText;

                }



                return PrivateRouteState == PrivateRouteState.Degraded ? "Нестабильно" : IsDashboardInternetVerified ? "Защищено (Tor)" : "Маршрут Tor";

            }



            if (IsConnecting)

            {

                if (!IsPrivateRouteMode)

                {

                    return ConnectionStateText;

                }



                return "Подключение...";

            }



            if (IsPrivateRouteBlocked || IsKillSwitchActive)

            {

                return "Заблокировано";

            }



            if (!IsPrivateRouteMode)

            {

                return "Отключено";

            }



            return "Private Route";

        }

    }



    public string HeroStatusSubtitleText => DashboardProtectionSummary;



    public bool IsDisconnectedIdle

    {

        get

        {

            if (!IsConnected && !IsConnecting && !IsPrivateRouteBlocked)

            {

                return !IsKillSwitchActive;

            }



            return false;

        }

    }



    public string SystemReadyStatusText => $"✓ Система готова · {HealthyNodesCount} доступных серверов · {ActiveRoutingPreset}";



    public string ConnectionProgressText

    {

        get

        {

            if (!IsConnecting || string.IsNullOrWhiteSpace(ConnectionDetailsText))

            {

                return ConnectionStateText;

            }



            return ConnectionDetailsText;

        }

    }



    public string ConnectionSummaryText

    {

        get

        {

            List<string> list = new List<string>();

            if (!string.IsNullOrWhiteSpace(SelectedServerLocationText) && !SelectedServerLocationText.Contains("AUTO"))

            {

                list.Add(SelectedServerLocationText);

            }

            else if (!string.IsNullOrWhiteSpace(ActiveNodeSummary) && !ActiveNodeSummary.Contains("AUTO"))

            {

                list.Add(ActiveNodeSummary);

            }

            else

            {

                list.Add("Рекомендуемый сервер");

            }



            if (!string.IsNullOrWhiteSpace(ActiveProtocolText) && ActiveProtocolText != "—")

            {

                list.Add(ActiveProtocolText);

            }



            if (!string.IsNullOrWhiteSpace(ActiveLatencyText) && ActiveLatencyText != "—")

            {

                list.Add("⏱ " + ActiveLatencyText);

            }



            if (!string.IsNullOrWhiteSpace(ActiveLocationText) && ActiveLocationText != "—")

            {

                list.Add(ActiveLocationText);

            }



            return string.Join("  •  ", list);

        }

    }



    public string SessionTrafficSummaryText => "Сессия: " + ConnectionDurationText + "  •  Всего: " + (string.IsNullOrWhiteSpace(SessionTotalBytesText) ? "0 МБ" : SessionTotalBytesText);

    public string SessionDownloadedSubtext => "Всего: " + (string.IsNullOrWhiteSpace(SessionDownloadedText) ? "0 МБ" : SessionDownloadedText);

    public string SessionUploadedSubtext => "Всего: " + (string.IsNullOrWhiteSpace(SessionUploadedText) ? "0 МБ" : SessionUploadedText);

    public string SessionTotalTrafficShortText => "Суммарно: " + (string.IsNullOrWhiteSpace(SessionTotalBytesText) ? "0 МБ" : SessionTotalBytesText);

    public string SessionTotalTrafficText => $"↓ {SessionDownloadedText}  •  ↑ {SessionUploadedText}";

    public string ActiveRoutingModeSummary => ActiveRoutingPreset;



    public string ConnectionModeBadgeText

    {

        get

        {

            if (ConnectionMode != ConnectionMode.Tun)

            {

                return "System Proxy";

            }



            return "TUN";

        }

    }



    public bool IsSmartRoutingActive

    {

        get

        {

            string activeRoutingPreset = ActiveRoutingPreset;

            if (activeRoutingPreset == null || !activeRoutingPreset.Contains("Умный", StringComparison.OrdinalIgnoreCase))

            {

                return ActiveRoutingPreset?.Contains("Smart", StringComparison.OrdinalIgnoreCase) ?? false;

            }



            return true;

        }

    }



    public bool IsFullRoutingActive

    {

        get

        {

            string activeRoutingPreset = ActiveRoutingPreset;

            if (activeRoutingPreset == null || !activeRoutingPreset.Contains("Весь", StringComparison.OrdinalIgnoreCase))

            {

                return ActiveRoutingPreset?.Contains("Full", StringComparison.OrdinalIgnoreCase) ?? false;

            }



            return true;

        }

    }



    public bool IsAppsRoutingActive

    {

        get

        {

            string activeRoutingPreset = ActiveRoutingPreset;

            if (activeRoutingPreset == null || !activeRoutingPreset.Contains("приложения", StringComparison.OrdinalIgnoreCase))

            {

                return ActiveRoutingPreset?.Contains("Apps", StringComparison.OrdinalIgnoreCase) ?? false;

            }



            return true;

        }

    }



    public string TrafficGraphToggleText

    {

        get

        {

            if (!IsTrafficGraphVisible)

            {

                return "Показать график";

            }



            return "Скрыть график";

        }

    }



    public ObservableCollection<CustomDomainRuleItem> CustomDomainRules { get; } = new ObservableCollection<CustomDomainRuleItem>();

    public bool IsTunModeActive => ConnectionMode == ConnectionMode.Tun;

    public bool IsSystemProxyModeActive => ConnectionMode == ConnectionMode.SystemProxy;



    public string KillSwitchStatusText

    {

        get

        {

            if (!IsKillSwitchActive)

            {

                if (!KillSwitchEnabled)

                {

                    return "Kill Switch: Выключен";

                }



                return "Kill Switch: Ожидание подключения";

            }



            return "Защита активна (Kill Switch)";

        }

    }



    public string KillSwitchBadgeBackground

    {

        get

        {

            if (!IsKillSwitchActive)

            {

                if (!KillSwitchEnabled)

                {

                    return "#1094A3B8";

                }



                return "#20F59E0B";

            }



            return "#2010B981";

        }

    }



    public string KillSwitchBadgeForeground

    {

        get

        {

            if (!IsKillSwitchActive)

            {

                if (!KillSwitchEnabled)

                {

                    return "#94A3B8";

                }



                return "#F59E0B";

            }



            return "#10B981";

        }

    }



    public bool IsStandardModeActive => !IsPrivateRouteMode;



    public string ActiveProtectionModeSummary

    {

        get

        {

            if (!IsPrivateRouteMode)

            {

                return "Стандартный VPN";

            }



            return "Приватный маршрут (Tor over VPN)";

        }

    }



    public string PrivateRouteLockStatusText

    {

        get

        {

            if (!PrivateRoutePrivacyLockActive)

            {

                return "Kill Switch: Ожидание";

            }



            return "Kill Switch: Активен";

        }

    }



    public string PrivateRouteDnsStatusText

    {

        get

        {

            if (!PrivateRouteDnsProtected)

            {

                return "DNS: Системный";

            }



            return "DNS: Защищён";

        }

    }



    public UserPreferences CurrentPreferences { get; private set; } = new UserPreferences();

    public ObservableCollection<CountryChoice> CountryChoices { get; } = new ObservableCollection<CountryChoice>

    {

        new CountryChoice("", "Все страны · Автоматически", "\ud83c\udf10", 0, "Все страны · Автоматически", "/GXBRIEL_VPN;component/Assets/Flags/GX.png")

    };

    public bool IsExiting { get; set; }



    public void UpdateWindowWidth(double width)

    {

        if (!(width <= 0.0))

        {

            WindowActualWidth = width;

            LayoutBreakpoint layoutBreakpoint = ((!(width < 900.0)) ? ((!(width >= 1400.0)) ? LayoutBreakpoint.Regular : LayoutBreakpoint.Wide) : LayoutBreakpoint.Compact);

            LayoutBreakpoint layoutBreakpoint2 = layoutBreakpoint;

            if (CurrentBreakpoint != layoutBreakpoint2)

            {

                CurrentBreakpoint = layoutBreakpoint2;

            }

        }

    }



    [RelayCommand]

    private void ToggleTrafficGraphMode()

    {

        IsTrafficGraphVisible = !IsTrafficGraphVisible;

    }



    private bool CanSetProtectionMode() => !IsBusy && !IsConnecting && !IsAnyTestingRunning
        && !IsCoreMaintenanceRunning && !IsConnectionStartPending && !IsConnectionStopping;

    [RelayCommand(CanExecute = nameof(CanSetProtectionMode))]
    public async Task SetProtectionModeAsync(string mode)
    {
        if (string.IsNullOrWhiteSpace(mode) || !CanSetProtectionMode()) return;

        var wantPrivate = mode.Equals("PrivateRoute", StringComparison.OrdinalIgnoreCase)
            || mode.Equals("Private", StringComparison.OrdinalIgnoreCase)
            || mode.Contains("Private", StringComparison.OrdinalIgnoreCase);
        if (IsPrivateRouteMode == wantPrivate) return;

        var wasActive = IsConnected || IsConnecting || IsKillSwitchActive
            || (IsPrivateRouteMode && (IsPrivateRouteBlocked || PrivateRoutePrivacyLockActive))
            || (_privateRouteOrchestrator?.CurrentStatus.State ?? PrivateRouteState.Disabled) != PrivateRouteState.Disabled;
        IsBusy = true;
        StatusMessage = wantPrivate
            ? "Переключаемся на Private Route: останавливаем текущий VPN…"
            : "Переключаемся на обычный VPN: останавливаем Private Route…";

        try
        {
            if (wasActive)
            {
                if ((IsPrivateRouteMode || (_privateRouteOrchestrator?.CurrentStatus.State ?? PrivateRouteState.Disabled) != PrivateRouteState.Disabled)
                    && _privateRouteOrchestrator != null)
                    await _privateRouteOrchestrator.StopAsync();
                else if (_connectionCoordinator != null)
                    await _connectionCoordinator.DisconnectAsync();

                _durationTimer?.Stop();
                _durationTimer = null;
                ConnectionDurationText = "00:00:00";
                TrafficDownText = "0.0 КБ/с";
                TrafficUpText = "0.0 КБ/с";
                ResetTrafficGraph();
            }

            IsPrivateRouteMode = wantPrivate;
            var modeName = wantPrivate ? "Private Route (VPN → Tor)" : "обычный VPN";
            StatusMessage = wasActive
                ? $"Выбран режим {modeName}. Предыдущее соединение остановлено — нажмите кнопку подключения."
                : $"Выбран режим {modeName}. Нажмите кнопку подключения, чтобы начать.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Не удалось переключить режим: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }



    [RelayCommand]

    public async Task RunPrivateRouteDiagnosticsAsync()

    {

        if (IsDiagnosticsRunning)

        {

            return;

        }



        IsDiagnosticsRunning = true;

        StatusMessage = "Запуск 10-точечной проверки Private Route...";

        try

        {

            PrivateRouteDiagnosticsReport = await _privateRouteOrchestrator.RunDiagnosticsAsync();

            IsDiagnosticModalOpen = true;

            StatusMessage = "Диагностика Private Route: " + PrivateRouteDiagnosticsReport.Summary;

        }

        catch (Exception ex)

        {

            StatusMessage = "Ошибка диагностики: " + ex.Message;

        }

        finally

        {

            IsDiagnosticsRunning = false;

        }

    }



    [RelayCommand]

    public void CloseDiagnosticModal()

    {

        IsDiagnosticModalOpen = false;

    }



    private void OnPrivateRouteStateChanged(PrivateRouteStatus status)

    {

        DispatchToUi(() =>

        {

            OnPrivateRouteStatusChangedForNotifications(status);
            UpdateDashboardPrivateRoute(status);
            PrivateRouteState = status.State;

            PrivateRouteTorBootstrapPercent = status.TorBootstrapPercent;

            PrivateRouteTorExitIp = status.TorExitIp ?? "—";

            PrivateRouteTorExitCountry = status.TorExitCountry ?? "—";

            PrivateRouteTorVerified = status.TorVerified;

            PrivateRoutePrivacyLockActive = status.PrivacyLockActive;

            PrivateRouteDnsProtected = status.DnsProtected;

            PrivateRouteStatusMessage = status.StatusMessage ?? string.Empty;

            if (!string.IsNullOrEmpty(status.EntryNodeDisplayName))

            {

                PrivateRouteEntrySummary = $"{status.EntryNodeDisplayName} ({status.EntryProtocol} / {status.EntryNodeCountry})";

            }

            else

            {

                PrivateRouteEntrySummary = "—";

            }



            IsPrivateRouteBlocked = status.State == PrivateRouteState.Blocked || status.State == PrivateRouteState.Failed;

            if (IsPrivateRouteBlocked)

            {

                string text = ((status.State == PrivateRouteState.Failed) ? "Ошибка запуска: " : "ВНИМАНИЕ: Сбой узла! Включен Privacy Lock — весь исходящий трафик заблокирован во избежание утечек. ");

                PrivateRouteBlockWarning = text + status.StatusMessage;

            }

            else

            {

                PrivateRouteBlockWarning = string.Empty;

            }



            string privateRouteStateText = status.State switch

            {

                PrivateRouteState.Preparing => "Подготовка окружения...",

                PrivateRouteState.SelectingEntryNode => "Выбор лучшего узла входа...",

                PrivateRouteState.StartingVpn => "Подключение к VPN-транспорту...",

                PrivateRouteState.StartingTor => "Запуск Tor...",

                PrivateRouteState.TorBootstrapping => $"Построение цепи Tor ({status.TorBootstrapPercent}%)...",

                PrivateRouteState.VerifyingRoute => (!string.IsNullOrWhiteSpace(status.StatusMessage)) ? status.StatusMessage : "Верификация маршрута Tor...",

                PrivateRouteState.Connected => "Защищено (Tor over VPN)",

                PrivateRouteState.Degraded => "Нестабильно",

                PrivateRouteState.Blocked => "ЗАБЛОКИРОВАНО (Privacy Lock)",

                PrivateRouteState.Reconnecting => $"Переподключение (попытка {status.RecoveryAttempt})...",

                PrivateRouteState.Failed => "Ошибка подключения",

                PrivateRouteState.Stopping => "Отключение...",

                _ => "Отключено",

            };

            PrivateRouteStateText = privateRouteStateText;

            if (IsPrivateRouteMode)

            {

                IsConnected = status.IsTrafficAllowed;

                PrivateRouteState state = status.State;

                bool isConnecting = (((uint)(state - 1) <= 5u || state == PrivateRouteState.Reconnecting) ? true : false);

                IsConnecting = isConnecting;

                ConnectionStateText = PrivateRouteStateText;

                if (status.State is PrivateRouteState.Connected or PrivateRouteState.Degraded)

                {

                    var exitIp = string.IsNullOrWhiteSpace(status.TorExitIp) ? "—" : status.TorExitIp;
                    var exitCountry = string.IsNullOrWhiteSpace(status.TorExitCountry) ? "Tor Network" : status.TorExitCountry;
                    ActiveNodeSummary = $"{status.EntryNodeDisplayName} → Tor Circuit → {exitIp} [{exitCountry}]";

                    ActiveProtocolText = $"TOR OVER {status.EntryProtocol}";

                    ActiveLocationText = exitCountry;

                    ActiveCoreText = "sing-box + Tor Expert Bundle";

                    StatusMessage = status.State == PrivateRouteState.Degraded
                        ? "Private Route работает нестабильно. Проверяем устойчивость цепи Tor..."
                        : (status.StatusMessage ?? "Приватный маршрут активен. Назначение и DNS скрыты от владельца VPN.");

                    EnsureTrafficTimerStarted(() => _trafficTelemetryProvider.GetLiveTrafficSnapshotAsync("sing-box", 17480, 17480));

                }

                else if (status.State == PrivateRouteState.Blocked)

                {

                    StatusMessage = "Трафик заблокирован политикой fail-closed. Утечки исключены.";

                }

                else if (status.State == PrivateRouteState.Failed || status.State == PrivateRouteState.Disabled)

                {

                    StatusMessage = ((status.State == PrivateRouteState.Failed) ? ("Ошибка Private Route: " + status.StatusMessage) : "Private Route отключён.");

                    StopTrafficTimer(resetActiveServer: false);

                }

            }

        });

    }



    public MainViewModel()

    {

        _appEnvironment = AppEnvironment.Detect();

        _distributionModeText = _appEnvironment.Mode.ToString();

        _appEnvironment.EnsureDirectoriesCreated();

        _bootstrap = new DatabaseBootstrap(_appEnvironment.DatabasePath);

        _repository = new SqliteSubscriptionRepository(_bootstrap);

        _healthRepo = new SqliteHealthRepository(_bootstrap);

        _backupService = new DatabaseBackupService(_appEnvironment);

        _appUpdateService = new ApplicationUpdateService(_appEnvironment, _backupService);

        SubscriptionFetcher fetcher = new SubscriptionFetcher();

        _subscriptionParser = new SubscriptionParser();

        SubscriptionSanityPolicy sanityPolicy = new SubscriptionSanityPolicy();

        var syncService = new SubscriptionSyncService(_repository, fetcher, _subscriptionParser, sanityPolicy, () => GetActiveLocalProxyEndpoint());
        var subscriptionDispatcher = Dispatcher.CurrentDispatcher;
        _syncCompletedHandler = result => subscriptionDispatcher.BeginInvoke(
            new Action(() => QueueSubscriptionCheck(result.SubscriptionId)), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        syncService.SyncCompleted += _syncCompletedHandler;
        _syncService = syncService;

        CoreRegistry coreRegistry = new CoreRegistry();

        coreRegistry.RegisterAdapter(new XrayCoreAdapter());

        coreRegistry.RegisterAdapter(new SingBoxCoreAdapter());

        coreRegistry.RegisterAdapter(new V2FlyCoreAdapter());

        GitHubReleaseProvider releaseProvider = new GitHubReleaseProvider(_httpClient);

        CoreAssetResolver assetResolver = new CoreAssetResolver();

        string runtimeCoresDirectory = Path.Combine(AppContext.BaseDirectory, "runtime", "cores");

        _packageManager = new CorePackageManager(runtimeCoresDirectory, coreRegistry, releaseProvider, assetResolver, _httpClient);

        ProtocolCoreCompatibilityService compatibilityService = new ProtocolCoreCompatibilityService(coreRegistry);

        _portAllocator = new SafePortAllocator();

        HealthTargetProvider targetProvider = new HealthTargetProvider();

        BaselineNetworkChecker baselineNetworkChecker = new BaselineNetworkChecker();

        _probeExecutor = new NodeProbeExecutor(coreRegistry, compatibilityService, _packageManager, _portAllocator, targetProvider);

        _aggregator = new HealthAggregator();

        _scoringEngine = new NodeScoringEngine();

        _healthEngine = new NodeHealthEngine(baselineNetworkChecker, _probeExecutor, _aggregator, _scoringEngine, _healthRepo);

        _healthEngine.ProgressChanged += OnHealthProgressChanged;

        _healthEngine.NodeTested += OnNodeTested;

        CoreSelectionEngine coreSelectionEngine = new CoreSelectionEngine(coreRegistry, compatibilityService);

        AutoNodeSelector nodeSelector = new AutoNodeSelector(compatibilityService, coreSelectionEngine);

        _systemProxyManager = new SystemProxyManager();

        SystemProxyModeController modeController = new SystemProxyModeController(_systemProxyManager);

        ActiveConnectionMonitor connectionMonitor = new ActiveConnectionMonitor();

        SqliteActiveConnectionEventRepository eventRepo = new SqliteActiveConnectionEventRepository(_bootstrap);

        _routingRepo = new SqliteRoutingRepository(_bootstrap, new CuratedServiceStore());

        _routingDecisionEngine = new RoutingDecisionEngine();

        SqliteAutomationRepository sqliteAutomationRepository = new SqliteAutomationRepository(_bootstrap);

        SqliteQuarantineRepository sqliteQuarantineRepository = new SqliteQuarantineRepository(_bootstrap);

        NodeQuarantineService quarantineService = (NodeQuarantineService)(_quarantineService = new NodeQuarantineService(sqliteQuarantineRepository, NullLogger<NodeQuarantineService>.Instance));

        SqliteHousekeepingDatabase housekeepingDb = new SqliteHousekeepingDatabase(_bootstrap);

        _desiredStateService = new SqliteDesiredStateRepository(_bootstrap);

        _housekeepingService = new HousekeepingService(housekeepingDb, sqliteAutomationRepository, _desiredStateService, sqliteQuarantineRepository, NullLogger<HousekeepingService>.Instance);

        _automationCoordinator = new AutomationCoordinator(sqliteAutomationRepository, sqliteAutomationRepository, _housekeepingService, _healthEngine, _repository, quarantineService, baselineNetworkChecker, NullLogger<AutomationCoordinator>.Instance);

        _subscriptionScheduler = new SubscriptionScheduler(_repository, _syncService);

        _startupManager = new WindowsStartupManager();

        WindowsPrivacyLockService privacyLockService = new WindowsPrivacyLockService();

        DnsLeakGuard dnsLeakGuard = new DnsLeakGuard();

        _connectionCoordinator = new ConnectionCoordinator(_repository, _healthRepo, nodeSelector, coreRegistry, _packageManager, _portAllocator, baselineNetworkChecker, modeController, connectionMonitor, eventRepo, _healthEngine, _routingRepo, _desiredStateService, null, null, dnsLeakGuard, privacyLockService);

        _connectionCoordinator.StateChanged += OnConnectionStateChanged;

        _connectionCoordinator.ActiveNodeHealthChanged += OnActiveNodeHealthChanged;

        _connectionCoordinator.NodeDeadDetected += OnNodeDeadDetected;

        _trafficTelemetryProvider = new TrafficTelemetryProvider();

        _appLifecycleCoordinator = new AppLifecycleCoordinator(_systemProxyManager, _desiredStateService, _connectionCoordinator, baselineNetworkChecker, _startupManager);

        TorRuntimeManager torManager = new TorRuntimeManager();

        TorRuntimeInfo torRuntimeInfo = torManager.GetRuntimeInfo();
        PrivateRouteTorDataDir = torRuntimeInfo.DataDirectory ?? @"%LocalAppData%\GXBRIEL_VPN\tor";
        PrivateRouteTorVersionText = torRuntimeInfo.IsAvailable && !string.IsNullOrWhiteSpace(torRuntimeInfo.Version)
            ? $"Tor Expert Bundle {torRuntimeInfo.Version}"
            : "Tor runtime не найден";

        PrivateRouteCompatibilityEvaluator compatibilityEvaluator = new PrivateRouteCompatibilityEvaluator();

        PrivateRouteConfigBuilder configBuilder = new PrivateRouteConfigBuilder();

        PrivateRouteHealthService healthService = new PrivateRouteHealthService();

        PrivateRouteOptions options = new PrivateRouteOptions();

        WindowsJobObjectFactory jobObjectFactory = new WindowsJobObjectFactory();

        _privateRouteOrchestrator = new PrivateRouteOrchestrator(_repository, compatibilityEvaluator, configBuilder, torManager, privacyLockService, healthService, dnsLeakGuard, _packageManager, _portAllocator, _systemProxyManager, jobObjectFactory, options, NullLogger<PrivateRouteOrchestrator>.Instance, _healthRepo);

        _privateRouteOrchestrator.StateChanged += OnPrivateRouteStateChanged;

    }



    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _disposeCts.Cancel(); } catch { }
        _disposeCts.Dispose();

        _searchFilterDebounceCts?.Cancel();
        _searchFilterDebounceCts?.Dispose();
        _searchFilterDebounceCts = null;

        _savePrefsDebounceCts?.Cancel();
        _savePrefsDebounceCts?.Dispose();
        _savePrefsDebounceCts = null;

        _connectionAttemptCts?.Cancel();
        _connectionAttemptCts?.Dispose();
        _connectionAttemptCts = null;

        _toastDismissTimer?.Stop();
        _toastDismissTimer = null;

        _durationTimer?.Stop();
        _durationTimer = null;
        _periodicHealthTimer?.Stop();
        _periodicHealthTimer = null;
        StopTrafficGraphAnimation();

        _testCts?.Cancel();
        _testCts?.Dispose();
        _testCts = null;

        if (_syncCompletedHandler != null)
        {
            if (_syncService is SubscriptionSyncService concreteSyncService)
            {
                concreteSyncService.SyncCompleted -= _syncCompletedHandler;
            }
            _syncCompletedHandler = null;
        }

        _healthEngine.ProgressChanged -= OnHealthProgressChanged;
        _healthEngine.NodeTested -= OnNodeTested;

        if (!_shutdownCompleted)
        {
            try
            {
                Task.Run(async () =>
                {
                    if (_subscriptionScheduler != null) await _subscriptionScheduler.StopAsync().ConfigureAwait(false);
                    if (_privateRouteOrchestrator != null) await _privateRouteOrchestrator.StopAsync().ConfigureAwait(false);
                    if (_connectionCoordinator != null) await _connectionCoordinator.DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
                }).Wait(2500);
            }
            catch { }
        }

        (_subscriptionScheduler as IDisposable)?.Dispose();
        (_appLifecycleCoordinator as IDisposable)?.Dispose();
        (_automationCoordinator as IDisposable)?.Dispose();
        (_trafficTelemetryProvider as IDisposable)?.Dispose();
        _httpClient.Dispose();

        if (_privateRouteOrchestrator != null)
        {
            _privateRouteOrchestrator.StateChanged -= OnPrivateRouteStateChanged;
            try
            {
                Task.Run(async () => await _privateRouteOrchestrator.DisposeAsync().AsTask().ConfigureAwait(false)).Wait(1000);
            }
            catch { }
        }

        if (_connectionCoordinator != null)
        {
            _connectionCoordinator.StateChanged -= OnConnectionStateChanged;
            _connectionCoordinator.ActiveNodeHealthChanged -= OnActiveNodeHealthChanged;
            _connectionCoordinator.NodeDeadDetected -= OnNodeDeadDetected;
            _connectionCoordinator.Dispose();
        }
    }



    private string? GetActiveLocalProxyEndpoint()

    {

        if (_connectionCoordinator == null)

        {

            return null;

        }



        ActiveConnectionStatus currentStatus = _connectionCoordinator.CurrentStatus;

        if (currentStatus.State != ConnectionState.Connected)

        {

            return null;

        }



        if (currentStatus.LocalHttpPort > 0)

        {

            return $"http://127.0.0.1:{currentStatus.LocalHttpPort}";

        }



        if (currentStatus.LocalSocksPort > 0)

        {

            return $"socks5://127.0.0.1:{currentStatus.LocalSocksPort}";

        }



        return null;

    }



    public bool SaveCurrentPreferences()

    {

        if (_isLoadingPreferences)

        {

            return true;

        }



        try

        {

            CurrentPreferences.AutoPurgeDeadOnTest = AutoPurgeDeadOnTest;

            CurrentPreferences.SelectedAutomationPreset = SelectedAutomationPreset;

            CurrentPreferences.AutoSelectEnabled = AutoSelectEnabled;

            CurrentPreferences.AutoFailoverEnabled = AutoFailoverEnabled;

            CurrentPreferences.AutoCountryCode = SelectedCountryCode ?? "";

            CurrentPreferences.BackgroundHealthEnabled = BackgroundHealthEnabled;

            CurrentPreferences.TestNewNodesAfterUpdate = TestNewNodesAfterUpdate;

            CurrentPreferences.ExcludeDeadFromAuto = ExcludeDeadFromAuto;

            CurrentPreferences.HousekeepingEnabled = HousekeepingEnabled;

            CurrentPreferences.CloseToTray = CloseToTray;

            CurrentPreferences.StartMinimized = StartMinimized;

            CurrentPreferences.NotificationsEnabled = NotificationsEnabled;

            CurrentPreferences.InterfaceScalePercent = InterfaceScalePercent;

            CurrentPreferences.MixedConcurrency = MixedConcurrency;

            CurrentPreferences.SpeedTestUrl = SpeedTestUrl;

            CurrentPreferences.RealDelayUrl = RealDelayUrl;

            CurrentPreferences.DirectDnsText = DirectDnsText;

            CurrentPreferences.ProxyDnsText = ProxyDnsText;

            CurrentPreferences.IsPrivateRouteMode = IsPrivateRouteMode;

            CurrentPreferences.PrivateRouteAllowLan = PrivateRouteAllowLan;

            CurrentPreferences.KillSwitchEnabled = KillSwitchEnabled;

            CurrentPreferences.ConnectionMode = ConnectionMode;

            CurrentPreferences.IsGroupingByCountry = IsGroupingByCountry;

            CurrentPreferences.CurrentSortColumn = CurrentSortColumn;

            CurrentPreferences.CurrentSortDirection = CurrentSortDirection;

            if (!UserPreferencesManager.TrySave(CurrentPreferences))
            {
                ReportSettingsSaveFailure();
                return false;
            }
            SettingsSaveStatusText = "Сохранено в " + DateTime.Now.ToString("HH:mm:ss");
            return true;

        }

        catch
        {
            ReportSettingsSaveFailure();
            return false;
        }

    }



    private async Task SyncAutomationSettingsAsync()

    {

        if (_isLoadingPreferences)

        {

            return;

        }



        try

        {

            AutomationSettings currentSettings = _automationCoordinator.GetCurrentSettings();

            currentSettings.AutoSelectEnabled = AutoSelectEnabled;

            currentSettings.AutoFailoverEnabled = AutoFailoverEnabled;

            currentSettings.BackgroundHealthEnabled = BackgroundHealthEnabled;

            currentSettings.ExcludeDeadFromAuto = ExcludeDeadFromAuto;

            await _automationCoordinator.UpdateSettingsAsync(currentSettings);
            _connectionCoordinator.ConfigureAutomationPolicy(_automationCoordinator.GetCurrentPolicy(), ExcludeDeadFromAuto);

        }

        catch

        {

        }

    }



    private async Task SyncDesiredStartupSettingsAsync()

    {

        if (_isLoadingPreferences)

        {

            return;

        }



        try

        {

            DesiredState desiredState = await _desiredStateService.GetDesiredStateAsync();

            desiredState.StartWithWindows = StartWithWindows;

            desiredState.StartMinimizedToTray = StartMinimized;

            desiredState.UpdatedAt = DateTime.UtcNow;

            await _desiredStateService.SaveDesiredStateAsync(desiredState);

        }

        catch

        {

        }

    }



    private void ApplyStartupPreference()

    {

        try

        {

            if (StartWithWindows)

            {

                _startupManager.EnableStartup(StartMinimized);

                StatusMessage = (StartMinimized ? "Автозапуск с Windows включен, старт будет в трее." : "Автозапуск с Windows включен.");

            }

            else

            {

                _startupManager.DisableStartup();

                StatusMessage = "Автозапуск с Windows выключен.";

            }

        }

        catch (Exception ex)

        {

            StatusMessage = "Ошибка автозапуска: " + ex.Message;

        }

    }



    public Task InitializeAsync(bool isSilentLaunch = false)
    {
        return _initializationTask ??= InitializeCoreAsync(isSilentLaunch);
    }

    private async Task InitializeCoreAsync(bool isSilentLaunch)
    {
        try
        {
            _isLoadingPreferences = true;

            CurrentPreferences = UserPreferencesManager.Load();

            AutoPurgeDeadOnTest = CurrentPreferences.AutoPurgeDeadOnTest;

            SelectedAutomationPreset = CurrentPreferences.SelectedAutomationPreset;

            AutoSelectEnabled = CurrentPreferences.AutoSelectEnabled;

            AutoFailoverEnabled = CurrentPreferences.AutoFailoverEnabled;

            _connectionCoordinator.SetAutoFailoverEnabled(AutoFailoverEnabled);

            string text = CurrentPreferences.AutoCountryCode ?? "";

            if (!string.IsNullOrEmpty(text))
            {
                CountryChoices.Add(CreateCountryChoice(text));
            }

            SelectedCountryCode = text;

            _connectionCoordinator.SetCountryFilter(text);

            BackgroundHealthEnabled = CurrentPreferences.BackgroundHealthEnabled;

            TestNewNodesAfterUpdate = CurrentPreferences.TestNewNodesAfterUpdate;

            ExcludeDeadFromAuto = CurrentPreferences.ExcludeDeadFromAuto;

            HousekeepingEnabled = CurrentPreferences.HousekeepingEnabled;

            CloseToTray = CurrentPreferences.CloseToTray;

            StartMinimized = CurrentPreferences.StartMinimized;

            NotificationsEnabled = CurrentPreferences.NotificationsEnabled;

            InterfaceScalePercent = (InterfaceScaleOptions.Contains(CurrentPreferences.InterfaceScalePercent) ? CurrentPreferences.InterfaceScalePercent : 100);

            MixedConcurrency = ((MixedConcurrencyOptions.Contains(CurrentPreferences.MixedConcurrency) && CurrentPreferences.MixedConcurrency > 0) ? CurrentPreferences.MixedConcurrency : 10);

            if (!string.IsNullOrWhiteSpace(CurrentPreferences.SpeedTestUrl))
            {
                SpeedTestUrl = MeasurementPresentation.NormalizeSpeedUrl(CurrentPreferences.SpeedTestUrl);
            }

            if (!string.IsNullOrWhiteSpace(CurrentPreferences.RealDelayUrl))
            {
                RealDelayUrl = CurrentPreferences.RealDelayUrl;
            }

            if (!string.IsNullOrWhiteSpace(CurrentPreferences.DirectDnsText))
            {
                DirectDnsText = CurrentPreferences.DirectDnsText;
            }

            if (!string.IsNullOrWhiteSpace(CurrentPreferences.ProxyDnsText))
            {
                ProxyDnsText = CurrentPreferences.ProxyDnsText;
            }

            IsPrivateRouteMode = CurrentPreferences.IsPrivateRouteMode;

            PrivateRouteAllowLan = CurrentPreferences.PrivateRouteAllowLan;

            _privateRouteOrchestrator?.SetAllowLan(PrivateRouteAllowLan);

            _privateRouteOrchestrator?.SetCountryFilter(SelectedCountryCode);

            KillSwitchEnabled = CurrentPreferences.KillSwitchEnabled;

            _connectionCoordinator.SetKillSwitchEnabled(KillSwitchEnabled);

            ConnectionMode = CurrentPreferences.ConnectionMode;

            ConnectionModeText = ((ConnectionMode == ConnectionMode.Tun) ? "TUN-адаптер (Wintun / Полный перехват на уровне L3)" : "Системный прокси (WinINet / Без прав администратора)");

            if (ConnectionMode == ConnectionMode.Tun)
            {
                _connectionCoordinator.SetConnectionModeController(new WindowsTunModeController());
            }

            IsGroupingByCountry = CurrentPreferences.IsGroupingByCountry;

            CurrentSortColumn = (string.IsNullOrWhiteSpace(CurrentPreferences.CurrentSortColumn) ? "Default" : CurrentPreferences.CurrentSortColumn);

            CurrentSortDirection = (string.IsNullOrWhiteSpace(CurrentPreferences.CurrentSortDirection) ? "Ascending" : CurrentPreferences.CurrentSortDirection);
        }
        catch
        {
        }
        finally
        {
            _isLoadingPreferences = false;
        }

        try
        {
            await _bootstrap.InitializeAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = "Ошибка инициализации базы данных: " + ex.Message;
        }

        try
        {
            await _packageManager.InitializeAsync();
        }
        catch
        {
        }

        try
        {
            RoutingProfile routingProfile = await _routingRepo.GetDefaultProfileAsync();
            ActiveRoutingPreset = routingProfile.Name;
            await ReloadCustomDomainRulesAsync(routingProfile.Id);
            ReloadProfileApplications(routingProfile);
        }
        catch
        {
        }
        RefreshGeoResourcesStatus();

        try
        {
            _isLoadingPreferences = true;
            StartWithWindows = _startupManager.IsStartupEnabled();
        }
        finally
        {
            _isLoadingPreferences = false;
        }

        try
        {
            await _automationCoordinator.InitializeAsync();
            _connectionCoordinator.ConfigureAutomationPolicy(_automationCoordinator.GetCurrentPolicy(), ExcludeDeadFromAuto);
            StartPeriodicHealthTimer();
            await _subscriptionScheduler.StartAsync();
        }
        catch
        {
        }

        try
        {
            await EnsureDefaultSubscriptionsSeededAsync();
            await ReloadSubscriptionsAsync();
            await ReloadNodesAsync();
            ApplyGrouping();
            await ReloadCoresAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = "Ошибка загрузки каталога серверов: " + ex.Message;
        }

        try
        {
            await _appLifecycleCoordinator.InitializeOnStartupAsync(isSilentLaunch);
        }
        catch
        {
        }
    }

    [RelayCommand]

    private Task OpenServerPicker() => Navigate("Servers");



    [RelayCommand]

    private async Task Navigate(string screen)

    {

        if (!string.IsNullOrWhiteSpace(screen))

        {

            CurrentScreen = screen;

            CloseAllModals();

            if (screen == "Subscriptions")

            {

                await ReloadSubscriptionsAsync();

            }

        }

    }



    [RelayCommand]

    private void SelectSettingsSection(string section)

    {

        if (!string.IsNullOrWhiteSpace(section))

        {

            SelectedSettingsSection = section;

        }

    }



    private void OnConnectionStateChanged(ActiveConnectionStatus status)

    {

        if (IsPrivateRouteMode)

        {

            return;

        }



        DispatchToUi(() =>

        {

            OnConnectionStateChangedForNotifications(status);
            UpdateDashboardConnection(status);

            IsKillSwitchActive = status.KillSwitchActive;

            IsConnected = status.State == ConnectionState.Connected || status.State == ConnectionState.Degraded;

            ConnectionState state = status.State;

            bool isConnecting = (((uint)(state - 2) <= 1u || state == ConnectionState.FailingOver || state == ConnectionState.Verifying) ? true : false);

            IsConnecting = isConnecting;

            string connectionStateText = status.State switch

            {

                ConnectionState.Connected => "Подключено",

                ConnectionState.Degraded => "Нестабильно",

                ConnectionState.Connecting => "Подключение...",

                ConnectionState.Verifying => "Проверка соединения...",

                ConnectionState.SelectingCandidate => "Выбор сервера...",

                ConnectionState.FailingOver => "Переключение...",

                ConnectionState.Stopping => "Отключение...",

                ConnectionState.WaitingForNetwork => "Ожидание сети",

                ConnectionState.Error => status.KillSwitchActive ? "Заблокировано (Kill Switch)" : "Ошибка",

                _ => "Отключено",

            };

            ConnectionStateText = connectionStateText;

            ConnectionDetailsText = status.StatusDetails ?? string.Empty;

            switch (status.State)

            {

                case ConnectionState.WaitingForNetwork:

                case ConnectionState.SelectingCandidate:

                case ConnectionState.Connecting:

                case ConnectionState.Connected:

                case ConnectionState.FailingOver:

                case ConnectionState.Error:

                case ConnectionState.Verifying:

                    isConnecting = true;

                    break;

                default:

                    isConnecting = false;

                    break;

            }



            if (isConnecting)

            {

                StatusMessage = ((!string.IsNullOrWhiteSpace(status.StatusDetails)) ? status.StatusDetails : ConnectionStateText);

            }



            if (IsConnected)

            {

                if (status.ActiveNode != null)

                {

                    ActiveNodeSummary = $"{status.ActiveNode.DisplayName} ({status.ActiveNode.Protocol})";

                    ActiveProtocolText = status.ActiveNode.Protocol.ToString().ToUpperInvariant();

                    ActiveLocationText = status.ActiveNode.Remark;

                    string text = ((status.CurrentLatencyMs > 0) ? $" · {status.CurrentLatencyMs} ms" : string.Empty);

                    string text2 = CountryFlagResolver.CleanDisplayName(status.ActiveNode.DisplayName);

                    SelectedServerLocationText = text2 + text;

                    string text3 = CountryFlagResolver.ResolveCountryCode(status.ActiveNode.DisplayName, status.ActiveNode.Address);

                    ActiveServerFlagIconSource = "/GXBRIEL_VPN;component/Assets/Flags/" + text3 + ".png";

                    HasActiveServerFlag = true;

                }

                else

                {

                    SelectedServerLocationText = "AUTO · Подключено";

                    ActiveServerFlagIconSource = "/GXBRIEL_VPN;component/Assets/Flags/GX.png";

                    HasActiveServerFlag = false;

                }



                if (status.CurrentLatencyMs > 0)

                {

                    ActiveLatencyText = $"{status.CurrentLatencyMs} ms";

                }



                ActivePortText = $"{status.LocalSocksPort} (SOCKS5) / {status.LocalHttpPort} (HTTP)";

                ActiveCoreText = ((!string.IsNullOrEmpty(status.ActiveCoreId)) ? (status.ActiveCoreId + " Core") : "Xray Core");

                EnsureTrafficTimerStarted(() =>

                {

                    ActiveConnectionStatus currentStatus = _connectionCoordinator.CurrentStatus;

                    return _trafficTelemetryProvider.GetLiveTrafficSnapshotAsync(currentStatus.ActiveCoreId, currentStatus.LocalHttpPort, currentStatus.LocalSocksPort, currentStatus.ActiveBinaryPath);

                });

            }

            else if (status.State is ConnectionState.Disconnected or ConnectionState.Stopping or ConnectionState.Error)
            {
                StopTrafficTimer(resetActiveServer: true);
                ActiveLatencyText = "—";
            }
            else
            {
                // Transient state (Verifying / FailingOver / SelectingCandidate): keep session duration & totals intact
                ActiveLatencyText = "—";
            }



            UpdateNodesActiveState(status.ActiveNode?.Id, IsConnected);

        });

    }



    private void UpdateNodesActiveState(string? activeNodeId, bool isConnected)

    {

        foreach (ProxyNodeItemViewModel node in Nodes)

        {

            node.IsActive = isConnected && !string.IsNullOrEmpty(activeNodeId) && node.Id == activeNodeId;

        }

    }



    private void EnsureTrafficTimerStarted(Func<Task<TrafficSnapshot>> snapshotFactory)
    {
        if (_durationTimer != null || _trafficTelemetryProvider == null) return;
        _connectedAt = DateTime.UtcNow;
        _trafficTelemetryProvider.ResetSession();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TrafficPollInterval };
        _durationTimer = timer;
        timer.Tick += async (_, _) => await PollTrafficAsync(timer, snapshotFactory);
        timer.Start();
    }

    private async Task PollTrafficAsync(DispatcherTimer timer, Func<Task<TrafficSnapshot>> snapshotFactory)
    {
        if (_trafficPollInProgress || _durationTimer != timer || IsWindowSuspended || _disposed) return;
        _trafficPollInProgress = true;
        try
        {
            ConnectionDurationText = (DateTime.UtcNow - _connectedAt).ToString("hh\\:mm\\:ss");
            var snapshot = await snapshotFactory();
            // A previous session must not repopulate the dashboard after disconnect/reconnect.
            if (_durationTimer != timer || IsWindowSuspended || _disposed) return;
            TrafficDownText = FormatTrafficSpeed(snapshot.DownlinkBytesPerSec);
            TrafficUpText = FormatTrafficSpeed(snapshot.UplinkBytesPerSec);
            SessionDownloadedText = FormatTrafficBytes(snapshot.SessionBytesDownloaded);
            SessionUploadedText = FormatTrafficBytes(snapshot.SessionBytesUploaded);
            SessionTotalBytesText = FormatTrafficBytes(snapshot.SessionBytesDownloaded + snapshot.SessionBytesUploaded);
            UpdateTrafficGraph(snapshot.DownlinkBytesPerSec, snapshot.UplinkBytesPerSec);
        }
        catch
        {
            // Telemetry is optional; a failed sample must not affect the tunnel.
        }
        finally { _trafficPollInProgress = false; }
    }


    private void StopTrafficTimer(bool resetActiveServer)

    {

        _durationTimer?.Stop();

        _durationTimer = null;

        _trafficTelemetryProvider?.ResetSession();

        TrafficDownText = "0.0 КБ/с";

        TrafficUpText = "0.0 КБ/с";

        SessionDownloadedText = "0 Б";

        SessionUploadedText = "0 Б";

        SessionTotalBytesText = "0 Б";

        ConnectionDurationText = "00:00:00";

        if (resetActiveServer)

        {

            SelectedServerLocationText = "AUTO · Рекомендуемый сервер";

            ActiveServerFlagIconSource = "/GXBRIEL_VPN;component/Assets/Flags/GX.png";

            HasActiveServerFlag = false;

        }



        ResetTrafficGraph();

    }



    private void UpdateTrafficGraph(double downBytesPerSec, double upBytesPerSec)

    {

        _trafficSampleTimes.Enqueue(DateTime.UtcNow);
        while (_trafficSampleTimes.Count > GraphHistoryCapacity) _trafficSampleTimes.Dequeue();
        _downlinkHistory.Enqueue(downBytesPerSec);

        while (_downlinkHistory.Count > GraphHistoryCapacity)

        {

            _downlinkHistory.Dequeue();

        }



        _uplinkHistory.Enqueue(upBytesPerSec);

        while (_uplinkHistory.Count > GraphHistoryCapacity)

        {

            _uplinkHistory.Dequeue();

        }



        if (downBytesPerSec > _peakBytesPerSec)

        {

            _peakBytesPerSec = downBytesPerSec;

            TrafficPeakSpeedText = FormatTrafficSpeed(_peakBytesPerSec);

        }



        RenderTrafficGraph();

    }



    private void RenderTrafficGraph()
    {
        if (IsWindowSuspended || !IsTrafficGraphVisible || CurrentScreen != "Home") return;
        var down = _downlinkHistory.ToArray();
        var up = _uplinkHistory.ToArray();
        var times = _trafficSampleTimes.ToArray();
        if (down.Length < 2 || up.Length != down.Length || times.Length != down.Length) return;

        var maximum = Math.Max(1024, Math.Max(down.Max(), up.Max()));
        var unit = maximum >= 1048576 ? 1048576.0 : 1024.0;
        GraphMaximumBytesPerSecond = Math.Ceiling(maximum / unit) * unit;
        var elapsed = Math.Max(0.001, (times[^1] - times[0]).TotalSeconds);
        GraphHistoryStartText = $"−{elapsed:0} с";
        GraphHistoryMiddleText = $"−{elapsed / 2:0} с";
        var downPoints = new Point[down.Length];
        var upPoints = new Point[up.Length];
        for (var i = 0; i < down.Length; i++)
        {
            var x = Math.Clamp((times[i] - times[0]).TotalSeconds / elapsed, 0, 1) * 900;
            downPoints[i] = new Point(x, 118 - Math.Clamp(down[i] / GraphMaximumBytesPerSecond, 0, 1) * 118);
            upPoints[i] = new Point(x, 118 - Math.Clamp(up[i] / GraphMaximumBytesPerSecond, 0, 1) * 118);
        }
        var downLine = new PointCollection();
        var upLine = new PointCollection();
        AddSplinePoints(downLine, downPoints);
        AddSplinePoints(upLine, upPoints);
        var area = new PointCollection { new Point(0, 118) };
        foreach (var point in downLine) area.Add(point);
        area.Add(new Point(900, 118));
        area.Freeze();
        downLine.Freeze();
        upLine.Freeze();
        PresentTrafficGraph(downLine, upLine, area);
    }



    private static void AddSplinePoints(PointCollection target, Point[] controlPoints, int subdivisions = 2)

    {

        if (controlPoints.Length == 0)

        {

            return;

        }



        if (controlPoints.Length < 3)

        {

            for (int i = 0; i < controlPoints.Length; i++)

            {

                target.Add(controlPoints[i]);

            }



            return;

        }



        target.Add(controlPoints[0]);

        for (int j = 0; j < controlPoints.Length - 1; j++)

        {

            Point point = ((j > 0) ? controlPoints[j - 1] : controlPoints[j]);

            Point point2 = controlPoints[j];

            Point point3 = controlPoints[j + 1];

            Point point4 = ((j + 2 < controlPoints.Length) ? controlPoints[j + 2] : point3);

            for (int k = 1; k <= subdivisions; k++)

            {

                double num = (double)k / (double)subdivisions;

                double num2 = num * num;

                double num3 = num2 * num;

                double x = 0.5 * (2.0 * point2.X + (0.0 - point.X + point3.X) * num + (2.0 * point.X - 5.0 * point2.X + 4.0 * point3.X - point4.X) * num2 + (0.0 - point.X + 3.0 * point2.X - 3.0 * point3.X + point4.X) * num3);

                double value = 0.5 * (2.0 * point2.Y + (0.0 - point.Y + point3.Y) * num + (2.0 * point.Y - 5.0 * point2.Y + 4.0 * point3.Y - point4.Y) * num2 + (0.0 - point.Y + 3.0 * point2.Y - 3.0 * point3.Y + point4.Y) * num3);

                target.Add(new Point(x, Math.Clamp(value, Math.Min(point2.Y, point3.Y), Math.Max(point2.Y, point3.Y))));

            }

        }

    }



    private void ResetTrafficGraph()

    {
        StopTrafficGraphAnimation();

        _trafficSampleTimes.Clear();
        GraphMaximumBytesPerSecond = 1024;
        GraphHistoryStartText = "Начало";
        GraphHistoryMiddleText = "";
        _downlinkHistory.Clear();

        _uplinkHistory.Clear();

        _peakBytesPerSec = 0.0;

        TrafficPeakSpeedText = "0 Б/с";

        TrafficDownGraphPoints = new PointCollection();

        TrafficDownLinePoints = new PointCollection();

        TrafficUpLinePoints = new PointCollection();

    }



    private static string FormatTrafficBytes(long bytes)

    {

        if (bytes >= 1024)

        {

            if (bytes >= 1048576)

            {

                if (bytes >= 1073741824)

                {

                    return $"{(double)bytes / 1073741824.0:F2} ГБ";

                }



                return $"{(double)bytes / 1048576.0:F1} МБ";

            }



            return $"{(double)bytes / 1024.0:F1} КБ";

        }



        return $"{bytes} Б";

    }



    private static string FormatTrafficSpeed(double bytesPerSec)

    {

        if (!(bytesPerSec < 1024.0))

        {

            if (!(bytesPerSec < 1048576.0))

            {

                return $"{bytesPerSec / 1048576.0:F1} МБ/с";

            }



            return $"{bytesPerSec / 1024.0:F1} КБ/с";

        }



        return $"{bytesPerSec:F0} Б/с";

    }



    [RelayCommand(CanExecute = nameof(CanToggleConnection))]

    private Task ToggleConnectionAsync() => RunConnectionActionAsync(startOnly: false);

    private async Task RunConnectionActionAsync(bool startOnly)

    {

        if (IsBusy || (startOnly ? IsAnyTestingRunning : !CanToggleConnection()))

        {

            return;

        }



        var stopping = !startOnly && (IsConnected || IsConnecting || IsKillSwitchActive || (IsPrivateRouteMode && (IsPrivateRouteBlocked || PrivateRoutePrivacyLockActive)));
        var privateRoute = IsPrivateRouteMode;
        using var attemptCts = new CancellationTokenSource();
        IsBusy = true;
        _connectionAttemptCts = stopping ? null : attemptCts;
        IsConnectionCancellationRequested = false;
        IsConnectionStartPending = !stopping;
        IsConnectionStopping = stopping;

        try

        {

            if (stopping)

            {

                if (IsPrivateRouteMode)

                {

                    StatusMessage = "Отмена / остановка Private Route...";

                    await _privateRouteOrchestrator.StopAsync();

                    StatusMessage = "Private Route отключён. Прямое подключение к сети.";

                }

                else

                {

                    StatusMessage = "Отмена / отключение от VPN...";

                    await _connectionCoordinator.DisconnectAsync();

                    IsKillSwitchActive = false;

                    StatusMessage = "VPN отключён. Прямое подключение к сети.";

                }

            }

            else if (privateRoute)

            {

                StatusMessage = "Запуск Private Route (Tor over VPN)...";

                _privateRouteOrchestrator.SetCountryFilter(SelectedCountryCode);
                string entryNodeId = SelectedNode?.Id;

                await _privateRouteOrchestrator.StartAsync(entryNodeId, attemptCts.Token);
                attemptCts.Token.ThrowIfCancellationRequested();

            }

            else

            {

                StatusMessage = "Подключение к лучшему серверу (AUTO)...";

                _connectionCoordinator.SetCountryFilter(SelectedCountryCode);

                var connected = await _connectionCoordinator.ConnectAutoAsync(ct: attemptCts.Token);
                attemptCts.Token.ThrowIfCancellationRequested();
                if (connected)

                {

                    StatusMessage = _connectionCoordinator.CurrentStatus.StatusDetails ?? "Проверяем соединение...";

                }

                else

                {

                    StatusMessage = _connectionCoordinator.CurrentStatus.StatusDetails ?? "Нет доступных серверов в выбранной стране.";

                }

            }

        }

        catch (OperationCanceledException) when (attemptCts.IsCancellationRequested)
        {
            // Wait for startup to unwind before restoring routing. A late successful
            // start must not leave a live connection after the user pressed Cancel.
            try
            {
                await StopConnectionForModeAsync(privateRoute);
                StatusMessage = "Подключение отменено.";
            }
            catch (Exception ex)
            {
                StatusMessage = "Не удалось завершить отмену подключения: " + ex.Message;
            }
        }
        catch (Exception ex)

        {

            StatusMessage = "Ошибка подключения: " + ex.Message;

        }

        finally

        {

            _connectionAttemptCts = null;
            IsConnectionStartPending = false;
            IsConnectionCancellationRequested = false;
            IsConnectionStopping = false;
            IsBusy = false;

        }

    }



    [RelayCommand]

    private void ToggleConnectionDetails()

    {

        IsConnectionDetailsExpanded = !IsConnectionDetailsExpanded;

    }



    [RelayCommand]

    public async Task SelectRoutingPresetAsync(string preset)

    {

        try

        {

            IReadOnlyList<RoutingProfile> source = await _routingRepo.GetAllProfilesAsync();

            RoutingProfile targetProfile;

            if (!preset.Equals("Smart", StringComparison.OrdinalIgnoreCase) && !preset.Contains("Smart", StringComparison.OrdinalIgnoreCase))

            {

                if (!preset.Equals("Full", StringComparison.OrdinalIgnoreCase) && !preset.Contains("Full", StringComparison.OrdinalIgnoreCase))

                {

                    if (!preset.Equals("Apps", StringComparison.OrdinalIgnoreCase) && !preset.Contains("Apps", StringComparison.OrdinalIgnoreCase))

                    {

                        targetProfile = ((!preset.Equals("Advanced", StringComparison.OrdinalIgnoreCase) && !preset.Contains("Advanced", StringComparison.OrdinalIgnoreCase)) ? source.FirstOrDefault((RoutingProfile p) => p.Id == preset || p.Name.Equals(preset, StringComparison.OrdinalIgnoreCase)) : (source.FirstOrDefault((RoutingProfile p) => p.PresetType == RoutingPresetType.Advanced) ?? source.LastOrDefault()));

                    }

                    else

                    {

                        targetProfile = source.FirstOrDefault((RoutingProfile p) => p.PresetType == RoutingPresetType.SelectedApps);

                    }

                }

                else

                {

                    targetProfile = source.FirstOrDefault((RoutingProfile p) => p.PresetType == RoutingPresetType.FullVpn);

                }

            }

            else

            {

                targetProfile = source.FirstOrDefault((RoutingProfile p) => p.PresetType == RoutingPresetType.SmartRussia) ?? source.FirstOrDefault();

            }



            if (targetProfile != null)

            {

                if (targetProfile.PresetType == RoutingPresetType.SelectedApps && ConnectionMode != ConnectionMode.Tun)

                {

                    StatusMessage = "Для режима «Только приложения» сначала включите TUN в настройках подключения.";
                    ShowToast("Требуется режим TUN", StatusMessage, NotificationSeverity.Warning);

                    return;

                }

                await _routingRepo.SetDefaultProfileAsync(targetProfile.Id);

                ActiveRoutingPreset = targetProfile.Name;

                IsExplainResultVisible = false;

                await ReloadCustomDomainRulesAsync(targetProfile.Id);
                ReloadProfileApplications(targetProfile);

                await _connectionCoordinator.SetRoutingProfileAsync(targetProfile.Id);

                StatusMessage = "Выбран профиль маршрутизации: " + targetProfile.Name;

                ShowToast("Маршрутизация", $"Выбран профиль: {targetProfile.Name}", NotificationSeverity.Info);

            }

        }

        catch (Exception ex)

        {

            StatusMessage = "Ошибка выбора профиля: " + ex.Message;

        }

    }



    public void ApplyNodeFilters()

    {

        DispatchToUi(() =>

        {

            string text = SearchQuery?.Trim().ToLowerInvariant() ?? string.Empty;

            string text2 = SelectedFilterChip ?? "All";

            string text3 = SelectedCountryCode;

            if (string.IsNullOrWhiteSpace(text3) || text3.Contains("DisconnectedItem"))

            {

                text3 = "";

            }



            List<ProxyNodeItemViewModel> list = new List<ProxyNodeItemViewModel>();

            foreach (ProxyNodeItemViewModel n in Nodes)

            {

                bool flag;

                switch (text2)

                {

                    case "All":

                        flag = true;

                        break;

                    case "Healthy":

                        flag = n.Status == "Работает";

                        break;

                    case "Degraded":

                        flag = n.QualityStatus == "Нестабилен";

                        break;

                    case "Quarantined":

                        flag = IsDeadNodeStatus(n.Status);

                        break;

                    case "Favorites":

                        flag = n.IsFavorite;

                        break;

                    case "VLESS":

                        flag = n.Protocol.Contains("VLESS", StringComparison.OrdinalIgnoreCase);

                        break;

                    case "VMess":

                        flag = n.Protocol.Contains("VMESS", StringComparison.OrdinalIgnoreCase);

                        break;

                    case "Trojan":

                        flag = n.Protocol.Contains("TROJAN", StringComparison.OrdinalIgnoreCase);

                        break;

                    case "Shadowsocks":

                        flag = n.Protocol.Contains("SHADOWSOCKS", StringComparison.OrdinalIgnoreCase) || n.Protocol.Equals("SS", StringComparison.OrdinalIgnoreCase);

                        break;

                    case "Hy2":

                    case "Hysteria":

                    case "Hysteria2":

                        flag = n.Protocol.Contains("HYSTERIA", StringComparison.OrdinalIgnoreCase) || n.Protocol.Contains("HY2", StringComparison.OrdinalIgnoreCase);

                        break;

                    case "TUIC":

                        flag = n.Protocol.Contains("TUIC", StringComparison.OrdinalIgnoreCase);

                        break;

                    default:

                        flag = true;

                        break;

                }



                if (flag && (string.IsNullOrEmpty(text3) || NodeCountry.Matches(n.DomainNode, text3)))

                {

                    if (!string.IsNullOrEmpty(text))

                    {

                        string[] array = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

                        if (array.Length != 0 && !array.All((string t) =>

                        {

                            bool flag3;

                            switch (t)

                            {

                                case ":fav":

                                case "★":

                                case "избранное":

                                    flag3 = true;

                                    break;

                                default:

                                    flag3 = false;

                                    break;

                            }



                            if (flag3)

                            {

                                return n.IsFavorite;

                            }



                            switch (t)

                            {

                                case ":active":

                                case ":connected":

                                case "активный":

                                    flag3 = true;

                                    break;

                                default:

                                    flag3 = false;

                                    break;

                            }



                            if (flag3)

                            {

                                return n.IsActive;

                            }



                            return n.SearchIndex.Contains(t) || n.Status.Contains(t, StringComparison.OrdinalIgnoreCase);

                        }))

                        {

                            continue;

                        }

                    }



                    list.Add(n);

                }

            }



            IEnumerable<ProxyNodeItemViewModel> source = list;

            bool flag2 = string.Equals(CurrentSortDirection, "Descending", StringComparison.OrdinalIgnoreCase);

            switch (CurrentSortColumn)

            {

                case "Пинг":

                case "Latency":

                case "LatencyVal":

                    source = (flag2 ? (

                        from proxyNodeItemViewModel in source

                        orderby proxyNodeItemViewModel.IsActive descending, proxyNodeItemViewModel.IsFavorite descending, (proxyNodeItemViewModel.LatencyVal == int.MaxValue) ? 1 : 0, proxyNodeItemViewModel.LatencyVal descending

                        select proxyNodeItemViewModel).ThenBy((ProxyNodeItemViewModel proxyNodeItemViewModel) => proxyNodeItemViewModel.CleanDisplayName, StringComparer.OrdinalIgnoreCase) : (

                        from proxyNodeItemViewModel in source

                        orderby proxyNodeItemViewModel.IsActive descending, proxyNodeItemViewModel.IsFavorite descending, (proxyNodeItemViewModel.LatencyVal == int.MaxValue) ? 1 : 0, proxyNodeItemViewModel.LatencyVal

                        select proxyNodeItemViewModel).ThenBy((ProxyNodeItemViewModel proxyNodeItemViewModel) => proxyNodeItemViewModel.CleanDisplayName, StringComparer.OrdinalIgnoreCase));

                    break;

                case "SpeedVal":

                case "Скорость":

                case "Speed":

                    source = (flag2 ? (

                        from proxyNodeItemViewModel in source

                        orderby proxyNodeItemViewModel.IsActive descending, proxyNodeItemViewModel.IsFavorite descending, (proxyNodeItemViewModel.SpeedVal <= 0.0) ? 1 : 0, proxyNodeItemViewModel.SpeedVal descending, proxyNodeItemViewModel.LatencyVal

                        select proxyNodeItemViewModel) : (

                        from proxyNodeItemViewModel in source

                        orderby proxyNodeItemViewModel.IsActive descending, proxyNodeItemViewModel.IsFavorite descending, (proxyNodeItemViewModel.SpeedVal <= 0.0) ? 1 : 0, proxyNodeItemViewModel.SpeedVal, proxyNodeItemViewModel.LatencyVal

                        select proxyNodeItemViewModel));

                    break;

                case "Protocol":

                case "Тип":

                    source = (flag2 ? (

                        from proxyNodeItemViewModel in source

                        orderby proxyNodeItemViewModel.IsActive descending, proxyNodeItemViewModel.IsFavorite descending

                        select proxyNodeItemViewModel).ThenByDescending((ProxyNodeItemViewModel proxyNodeItemViewModel) => proxyNodeItemViewModel.Protocol, StringComparer.OrdinalIgnoreCase).ThenBy((ProxyNodeItemViewModel proxyNodeItemViewModel) => proxyNodeItemViewModel.LatencyVal) : (

                        from proxyNodeItemViewModel in source

                        orderby proxyNodeItemViewModel.IsActive descending, proxyNodeItemViewModel.IsFavorite descending

                        select proxyNodeItemViewModel).ThenBy((ProxyNodeItemViewModel proxyNodeItemViewModel) => proxyNodeItemViewModel.Protocol, StringComparer.OrdinalIgnoreCase).ThenBy((ProxyNodeItemViewModel proxyNodeItemViewModel) => proxyNodeItemViewModel.LatencyVal));

                    break;

                case "Name":

                case "CleanDisplayName":

                case "Сервер":

                    source = (flag2 ? (

                        from proxyNodeItemViewModel in source

                        orderby proxyNodeItemViewModel.IsActive descending, proxyNodeItemViewModel.IsFavorite descending

                        select proxyNodeItemViewModel).ThenByDescending((ProxyNodeItemViewModel proxyNodeItemViewModel) => proxyNodeItemViewModel.CleanDisplayName, StringComparer.OrdinalIgnoreCase).ThenBy((ProxyNodeItemViewModel proxyNodeItemViewModel) => proxyNodeItemViewModel.LatencyVal) : (

                        from proxyNodeItemViewModel in source

                        orderby proxyNodeItemViewModel.IsActive descending, proxyNodeItemViewModel.IsFavorite descending

                        select proxyNodeItemViewModel).ThenBy((ProxyNodeItemViewModel proxyNodeItemViewModel) => proxyNodeItemViewModel.CleanDisplayName, StringComparer.OrdinalIgnoreCase).ThenBy((ProxyNodeItemViewModel proxyNodeItemViewModel) => proxyNodeItemViewModel.LatencyVal));

                    break;

                default:

                    source = (

                        from proxyNodeItemViewModel in source

                        orderby proxyNodeItemViewModel.IsActive descending, proxyNodeItemViewModel.IsFavorite descending, proxyNodeItemViewModel.StatusRank, proxyNodeItemViewModel.LatencyVal, proxyNodeItemViewModel.LastTestedSortTicks descending

                        select proxyNodeItemViewModel).ThenBy((ProxyNodeItemViewModel proxyNodeItemViewModel) => proxyNodeItemViewModel.CleanDisplayName, StringComparer.OrdinalIgnoreCase);

                    break;

            }



            list = source.ToList();

            if (FilteredNodes.Count != list.Count || !FilteredNodes.SequenceEqual(list))

            {

            FilteredNodes.ReplaceAll(list);

            }



            HasNoFilteredNodes = FilteredNodes.Count == 0;

            UpdateServerListSummary();

            ApplyGrouping();

        });

    }



    public void ApplyGrouping()

    {

        DispatchToUi(() =>

        {

            try

            {

                ICollectionView defaultView = CollectionViewSource.GetDefaultView(FilteredNodes);

                if (defaultView == null)

                {

                    return;

                }



                // Grouping thousands of WPF rows can force a costly view rebuild and make the
                // first Servers navigation appear hung. Keep grouping for focused/smaller lists.
                bool shouldGroup = IsGroupingByCountry && FilteredNodes.Count <= 500;
                bool alreadyGrouped = defaultView.GroupDescriptions.Count == 1
                    && defaultView.GroupDescriptions[0] is PropertyGroupDescription pgd
                    && pgd.PropertyName == "CountryGroupHeader";
                bool alreadyUngrouped = defaultView.GroupDescriptions.Count == 0;
                if ((shouldGroup && alreadyGrouped) || (!shouldGroup && alreadyUngrouped))
                {
                    return;
                }

                using (defaultView.DeferRefresh())
                {
                    defaultView.GroupDescriptions.Clear();
                    if (shouldGroup)
                    {
                        defaultView.GroupDescriptions.Add(new PropertyGroupDescription("CountryGroupHeader"));
                    }
                }

            }

            catch

            {

            }

        });

    }



    [RelayCommand]

    public void SortServersBy(string column)

    {

        if (!string.IsNullOrWhiteSpace(column))

        {

            if (string.Equals(CurrentSortColumn, column, StringComparison.OrdinalIgnoreCase))

            {

                CurrentSortDirection = ((CurrentSortDirection == "Ascending") ? "Descending" : "Ascending");

            }

            else

            {

                CurrentSortColumn = column;

                CurrentSortDirection = ((column.Equals("Speed", StringComparison.OrdinalIgnoreCase) || column.Equals("SpeedVal", StringComparison.OrdinalIgnoreCase) || column.Equals("Скорость", StringComparison.OrdinalIgnoreCase)) ? "Descending" : "Ascending");

            }



            SaveCurrentPreferences();

            ApplyNodeFilters();

            StatusMessage = "Сортировка: " + GetSortDescription();

        }

    }



    private string GetSortDescription()

    {

        string text;

        switch (CurrentSortColumn)

        {

            case "Пинг":

            case "Latency":

            case "LatencyVal":

                text = "Пинг";

                break;

            case "SpeedVal":

            case "Скорость":

            case "Speed":

                text = "Скорость";

                break;

            case "Protocol":

            case "Тип":

                text = "Протокол";

                break;

            case "Name":

            case "CleanDisplayName":

            case "Сервер":

                text = "Имя";

                break;

            default:

                text = "По умолчанию (Качество)";

                break;

        }



        string text2 = text;

        string text3 = ((CurrentSortDirection == "Descending") ? "по убыванию" : "по возрастанию");

        return text2 + " (" + text3 + ")";

    }



    [RelayCommand]

    public void ResetSort()

    {

        CurrentSortColumn = "Default";

        CurrentSortDirection = "Ascending";

        SaveCurrentPreferences();

        ApplyNodeFilters();

        StatusMessage = "Сортировка сброшена к рекомендованной.";

    }



    [RelayCommand]

    public void ToggleGroupingByCountry()

    {

        IsGroupingByCountry = !IsGroupingByCountry;

    }



    [RelayCommand]

    public async Task SetConnectionModeAsync(string mode)

    {

        ConnectionMode targetMode = (mode.Equals("Tun", StringComparison.OrdinalIgnoreCase) ? ConnectionMode.Tun : ConnectionMode.SystemProxy);

        if (ConnectionMode == targetMode)

        {

            return;

        }



        if (targetMode != ConnectionMode.Tun && IsAppsRoutingActive)

        {

            StatusMessage = "Сначала выберите «Умный режим» или «Весь трафик»: режим приложений требует TUN.";
            ShowToast("Активен режим приложений", StatusMessage, NotificationSeverity.Warning);

            return;

        }



        if (targetMode == ConnectionMode.Tun && (!OperatingSystem.IsWindows() || !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)))

        {

            StatusMessage = "Для режима TUN требуются права администратора Windows.";
            ShowToast("Нужны права администратора", "Перезапустите GXBRIEL VPN от имени администратора для использования TUN-адаптера.", NotificationSeverity.Warning);

            return;

        }



        if (IsConnected || IsConnecting)

        {

            await _connectionCoordinator.DisconnectAsync();

        }



        ConnectionMode = targetMode;

        ConnectionModeText = ((targetMode == ConnectionMode.Tun) ? "TUN-адаптер (Wintun / Полный перехват на уровне L3)" : "Системный прокси (WinINet / Без прав администратора)");

        if (targetMode == ConnectionMode.Tun)

        {

            _connectionCoordinator.SetConnectionModeController(new WindowsTunModeController());

        }

        else

        {

            _connectionCoordinator.SetConnectionModeController(new SystemProxyModeController(_systemProxyManager));

        }



        SaveCurrentPreferences();

        StatusMessage = "Режим подключения изменён на: " + ((targetMode == ConnectionMode.Tun) ? "TUN" : "System Proxy");

    }



    private void UpdateServerListSummary()

    {

        string text = SelectedFilterChip ?? "All";

        string selectedCountryCode = SelectedCountryCode;

        string searchQuery = SearchQuery;

        string value = text switch

        {

            "All" => "все",

            "Healthy" => "рабочие",

            "Quarantined" => "недоступные",

            "Favorites" => "избранные",

            _ => text,

        };

        string value2 = (string.IsNullOrWhiteSpace(selectedCountryCode) ? string.Empty : (" · страна " + selectedCountryCode.ToUpperInvariant()));

        string value3 = (string.IsNullOrWhiteSpace(searchQuery) ? string.Empty : " · поиск");

        ServerListSummary = $"Показано {FilteredNodes.Count} из {Nodes.Count} · {value}{value2}{value3} · живых {HealthyNodesCount}, недоступных {QuarantinedNodesCount}";

    }



    [RelayCommand]

    private void ClearSearch()

    {

        SearchQuery = string.Empty;

    }



    [RelayCommand]

    public void ResetSearchFilter()

    {

        SearchQuery = string.Empty;

        SelectedFilterChip = "All";

        SelectedCountryCode = "";

        ApplyNodeFilters();

    }



    [RelayCommand]

    private void FilterServers(string filter)

    {

        SelectedFilterChip = filter;

        ApplyNodeFilters();

        StatusMessage = "Фильтр серверов: " + filter;

    }



    [RelayCommand]

    private void OpenNodeDetail(ProxyNodeItemViewModel? node)

    {

        if (node != null)

        {

            SelectedNode = node;

            SelectedNodeDetailRemark = node.DisplayName;

            SelectedNodeDetailAddress = node.Endpoint;

            SelectedNodeDetailProtocol = node.Protocol;

            SelectedNodeDetailMedian = node.Latency;

            SelectedNodeDetailP95 = node.P95Latency;

            SelectedNodeDetailJitter = node.Jitter;

            SelectedNodeDetailSpeed = node.Speed;

            SelectedNodeDetailStatus = node.Status;

            IsNodeDetailOpen = true;

        }

    }



    [RelayCommand]

    private void CloseNodeDetail()

    {

        IsNodeDetailOpen = false;

    }



    [RelayCommand]

    private async Task ToggleFavoriteAsync(ProxyNodeItemViewModel? node)

    {

        if (node == null)

        {

            return;

        }



        node.IsFavorite = !node.IsFavorite;

        try

        {

            await using SqliteConnection conn = _bootstrap.CreateConnection();

            await conn.OpenAsync();

            using SqliteCommand cmd = conn.CreateCommand();

            cmd.CommandText = "UPDATE ProxyNode SET IsFavorite = @Fav WHERE Id = @Id;";

            cmd.Parameters.AddWithValue("@Fav", node.IsFavorite ? 1 : 0);

            cmd.Parameters.AddWithValue("@Id", node.Id);

            await cmd.ExecuteNonQueryAsync();

        }

        catch

        {

        }



        if (SelectedFilterChip == "Favorites")

        {

            ApplyNodeFilters();

        }



        StatusMessage = (node.IsFavorite ? ("Сервер '" + node.DisplayName + "' добавлен в избранное.") : ("Сервер '" + node.DisplayName + "' удалён из избранного."));

    }



    [RelayCommand]

    private async Task ConnectDirectlyToNodeAsync(ProxyNodeItemViewModel? node)

    {

        if (node == null || IsBusy || IsAnyTestingRunning || IsConnectionStartPending || IsConnectionStopping)
        {
            return;
        }

        CancellationTokenSource? cts = null;
        try
        {
            IsBusy = true;
            IsConnectionStartPending = true;
            cts = new CancellationTokenSource();
            CancellationTokenSource? oldCts = Interlocked.Exchange(ref _connectionAttemptCts, cts);
            try { oldCts?.Cancel(); } catch { }
            oldCts?.Dispose();
            CancellationToken token = cts.Token;

            StatusMessage = "Подключение к " + node.DisplayName + "...";

            if (IsPrivateRouteMode)
            {
                StatusMessage = "Запуск Private Route через " + node.DisplayName + "...";
                await _privateRouteOrchestrator.StartAsync(node.Id, token);
                CurrentScreen = "Home";
            }
            else if (await _connectionCoordinator.ConnectNodeAsync(node.Id, token))
            {
                StatusMessage = _connectionCoordinator.CurrentStatus.StatusDetails ?? "Проверяем соединение...";
                CurrentScreen = "Home";
            }
            else
            {
                string statusDetails = _connectionCoordinator.CurrentStatus.StatusDetails;
                StatusMessage = ((!string.IsNullOrWhiteSpace(statusDetails))
                    ? ("Не удалось подключиться к " + node.DisplayName + ": " + statusDetails)
                    : ("Не удалось подключиться к " + node.DisplayName + "."));
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Подключение отменено.";
        }
        catch (Exception ex)
        {
            StatusMessage = "Ошибка подключения к " + node.DisplayName + ": " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_connectionAttemptCts, cts))
            {
                _connectionAttemptCts = null;
            }
            cts?.Dispose();
            IsConnectionStartPending = false;
            IsBusy = false;
        }

    }



    [RelayCommand]

    private Task ConnectToNodeAsync(ProxyNodeItemViewModel? node)

    {

        return ConnectDirectlyToNodeAsync(node);

    }



    private bool CanConnectBestServer()

    {

        if (!IsBusy)

        {

            return !IsConnecting && !IsAnyTestingRunning;

        }



        return false;

    }



    [RelayCommand(CanExecute = "CanConnectBestServer")]
    public async Task ConnectBestServerAsync()
    {
        if (!CanConnectBestServer()) return;
        // Use the same policy, country filter, cancellation and live verification as AUTO.
        await RunConnectionActionAsync(startOnly: true);
    }


    [RelayCommand]

    public async Task CopySelectedDetailNodeUriAsync()

    {

        if (SelectedNode != null)

        {

            await CopyNodeUriAsync(SelectedNode);

        }

    }



    [RelayCommand]

    public async Task ConnectSelectedDetailNodeAsync()

    {

        if (SelectedNode != null)

        {

            IsNodeDetailOpen = false;

            await ConnectToNodeAsync(SelectedNode);

        }

    }



    [RelayCommand]

    public async Task TestTcpPingBatchAsync(object? parameter = null)

    {

        if (!IsAnyTestingRunning)

        {

            List<ProxyNodeItemViewModel> nodesToTest;

            if (parameter is ProxyNodeItemViewModel single)

            {

                nodesToTest = new List<ProxyNodeItemViewModel> { single };

            }

            else if (parameter is IList list && list.Count > 1)

            {

                nodesToTest = list.OfType<ProxyNodeItemViewModel>().ToList();

            }

            else

            {

                nodesToTest = ((FilteredNodes.Count > 0) ? FilteredNodes.ToList() : Nodes.ToList());

            }



            await RunTcpPingCoreAsync(nodesToTest);

        }

    }



    [RelayCommand]

    public async Task TestTcpPingAllAsync()

    {

        await TestTcpPingBatchAsync();

    }



    private async Task RunTcpPingCoreAsync(List<ProxyNodeItemViewModel> nodesToTest)

    {

        if (IsBusy || IsConnecting || IsAnyTestingRunning)

        {

            return;

        }

        bool uiRefreshedInTry = false;



        IsTesting = true;

        StatusMessage = "Выполняется проверка доступности серверов (RealPing 204)...";

        Dictionary<string, ProxyNodeItemViewModel> nodeMap = nodesToTest.ToDictionary((ProxyNodeItemViewModel n) => n.Id, StringComparer.Ordinal);

        ConcurrentBag<NodeHealthSample> pingSamples = new ConcurrentBag<NodeHealthSample>();

        ConcurrentBag<Task> uiUpdates = new ConcurrentBag<Task>();

        bool samplesPersisted = false;

        try

        {

            try

            {

                if (nodesToTest.Count == 0)

                {

                    StatusMessage = "Нет серверов для проверки.";

                    goto end_IL_0114;

                }



                foreach (ProxyNodeItemViewModel item in nodesToTest)

                {

                    item.IsTesting = false;

                }



                int completed = 0;

                int total = nodesToTest.Count;

                TestProgressText = $"RealPing: подготовка · {total} серверов";

                string url = (string.IsNullOrWhiteSpace(RealDelayUrl) ? "https://www.google.com/generate_204" : RealDelayUrl.Trim());

                HealthTarget healthTarget = new HealthTarget

                {

                    Id = "real_ping",

                    Name = "Real Ping",

                    Url = url,

                    ExpectedStatusCode = 204,

                    TimeoutMs = 5000

                };

                int concurrency = Math.Min(32, Math.Max(16, Environment.ProcessorCount * 2));

                HealthTarget healthTarget2 = new HealthTarget

                {

                    Id = "cloudflare_204",

                    Name = "Cloudflare 204",

                    Url = "http://cp.cloudflare.com/generate_204",

                    ExpectedStatusCode = 204,

                    TimeoutMs = 8000

                };

                HealthTestOptions healthTestOptions = new HealthTestOptions();

                healthTestOptions.Mode = HealthTestMode.Quick;

                healthTestOptions.Concurrency = concurrency;

                healthTestOptions.TimeoutSeconds = 8;

                healthTestOptions.CustomTargets = new HealthTarget[] { healthTarget, healthTarget2 };

                HealthTestOptions options = healthTestOptions;

                _testCts = new CancellationTokenSource();

                List<ProxyNode> list = new List<ProxyNode>(nodesToTest.Count);

                foreach (ProxyNodeItemViewModel item2 in nodesToTest)

                {

                    item2.IsTesting = true;

                    list.Add(item2.DomainNode);

                }



                ConcurrentBag<NodeProbeResult> probeResults = new ConcurrentBag<NodeProbeResult>();

                ConcurrentDictionary<string, byte> completedNodes = new ConcurrentDictionary<string, byte>();

                await _probeExecutor.ProbeNodesBatchAsync(list, options, (string nodeId, NodeProbeResult probeResult) =>

                {

                    if (nodeMap.TryGetValue(nodeId, out var n))

                    {

                        probeResults.Add(probeResult);

                        uiUpdates.Add(DispatchToUiAsync(() =>

                        {

                            n.IsTesting = false;

                            if (IsInfrastructureProbeFailure(probeResult))

                            {

                                n.MarkInfrastructureProbeFailure(probeResult);

                            }

                            else

                            {

                                n.UpdateProbeResult(probeResult);

                            }



                            if (completedNodes.TryAdd(nodeId, 0))

                            {

                                int num2 = Interlocked.Increment(ref completed);

                                TestProgressText = $"RealPing: {num2} / {total}";

                                if (num2 == 1 || num2 % 16 == 0 || num2 == total)

                                {

                                    RecalculateNodeCounts();

                                    UpdateServerListSummary();

                                }

                            }

                        }));

                        if (!IsInfrastructureProbeFailure(probeResult))

                        {

                            pingSamples.Add(new NodeHealthSample { NodeId = n.Id, SampledAt = DateTime.UtcNow, LevelReached = probeResult.LevelReached, IsSuccess = probeResult.IsSuccess, FailureType = probeResult.FailureType, ErrorMessage = probeResult.ErrorMessage, EndpointLatencyMs = probeResult.EndpointLatencyMs, HttpLatencyMs = probeResult.HttpLatencyMs, TotalLatencyMs = probeResult.TotalLatencyMs });

                        }

                    }

                }, _testCts.Token);

                await Task.WhenAll(uiUpdates);

                samplesPersisted = true;

                if (!pingSamples.IsEmpty && !(await PersistProbeSamplesAndHealthAsync(pingSamples.ToList(), nodeMap)))

                {

                    goto end_IL_0114;

                }



                (int Quarantined, int Cleared) lifecycle = await ApplyNodeLifecycleAfterBatchAsync(probeResults);

                int num = (AutoPurgeDeadOnTest ? (await PurgeNodesAfterProbeResultsAsync(probeResults, nodeMap)) : 0);

                int purged = num;

                await DispatchToUiAsync(() =>

                {

                    RecalculateNodeCounts();

                    RebuildCountryChoices();

                    ApplyNodeFilters();

                });

                uiRefreshedInTry = true;
                StatusMessage = $"Проверка завершена: {HealthyNodesCount} доступно, {QuarantinedNodesCount} недоступно. Карантин: +{lifecycle.Quarantined}, снято {lifecycle.Cleared}{((purged > 0) ? $", удалено {purged}" : "")}.";

                goto end_IL_00ee;

                end_IL_0114:

                    ;

            }

            catch (OperationCanceledException)

            {

                await DispatchToUiAsync(() =>

                {

                    RecalculateNodeCounts();

                    RebuildCountryChoices();

                    ApplyNodeFilters();

                });

                uiRefreshedInTry = true;
                StatusMessage = "Проверка остановлена.";

                goto end_IL_00ee;

            }

            catch (Exception ex2)

            {

                StatusMessage = "Ошибка тестирования: " + ex2.Message;

                goto end_IL_00ee;

            }



            end_IL_00ee:

                ;

        }

        finally

        {

            await Task.WhenAll(uiUpdates);

            if (!samplesPersisted && !pingSamples.IsEmpty)

            {

                await PersistProbeSamplesAndHealthAsync(pingSamples.ToList(), nodeMap);

            }



            IsTesting = false;

            TestProgressText = string.Empty;

            foreach (ProxyNodeItemViewModel node in Nodes)

            {

                node.IsTesting = false;

                if (node.Status == "Проверяется" || node.Status == "Ретест...")

                {

                    node.Status = "Не проверен";

                }



                if (node.Speed == "Тест...")

                {

                    node.Speed = "—";

                }

            }



            if (!uiRefreshedInTry)
            {
                RecalculateNodeCounts();
                ApplyNodeFilters();
            }

            _testCts?.Dispose();
            _testCts = null;
        }
    }

    [RelayCommand]

    public void SelectAllNodes()

    {

        ObservableCollection<ProxyNodeItemViewModel> observableCollection = ((FilteredNodes.Count > 0) ? FilteredNodes : Nodes);

        if (observableCollection.Count > 0 && SelectedNode == null)

        {

            SelectedNode = observableCollection[0];

        }



        StatusMessage = $"Выбрано серверов: {observableCollection.Count}";

    }



    [RelayCommand]

    public async Task TestPingAndSpeedAsync(object? parameter = null)

    {

        if (IsBusy || IsConnecting || IsAnyTestingRunning)

        {

            return;

        }



        List<ProxyNodeItemViewModel> list2;

        if (parameter is ProxyNodeItemViewModel single)

        {

            list2 = new List<ProxyNodeItemViewModel> { single };

        }

        else if (parameter is IList list && list.Count > 1)

        {

            list2 = list.OfType<ProxyNodeItemViewModel>().ToList();

        }

        else

        {

            list2 = ((FilteredNodes.Count > 0) ? FilteredNodes.ToList() : Nodes.ToList());

        }



        if (list2.Count == 0)

        {

            StatusMessage = "Нет серверов для комплексного теста.";

            return;

        }



        IsTesting = true;

        IsSpeedTesting = true;

        StatusMessage = $"Запуск комплексного теста: RealPing для {list2.Count} серверов (Ctrl+E)...";

        Dictionary<string, ProxyNodeItemViewModel> nodeMap = list2.ToDictionary((ProxyNodeItemViewModel n) => n.Id, StringComparer.Ordinal);

        ConcurrentBag<NodeHealthSample> pingSamples = new ConcurrentBag<NodeHealthSample>();

        ConcurrentDictionary<string, NodeProbeResult> probeResults = new ConcurrentDictionary<string, NodeProbeResult>();

        bool samplesPersisted = false;
        bool uiRefreshedInTry = false;
        ConcurrentBag<Task> pingUiUpdates = new();

        try

        {

            foreach (ProxyNodeItemViewModel item in list2)

            {

                item.IsTesting = true;

                item.Speed = "Тест...";

            }



            int pingCompleted = 0;

            int total = list2.Count;

            TestProgressText = $"RealPing: 0 / {total}";

            string url = (string.IsNullOrWhiteSpace(RealDelayUrl) ? "https://www.google.com/generate_204" : RealDelayUrl.Trim());

            HealthTarget healthTarget = new HealthTarget

            {

                Id = "real_ping",

                Name = "Real Ping",

                Url = url,

                ExpectedStatusCode = 204,

                TimeoutMs = 5000

            };

            string speedTestUrl = MeasurementPresentation.NormalizeSpeedUrl(SpeedTestUrl);

            HealthTarget healthTarget2 = new HealthTarget

            {

                Id = "cloudflare_204",

                Name = "Cloudflare 204",

                Url = "http://cp.cloudflare.com/generate_204",

                ExpectedStatusCode = 204,

                TimeoutMs = 8000

            };

            HealthTestOptions options = new HealthTestOptions

            {

                Mode = HealthTestMode.Quick,

                Concurrency = Math.Min(32, Math.Max(16, Environment.ProcessorCount * 2)),

                TimeoutSeconds = 8,

                SpeedTestUrl = speedTestUrl,

                CustomTargets = new HealthTarget[] { healthTarget, healthTarget2 }

            };

            _testCts = new CancellationTokenSource();



            // ── Phase 1: RealPing Batch (v2rayN parity: ultra-fast via single batch core) ──

            var domainNodes = list2.Select(n => n.DomainNode).ToList();

            ConcurrentDictionary<string, byte> completedNodes = new ConcurrentDictionary<string, byte>();
            await _probeExecutor.ProbeNodesBatchAsync(domainNodes, options, (string nodeId, NodeProbeResult probeResult) =>

            {

                if (nodeMap.TryGetValue(nodeId, out var n))

                {

                    probeResults[nodeId] = probeResult;

                    if (!IsInfrastructureProbeFailure(probeResult))

                    {

                        pingSamples.Add(new NodeHealthSample

                        {

                            NodeId = n.Id,

                            SampledAt = DateTime.UtcNow,

                            LevelReached = probeResult.LevelReached,

                            IsSuccess = probeResult.IsSuccess,

                            FailureType = probeResult.FailureType,

                            ErrorMessage = probeResult.ErrorMessage,

                            EndpointLatencyMs = probeResult.EndpointLatencyMs,

                            HttpLatencyMs = probeResult.HttpLatencyMs,

                            TotalLatencyMs = probeResult.TotalLatencyMs

                        });

                    }



                    pingUiUpdates.Add(DispatchToUiAsync(() =>

                    {

                        n.IsTesting = false;

                        if (IsInfrastructureProbeFailure(probeResult))

                        {

                            n.MarkInfrastructureProbeFailure(probeResult);

                            n.SpeedDetails = "Скорость не проверялась: " + n.FailureReason;

                            n.Speed = "—";

                        }

                        else

                        {

                            n.UpdateProbeResult(probeResult);

                            if (!probeResult.IsSuccess)

                            {

                                n.SpeedDetails = (!string.IsNullOrWhiteSpace(probeResult.ErrorMessage))

                                    ? ("RealPing не прошёл: " + probeResult.ErrorMessage)

                                    : "RealPing не прошёл: скорость пропущена.";

                                n.Speed = "Пропущен";

                                n.SpeedVal = -1.0;

                            }

                        }



                        if (completedNodes.TryAdd(nodeId, 0))

                        {

                            int done = Interlocked.Increment(ref pingCompleted);

                            TestProgressText = $"RealPing: {done} / {total}";

                            if (done == 1 || done % 16 == 0 || done == total)

                            {

                                RecalculateNodeCounts();

                                UpdateServerListSummary();

                            }

                        }

                    }));

                }

            }, _testCts.Token);

            await Task.WhenAll(pingUiUpdates);

            samplesPersisted = true;

            if (!pingSamples.IsEmpty)

            {

                await PersistProbeSamplesAndHealthAsync(pingSamples.ToList(), nodeMap);

            }



            // ── Phase 2: SpeedTest on surviving working servers ──

            var aliveNodes = list2.Where(n => n.Status == "Работает" && n.LatencyVal > 0 && n.LatencyVal != int.MaxValue).ToList();

            int speedMeasured = 0;

            int speedTotal = aliveNodes.Count;



            if (aliveNodes.Count > 0)

            {

                StatusMessage = $"RealPing завершён ({aliveNodes.Count} ответили). Запуск замера скорости...";

                TestProgressText = $"Скорость: 0 / {speedTotal}";



                foreach (var alive in aliveNodes)

                {

                    alive.IsTesting = true;

                    alive.Speed = "Тест...";

                }



                int speedDone = 0;

                int speedConcurrency = Math.Clamp(MixedConcurrency > 0 ? MixedConcurrency : 3, 1, 4);

                ParallelOptions speedParallelOptions = new ParallelOptions

                {

                    MaxDegreeOfParallelism = speedConcurrency,

                    CancellationToken = _testCts.Token

                };



                await Parallel.ForEachAsync(aliveNodes, speedParallelOptions, async (ProxyNodeItemViewModel n, CancellationToken innerCt) =>

                {

                    double speedMbps = await MeasureNodeSpeedAsync(n, speedTestUrl, innerCt);

                    await DispatchToUiAsync(() =>

                    {

                        n.IsTesting = false;

                        if (speedMbps > 0.0)

                        {

                            n.Speed = FormatMeasuredSpeed(speedMbps);

                            n.SpeedVal = speedMbps;

                            n.Status = "Работает";

                            n.QualityStatus = ProxyNodeItemViewModel.CalculateQualityStatus(n.LatencyVal, speedMbps, DateTime.UtcNow);

                            n.FailureReason = "—";

                            Interlocked.Increment(ref speedMeasured);

                        }

                        else

                        {

                            n.Speed = "0.0 МБ/с";

                            n.SpeedVal = 0.0;

                            n.Status = "Недоступен";

                            n.QualityStatus = "Проблема";

                            n.FailureReason = "Скорость 0 Mbps (нет передачи данных)";

                            probeResults[n.Id] = new NodeProbeResult

                            {

                                NodeId = n.Id,

                                IsSuccess = false,

                                LevelReached = ProbeLevel.HttpThroughProxy,

                                FailureType = ProbeFailureType.HttpTimeout,

                                ErrorMessage = "Скорость 0 Mbps (нет передачи данных)",

                                ResultStatus = NodeHealthStatus.Dead,

                                EndpointLatencyMs = n.LatencyVal,

                                HttpLatencyMs = n.LatencyVal,

                                TotalLatencyMs = n.LatencyVal

                            };

                        }



                        int sVal = Interlocked.Increment(ref speedDone);

                        TestProgressText = $"Скорость: {sVal} / {speedTotal}";

                        if (sVal == 1 || sVal % 4 == 0 || sVal == speedTotal)

                        {

                            RecalculateNodeCounts();

                            UpdateServerListSummary();

                        }

                    });



                    await SaveMeasuredSpeedAsync(n.Id, speedMbps);

                });

            }



            (int Quarantined, int Cleared) lifecycle = await ApplyNodeLifecycleAfterBatchAsync(probeResults.Values);

            int purged = AutoPurgeDeadOnTest ? (await PurgeNodesAfterProbeResultsAsync(probeResults.Values, nodeMap)) : 0;
            int missingCoreCount = probeResults.Values.Count(result => result.FailureType == ProbeFailureType.NoCompatibleCore);
            int testedAliveCount = probeResults.Values.Count(result => result.IsSuccess && result.HttpLatencyMs > 0);



            await DispatchToUiAsync(() =>
            {
                RecalculateNodeCounts();
                RebuildCountryChoices();
                ApplyNodeFilters();
            });
            uiRefreshedInTry = true;

            string missingCoreNotice = missingCoreCount > 0
                ? $" Не проверено: {missingCoreCount} без установленного ядра. Установите Xray или sing-box в разделе «Ядра»."
                : string.Empty;
            StatusMessage = $"Комплексный тест завершён: проверено {probeResults.Count}, ответили {testedAliveCount}, скорость замерена у {speedMeasured}, недоступно {QuarantinedNodesCount}.{missingCoreNotice} Карантин: +{lifecycle.Quarantined}, снято {lifecycle.Cleared}{((purged > 0) ? $", удалено {purged}" : "")}.";

            ShowToast(missingCoreCount > 0 ? "Тест завершён не полностью" : "Тестирование завершено",
                $"Проверено: {probeResults.Count} · Ответили: {testedAliveCount} · Скорость: {speedMeasured}" +
                (missingCoreCount > 0 ? $" · Не проверено (нет ядра): {missingCoreCount}" : string.Empty),
                missingCoreCount > 0 ? NotificationSeverity.Warning : NotificationSeverity.Success);

        }

        catch (OperationCanceledException)

        {

            await DispatchToUiAsync(() =>

            {

                RecalculateNodeCounts();

                RebuildCountryChoices();

                ApplyNodeFilters();

            });
            uiRefreshedInTry = true;

            StatusMessage = "Комплексный тест остановлен пользователем.";

        }

        catch (Exception ex2)

        {

            StatusMessage = "Ошибка комплексного теста: " + ex2.Message;

        }

        finally

        {

            if (!samplesPersisted && !pingSamples.IsEmpty)

            {

                await PersistProbeSamplesAndHealthAsync(pingSamples.ToList(), nodeMap);

            }



            IsTesting = false;

            IsSpeedTesting = false;

            TestProgressText = string.Empty;

            foreach (ProxyNodeItemViewModel node in Nodes)

            {

                node.IsTesting = false;

                if (node.Status == "Проверяется")

                {

                    node.Status = "Не проверен";

                }



                if (node.Speed == "Тест...")

                {

                    node.Speed = (node.SpeedVal > 0.0) ? FormatMeasuredSpeed(node.SpeedVal) : (node.SpeedVal == 0.0 ? "0.0 МБ/с" : "—");

                }

            }



            if (!uiRefreshedInTry)
            {
                RecalculateNodeCounts();
                ApplyNodeFilters();
            }

            _testCts?.Dispose();
            _testCts = null;
        }
    }

    [RelayCommand]

    public async Task TestTcpPingSingleAsync(ProxyNodeItemViewModel? nodeItem)

    {

        if (nodeItem == null || IsBusy || IsConnecting || IsAnyTestingRunning)

        {

            return;

        }



        IsTesting = true;

        _testCts = new CancellationTokenSource();

        nodeItem.IsTesting = true;

        StatusMessage = "Проверка сервера '" + nodeItem.DisplayName + "' (RealPing)...";

        try

        {

            ProxyNode proxyNode = (await _repository.GetNodeByIdAsync(nodeItem.Id)) ?? nodeItem.DomainNode;

            if (proxyNode == null)

            {

                proxyNode = new ProxyNode

                {

                    Id = nodeItem.Id,

                    Remark = nodeItem.DisplayName,

                    Address = nodeItem.Address,

                    Port = (int.TryParse(nodeItem.Port, out var result) ? result : 443),

                    Protocol = ((!Enum.TryParse<ProxyProtocol>(nodeItem.Protocol, ignoreCase: true, out var result2)) ? ProxyProtocol.Vless : result2),

                    Transport = (Enum.TryParse<TransportType>(nodeItem.Transport, ignoreCase: true, out var result3) ? result3 : TransportType.Tcp),

                    Security = (Enum.TryParse<SecurityType>(nodeItem.Security, ignoreCase: true, out var result4) ? result4 : SecurityType.Reality),

                    Sni = nodeItem.Sni,

                    IsFavorite = nodeItem.IsFavorite

                };

            }



            string url = (string.IsNullOrWhiteSpace(RealDelayUrl) ? "https://www.google.com/generate_204" : RealDelayUrl.Trim());

            HealthTarget healthTarget = new HealthTarget

            {

                Id = "real_ping",

                Name = "Real Ping",

                Url = url,

                ExpectedStatusCode = 204,

                TimeoutMs = 8000

            };

            HealthTarget healthTarget2 = new HealthTarget

            {

                Id = "cloudflare_204",

                Name = "Cloudflare 204",

                Url = "http://cp.cloudflare.com/generate_204",

                ExpectedStatusCode = 204,

                TimeoutMs = 8000

            };

            HealthTestOptions healthTestOptions = new HealthTestOptions();

            healthTestOptions.Mode = HealthTestMode.Quick;

            healthTestOptions.Concurrency = 1;

            healthTestOptions.TimeoutSeconds = 8;

            healthTestOptions.CustomTargets = new HealthTarget[] { healthTarget, healthTarget2 };

            HealthTestOptions options = healthTestOptions;

            using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(_testCts.Token);

            cts.CancelAfter(TimeSpan.FromSeconds(12L));

            NodeProbeResult probeResult = await _probeExecutor.ProbeNodeAsync(proxyNode, options, cts.Token);

            if (IsInfrastructureProbeFailure(probeResult))

            {

                nodeItem.MarkInfrastructureProbeFailure(probeResult);

                StatusMessage = "Сервер '" + nodeItem.DisplayName + "' не проверен: " + nodeItem.FailureReason;

                return;

            }



            nodeItem.HasMeasuredHealth = true;

            NodeHealthSample sample = new NodeHealthSample

            {

                NodeId = nodeItem.Id,

                SampledAt = DateTime.UtcNow,

                LevelReached = probeResult.LevelReached,

                IsSuccess = probeResult.IsSuccess,

                FailureType = probeResult.FailureType,

                ErrorMessage = probeResult.ErrorMessage,

                EndpointLatencyMs = probeResult.EndpointLatencyMs,

                HttpLatencyMs = probeResult.HttpLatencyMs,

                TotalLatencyMs = probeResult.TotalLatencyMs

            };

            await _healthRepo.AddSampleAsync(sample);

            IReadOnlyList<NodeHealthSample> samples = await _healthRepo.GetRecentSamplesAsync(nodeItem.Id, TimeSpan.FromHours(24));

            NodeHealth existing = await _healthRepo.GetNodeHealthAsync(nodeItem.Id);

            NodeHealth health = _aggregator.AggregateSamples(nodeItem.Id, samples, existing);

            NodeScoreBreakdown nodeScoreBreakdown = _scoringEngine.CalculateScore(nodeItem.DomainNode, health, samples);

            health.Score = nodeScoreBreakdown.Score;

            health.Confidence = nodeScoreBreakdown.Confidence;

            await _healthRepo.SaveNodeHealthAsync(health);

            nodeItem.UpdateHealth(health);

            int lifecycleChange = await ApplyNodeLifecycleAfterProbeAsync(probeResult);

            int num = (AutoPurgeDeadOnTest ? (await PurgeNodesAfterProbeResultsAsync(new[] { probeResult }, new Dictionary<string, ProxyNodeItemViewModel> { [nodeItem.Id] = nodeItem })) : 0);

            int num2 = num;

            StatusMessage = (probeResult.IsSuccess ? $"Сервер '{nodeItem.DisplayName}' доступен: {nodeItem.Latency}{((lifecycleChange < 0) ? " (снят с карантина)" : "")}." : $"Сервер '{nodeItem.DisplayName}' недоступен ({nodeItem.FailureReason}){((num2 > 0) ? ", удалён." : ((lifecycleChange > 0) ? ", добавлен в карантин." : "."))}");

            RecalculateNodeCounts();

            ApplyNodeFilters();

        }

        catch (OperationCanceledException)

        {

            StatusMessage = "Тестирование остановлено.";

        }

        finally

        {

            nodeItem.IsTesting = false;

            IsTesting = false;

            _testCts?.Dispose();

            _testCts = null;

        }

    }



    [RelayCommand]

    public async Task TestAllNodesAsync()

    {

        await TestTcpPingAllAsync();

    }



    [RelayCommand]

    public async Task TestSingleNodeAsync(ProxyNodeItemViewModel? nodeItem)

    {

        await TestTcpPingSingleAsync(nodeItem);

    }



    [RelayCommand]

    public async Task CopyNodeUriAsync(ProxyNodeItemViewModel? nodeItem)

    {

        if (nodeItem == null)

        {

            return;

        }



        try

        {

            ProxyNode proxyNode = await _repository.GetNodeByIdAsync(nodeItem.Id);

            string text = proxyNode?.SourceUri;

            if (string.IsNullOrWhiteSpace(text) && proxyNode != null)

            {

                string value = ((proxyNode.Security != SecurityType.None) ? ("&security=" + proxyNode.Security.ToString().ToLowerInvariant()) : "");

                string value2 = ((!string.IsNullOrWhiteSpace(proxyNode.Sni)) ? ("&sni=" + proxyNode.Sni) : "");

                string value3 = ((!string.IsNullOrWhiteSpace(proxyNode.FingerprintTls)) ? ("&fp=" + proxyNode.FingerprintTls) : "");

                string value4 = ((!string.IsNullOrWhiteSpace(proxyNode.PublicKey)) ? ("&pbk=" + proxyNode.PublicKey) : "");

                string value5 = ((!string.IsNullOrWhiteSpace(proxyNode.ShortId)) ? ("&sid=" + proxyNode.ShortId) : "");

                string value6 = ((!string.IsNullOrWhiteSpace(proxyNode.SpiderX)) ? ("&spx=" + Uri.EscapeDataString(proxyNode.SpiderX)) : "");

                string value7 = ((!string.IsNullOrWhiteSpace(proxyNode.Flow)) ? ("&flow=" + proxyNode.Flow) : "");

                string value8 = ((!string.IsNullOrWhiteSpace(proxyNode.Path)) ? ("&path=" + Uri.EscapeDataString(proxyNode.Path)) : "");

                string value9 = ((!string.IsNullOrWhiteSpace(proxyNode.Host)) ? ("&host=" + proxyNode.Host) : "");

                string value10 = ((proxyNode.Transport != TransportType.Tcp) ? ("type=" + proxyNode.Transport.ToString().ToLowerInvariant()) : "type=tcp");

                string value11 = Uri.EscapeDataString(proxyNode.DisplayName);

                string value12 = proxyNode.UserId ?? proxyNode.Password ?? Guid.NewGuid().ToString();

                text = $"{proxyNode.Protocol.ToString().ToLowerInvariant()}://{value12}@{proxyNode.Address}:{proxyNode.Port}?{value10}{value}{value2}{value3}{value4}{value5}{value6}{value7}{value8}{value9}#{value11}";

            }



            if (!string.IsNullOrWhiteSpace(text))
            {
                if (!TrySetClipboardText(text))
                {
                    StatusMessage = "Не удалось получить доступ к буферу обмена. Повторите попытку.";
                    return;
                }
                StatusMessage = "Ссылка '" + nodeItem.DisplayName + "' скопирована в буфер обмена.";
                return;
            }

            if (!TrySetClipboardText(nodeItem.Endpoint))
            {
                StatusMessage = "Не удалось получить доступ к буферу обмена. Повторите попытку.";
                return;
            }
            StatusMessage = $"Адрес '{nodeItem.DisplayName}' ({nodeItem.Endpoint}) скопирован.";

        }

        catch (OperationCanceledException)

        {

            StatusMessage = "Тестирование остановлено.";

        }

        catch (Exception ex2)

        {

            StatusMessage = "Ошибка копирования ссылки: " + ex2.Message;

        }

    }



    [RelayCommand]

    public async Task RunSpeedTestBatchAsync(object? parameter = null)

    {

        if (IsBusy || IsConnecting || IsAnyTestingRunning)

        {

            return;

        }



        List<ProxyNodeItemViewModel> list2;

        if (parameter is ProxyNodeItemViewModel single)

        {

            list2 = new List<ProxyNodeItemViewModel> { single };

        }

        else if (parameter is IList list && list.Count > 1)

        {

            list2 = (

                from n in list.OfType<ProxyNodeItemViewModel>()

                where n.Status == "Работает" && n.LatencyVal > 0 && n.LatencyVal != int.MaxValue

                select n).ToList();

            if (list2.Count == 0)

            {

                list2 = list.OfType<ProxyNodeItemViewModel>().ToList();

            }

        }

        else

        {

            var baseCollection = (FilteredNodes.Count > 0) ? FilteredNodes : Nodes;

            list2 = baseCollection.Where((ProxyNodeItemViewModel n) => n.Status == "Работает" && n.LatencyVal > 0 && n.LatencyVal != int.MaxValue).ToList();

            if (list2.Count == 0)

            {

                list2 = baseCollection.ToList();

            }

        }



        await RunSpeedTestCoreAsync(list2);

    }



    [RelayCommand]

    public async Task RunSpeedTestAllAsync()

    {

        await RunSpeedTestBatchAsync();

    }



    private async Task RunSpeedTestCoreAsync(List<ProxyNodeItemViewModel> workingNodes)
    {
        if (IsBusy || IsConnecting || IsAnyTestingRunning)
        {
            return;
        }

        IsSpeedTesting = true;
        StatusMessage = "Запуск тестирования скорости серверов...";
        bool uiRefreshedInTry = false;
        try
        {
            if (workingNodes.Count == 0)
            {
                StatusMessage = "Нет рабочих серверов для теста скорости. Сначала выполните проверку доступности.";
                return;
            }

            string testUrl = MeasurementPresentation.NormalizeSpeedUrl(SpeedTestUrl);
            int completed = 0;
            int measured = 0;
            int failed = 0;
            _testCts = new CancellationTokenSource();
            ParallelOptions parallelOptions = new()
            {
                MaxDegreeOfParallelism = 4,
                CancellationToken = _testCts.Token
            };
            ConcurrentBag<Task> speedDbWrites = new();

            await Parallel.ForEachAsync(workingNodes, parallelOptions, async (node, ct) =>
            {
                await DispatchToUiAsync(() => node.Speed = "Тест...");
                double speedMbps = await MeasureNodeSpeedAsync(node, testUrl, ct);

                await DispatchToUiAsync(() =>
                {
                    if (speedMbps > 0.0)
                    {
                        node.Speed = FormatMeasuredSpeed(speedMbps);
                        node.SpeedVal = speedMbps;
                        node.Status = "Работает";
                        node.QualityStatus = ProxyNodeItemViewModel.CalculateQualityStatus(node.LatencyVal, speedMbps, DateTime.UtcNow);
                        node.FailureReason = "—";
                        Interlocked.Increment(ref measured);
                        speedDbWrites.Add(SaveMeasuredSpeedAsync(node.Id, speedMbps));
                    }
                    else
                    {
                        // Probe failure is not proof that the server is dead. Preserve its last known health
                        // and avoid persisting a synthetic zero that could trigger automatic purging.
                        node.Speed = "Ошибка теста";
                        if (string.IsNullOrWhiteSpace(node.FailureReason) || node.FailureReason == "—")
                        {
                            node.FailureReason = node.SpeedDetails;
                        }
                        Interlocked.Increment(ref failed);
                    }

                    int done = Interlocked.Increment(ref completed);
                    TestProgressText = $"Скорость: {done} / {workingNodes.Count}";
                });
            });

            await Task.WhenAll(speedDbWrites);
            int unmeasured = workingNodes.Count - measured;
            StatusMessage = $"Тест скорости завершён: {measured} измерено, {unmeasured} без результата ({failed} ошибок теста).";
            uiRefreshedInTry = false;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Тестирование остановлено.";
        }
        catch (Exception ex)
        {
            StatusMessage = "Ошибка теста скорости: " + ex.Message;
        }
        finally
        {
            IsSpeedTesting = false;
            _testCts?.Dispose();
            _testCts = null;

            foreach (ProxyNodeItemViewModel node in Nodes)
            {
                if (node.Speed == "Тест...")
                {
                    node.Speed = (node.SpeedVal > 0.0)
                        ? FormatMeasuredSpeed(node.SpeedVal)
                        : (node.SpeedVal == 0.0 ? "0.0 МБ/с" : "—");
                }
            }

            TestProgressText = string.Empty;
            if (!uiRefreshedInTry)
            {
                RecalculateNodeCounts();
                RebuildCountryChoices();
                ApplyNodeFilters();
            }
        }
    }



    [RelayCommand]

    public async Task RunSpeedTestSingleAsync(ProxyNodeItemViewModel? node)

    {

        if (node == null || IsBusy || IsConnecting || IsAnyTestingRunning)

        {

            return;

        }



        IsSpeedTesting = true;

        StatusMessage = "Тест скорости для '" + node.DisplayName + "'...";

        node.Speed = "Тест...";

        try

        {

            string url = MeasurementPresentation.NormalizeSpeedUrl(SpeedTestUrl);

            _testCts = new CancellationTokenSource();

            double num = await MeasureNodeSpeedAsync(node, url, _testCts.Token);

            if (num > 0.0)

            {

                node.Speed = FormatMeasuredSpeed(num);

                node.SpeedVal = num;

                node.Status = "Работает";

                node.QualityStatus = ProxyNodeItemViewModel.CalculateQualityStatus(node.LatencyVal, num, DateTime.UtcNow);

                node.FailureReason = "—";

            }

            else

            {

                node.Speed = "0.0 МБ/с";

                node.SpeedVal = 0.0;

                node.Status = "Недоступен";

                node.QualityStatus = "Проблема";

                node.FailureReason = "Скорость 0 Mbps (нет передачи данных)";

            }



            StatusMessage = ((num > 0.0) ? $"Скорость сервера '{node.DisplayName}': {node.Speed}." : node.SpeedDetails);

            try

            {

                await SaveMeasuredSpeedAsync(node.Id, num);

            }

            catch

            {

            }

        }

        catch (OperationCanceledException)

        {

            StatusMessage = "Тестирование остановлено.";

        }

        catch (Exception ex2)

        {

            node.Speed = "0.0 МБ/с";

            node.SpeedVal = 0.0;

            node.Status = "Недоступен";

            node.QualityStatus = "Проблема";

            node.FailureReason = "Скорость 0 Mbps: " + ex2.Message;

            StatusMessage = "Ошибка теста скорости: " + ex2.Message;

        }

        finally

        {

            IsSpeedTesting = false;

            _testCts?.Dispose();

            _testCts = null;

            foreach (ProxyNodeItemViewModel node2 in Nodes)

            {

                if (node2.Speed == "Тест...")

                {

                    node2.Speed = (node2.SpeedVal > 0.0) ? FormatMeasuredSpeed(node2.SpeedVal) : (node2.SpeedVal == 0.0 ? "0.0 МБ/с" : "—");

                }

            }

            RecalculateNodeCounts();

            ApplyNodeFilters();

        }

    }



    private async Task<double> MeasureNodeSpeedAsync(ProxyNodeItemViewModel nodeItem, string url, CancellationToken ct = default(CancellationToken))

    {

        try

        {

            ProxyNode node = (await _repository.GetNodeByIdAsync(nodeItem.Id)) ?? nodeItem.DomainNode;

            SpeedMeasurementDetails result = await _probeExecutor.MeasureSpeedDetailedAsync(node, url, 12, ct);

            await DispatchToUiAsync(() =>

            {

                string text = (Uri.TryCreate(url, UriKind.Absolute, out Uri result2) ? result2.Host : "тест");

                nodeItem.SpeedDetails = ((result.CalculatedMbps > 0.0) ? $"{text}: {result.BytesReadExact:N0} байт за {result.ElapsedSecondsExact:F2} с ({FormatMeasuredSpeed(result.CalculatedMbps)}, {result.CalculatedMbps:F2} Mbps)." : (text + ": " + MeasurementPresentation.SpeedFailure(result.RawSource)));

            });

            return result.CalculatedMbps;

        }

        catch (OperationCanceledException)when (ct.IsCancellationRequested)

        {

            throw;

        }

        catch (Exception ex2)

        {

            Exception ex3 = ex2;

            await DispatchToUiAsync(() =>

            {

                nodeItem.SpeedDetails = "Ошибка измерения: " + ex3.Message;

            });

            return 0.0;

        }

    }



    private static string FormatMeasuredSpeed(double speedMbps)

    {

        double num = speedMbps / 8.0;

        if (num > 0.0)

        {

            if (!(num < 0.01))

            {

                return $"{num:F1} МБ/с";

            }



            return $"{num:F4} МБ/с";

        }



        if (speedMbps == 0.0)

        {

            return "0.0 МБ/с";

        }



        return "—";

    }



    private static bool IsInfrastructureProbeFailure(NodeProbeResult result)

    {

        return ProbeOutcomePolicy.IsInconclusive(result);

    }



    private async Task<(int Quarantined, int Cleared)> ApplyNodeLifecycleAfterBatchAsync(IEnumerable<NodeProbeResult> results)

    {

        int quarantined = 0;

        int cleared = 0;

        foreach (NodeProbeResult item in

            from r in results

            where !string.IsNullOrWhiteSpace(r.NodeId)group r by r.NodeId into g

                select g.Last())

        {

            int num = await ApplyNodeLifecycleAfterProbeAsync(item);

            if (num > 0)

            {

                quarantined++;

            }

            else if (num < 0)

            {

                cleared++;

            }

        }



        return (Quarantined: quarantined, Cleared: cleared);

    }



    private async Task<int> ApplyNodeLifecycleAfterProbeAsync(NodeProbeResult result)

    {

        if (IsInfrastructureProbeFailure(result))

        {

            return 0;

        }



        try

        {

            if (result.IsSuccess)

            {

                if (await _quarantineService.IsQuarantinedAsync(result.NodeId))

                {

                    await _quarantineService.RecordSuccessAsync(result.NodeId);

                    return -1;

                }



                await _quarantineService.RecordSuccessAsync(result.NodeId);

                return 0;

            }



            return (await _quarantineService.RecordFailureAsync(result.NodeId, result.FailureType, result.ErrorMessage) != null) ? 1 : 0;

        }

        catch

        {

            return 0;

        }

    }



    private async Task SaveMeasuredSpeedAsync(string nodeId, double speedMbps)

    {

        try

        {

            NodeHealth nodeHealth = (await _healthRepo.GetNodeHealthAsync(nodeId)) ?? new NodeHealth

            {

                NodeId = nodeId,

                Status = NodeHealthStatus.Unknown,

                LastTestedAt = DateTime.UtcNow

            };

            nodeHealth.LastTestedAt = DateTime.UtcNow;



            if (speedMbps > 0.0)

            {

                nodeHealth.SpeedMbps = speedMbps;

                nodeHealth.LastSuccessAt ??= DateTime.UtcNow;

                if (nodeHealth.Status == NodeHealthStatus.Unknown || nodeHealth.Status == NodeHealthStatus.Dead)

                {

                    nodeHealth.Status = NodeHealthStatus.Healthy;

                }

                await _healthRepo.SaveNodeHealthAsync(nodeHealth);

            }

            else

            {

                nodeHealth.SpeedMbps = 0.0;

                nodeHealth.Status = NodeHealthStatus.Dead;

                nodeHealth.LastFailureAt = DateTime.UtcNow;

                nodeHealth.LastFailureReason = "Скорость 0 Mbps (нет передачи данных)";

                nodeHealth.LastFailureType = ProbeFailureType.HttpTimeout;

                nodeHealth.ConsecutiveFailures++;

                await _healthRepo.SaveNodeHealthAsync(nodeHealth);

                await _quarantineService.RecordFailureAsync(nodeId, ProbeFailureType.HttpTimeout, "Скорость 0 Mbps (нет передачи данных)");

            }

        }

        catch

        {

        }

    }



    private async Task<bool> PersistProbeSamplesAndHealthAsync(IReadOnlyList<NodeHealthSample> samples, IReadOnlyDictionary<string, ProxyNodeItemViewModel> nodeMap)

    {

        if (samples.Count == 0)

        {

            return true;

        }



        Dictionary<string, (ProxyNode DomainNode, double SpeedVal)> nodeData = nodeMap.ToDictionary((KeyValuePair<string, ProxyNodeItemViewModel> p) => p.Key, (KeyValuePair<string, ProxyNodeItemViewModel> p) => (DomainNode: p.Value.DomainNode, SpeedVal: p.Value.SpeedVal));

        try

        {

            await Task.Run(async () =>

            {

                await _healthRepo.AddSamplesBatchAsync(samples);

                List<NodeHealth> healthList = new List<NodeHealth>();

                foreach (IGrouping<string, NodeHealthSample> group in

                    from s in samples

                    group s by s.NodeId)

                {

                    if (nodeData.TryGetValue(group.Key, out var nodeItem))

                    {

                        IReadOnlyList<NodeHealthSample> recentSamples = await _healthRepo.GetRecentSamplesAsync(group.Key, TimeSpan.FromHours(24));

                        NodeHealth nodeHealth = await _healthRepo.GetNodeHealthAsync(group.Key);

                        NodeHealth nodeHealth2 = _aggregator.AggregateSamples(group.Key, recentSamples, nodeHealth);

                        NodeScoreBreakdown nodeScoreBreakdown = _scoringEngine.CalculateScore(nodeItem.DomainNode, nodeHealth2, recentSamples);

                        nodeHealth2.Score = nodeScoreBreakdown.Score;

                        nodeHealth2.Confidence = nodeScoreBreakdown.Confidence;

                        NodeHealth nodeHealth3 = nodeHealth2;

                        DateTime? lastTestedAt = nodeHealth3.LastTestedAt;

                        lastTestedAt.GetValueOrDefault();

                        if (!lastTestedAt.HasValue)

                        {

                            DateTime utcNow = DateTime.UtcNow;

                            nodeHealth3.LastTestedAt = utcNow;

                        }



                        if (nodeItem.SpeedVal > 0.0)

                        {

                            nodeHealth2.SpeedMbps = nodeItem.SpeedVal;

                        }

                        else if (nodeHealth != null && nodeHealth.SpeedMbps > 0.0 && nodeHealth2.SpeedMbps <= 0.0)

                        {

                            nodeHealth2.SpeedMbps = nodeHealth.SpeedMbps;

                        }



                        healthList.Add(nodeHealth2);

                        nodeItem = default;

                    }

                }



                await _healthRepo.SaveNodeHealthBatchAsync(healthList);

            });

            return true;

        }

        catch (Exception ex)

        {

            StatusMessage = "Проверка завершилась, но состояние серверов не сохранилось: " + ex.Message;

            return false;

        }

    }



    private static void PreserveSpeedOrSet(ProxyNodeItemViewModel node, string fallbackText)

    {

        if (node.SpeedVal > 0.0)

        {

            node.Speed = FormatMeasuredSpeed(node.SpeedVal);

            return;

        }



        node.Speed = fallbackText;

        node.SpeedVal = -1.0;

    }



    private static bool IsDeadNodeStatus(string? status)

    {

        switch (status)

        {

            case "Недоступен":

            case "Карантин":

            case "Ошибка":

            case "Dead":

            case "Quarantined":

            case "Не отвечает":

                return true;

            default:

                return false;

        }

    }



    private async Task<int> PurgeNodesAfterProbeResultsAsync(IEnumerable<NodeProbeResult> results, IReadOnlyDictionary<string, ProxyNodeItemViewModel> nodeMap)

    {

        IReadOnlyList<string> failedNodeIds = ProbeOutcomePolicy.GetFailedNodeIds(results);

        if (failedNodeIds.Count == 0)

        {

            return 0;

        }



        IEnumerable<ProxyNodeItemViewModel> nodes = (

            from id in failedNodeIds

            select nodeMap.GetValueOrDefault(id)into n

                where n != null

                select n).Cast<ProxyNodeItemViewModel>();

        return await PurgeDeadNodesInternalAsync(nodes);

    }



    private async Task<int> PurgeDeadNodesInternalAsync(IEnumerable<ProxyNodeItemViewModel> nodes)

    {

        List<ProxyNodeItemViewModel> deadList = (

            from n in nodes

            group n by n.Id into g

                select g.First()into n

                    where _connectionCoordinator.CurrentStatus.ActiveNode?.Id != n.Id

                    select n).ToList();

        if (deadList.Count == 0)

        {

            return 0;

        }



        await new SqliteNodeMaintenance(_bootstrap).DeleteNodesAsync(deadList.Select((ProxyNodeItemViewModel n) => n.Id));

        await DispatchToUiAsync(() =>

        {

            foreach (ProxyNodeItemViewModel item in deadList)

            {

                Nodes.Remove(item);

                FilteredNodes.Remove(item);

                if (SelectedNode?.Id == item.Id)

                {

                    IsNodeDetailOpen = false;

                    SelectedNode = null;

                }

            }



            RecalculateNodeCounts();

            RebuildCountryChoices();

            ApplyNodeFilters();

        });

        return deadList.Count;

    }



    [RelayCommand(CanExecute = "CanEditServers")]

    public async Task DeleteDeadNodesAsync()

    {

        if (!CanEditServers)

        {

            return;

        }



        List<ProxyNodeItemViewModel> list = Nodes.Where((ProxyNodeItemViewModel n) => IsDeadNodeStatus(n.Status) || n.Latency == "-1" || n.Status == "Недоступен" || (n.SpeedVal == 0.0 && n.HasMeasuredHealth)).ToList();

        if (list.Count == 0)

        {

            StatusMessage = "Неработающих серверов для удаления не найдено.";

            return;

        }



        try

        {

            int value = await PurgeDeadNodesInternalAsync(list);

            StatusMessage = $"Удалено неработающих серверов: {value}.";

            ShowToast("Очистка узлов", $"Удалено неработающих серверов: {value}.", NotificationSeverity.Info);

        }

        catch (Exception ex)

        {

            StatusMessage = "Ошибка удаления серверов: " + ex.Message;

        }

    }



    [RelayCommand(CanExecute = "CanEditServers")]

    public async Task DeleteNodeAsync(object? parameter)

    {

        if (!CanEditServers)

        {

            return;

        }



        List<ProxyNodeItemViewModel> targetNodes = new List<ProxyNodeItemViewModel>();

        if (parameter is ProxyNodeItemViewModel item)

        {

            targetNodes.Add(item);

        }

        else if (parameter is IEnumerable source)

        {

            targetNodes.AddRange(source.OfType<ProxyNodeItemViewModel>());

        }



        if (targetNodes.Count == 0 && SelectedNode != null)

        {

            targetNodes.Add(SelectedNode);

        }



        if (targetNodes.Count == 0)

        {

            return;

        }



        string activeId = _connectionCoordinator.CurrentStatus.ActiveNode?.Id;

        if (IsConnected && !string.IsNullOrEmpty(activeId))

        {

            targetNodes.RemoveAll((ProxyNodeItemViewModel n) => n.Id == activeId);

        }



        if (targetNodes.Count == 0)

        {

            return;

        }



        try

        {

            await new SqliteNodeMaintenance(_bootstrap).DeleteNodesAsync(targetNodes.Select((ProxyNodeItemViewModel n) => n.Id));

            foreach (ProxyNodeItemViewModel item2 in targetNodes)

            {

                Nodes.Remove(item2);

                FilteredNodes.Remove(item2);

                if (SelectedNode?.Id == item2.Id)

                {

                    IsNodeDetailOpen = false;

                    SelectedNode = null;

                }

            }



            RecalculateNodeCounts();

            RebuildCountryChoices();

            HasNoFilteredNodes = FilteredNodes.Count == 0;

            if (!IsTesting)

            {

                StatusMessage = ((targetNodes.Count == 1) ? ("Сервер '" + targetNodes[0].DisplayName + "' удалён.") : $"Удалено серверов: {targetNodes.Count}.");

            }

        }

        catch (Exception ex)

        {

            StatusMessage = "Ошибка удаления серверов: " + ex.Message;

        }

    }



    [RelayCommand]

    public async Task CancelTestingAsync()

    {

        if (IsAnyTestingRunning)

        {

            StatusMessage = "Отмена тестирования...";

            _testCts?.Cancel();

            await _healthEngine.CancelAsync();

        }

    }



    [RelayCommand]

    private void OpenAddSubModal()

    {

        SubscriptionFormError = string.Empty;

        EditingSubscriptionId = null;

        SubModalTitle = "Добавить подписку";

        SubModalSubmitText = "Добавить";

        NewSubName = $"Подписка {Subscriptions.Count + 1}";

        NewSubUrl = string.Empty;

        NewSubFetchMode = "Auto";

        NewSubUpdateIntervalMinutes = 0;

        AddSubFormatPreviewText = "Формат: Ожидание ввода ссылки...";

        AddSubPreviewDetailsText = "Вставьте ссылку подписки для предпросмотра";

        IsAddSubPreviewReady = false;

        IsAddSubModalOpen = true;

    }



    [RelayCommand]

    public async Task OpenEditSubModalAsync(SubscriptionItemViewModel? item)

    {

        SubscriptionFormError = string.Empty;

        if (item != null)

        {

            Subscription subscription = await _repository.GetSubscriptionByIdAsync(item.Id);

            if (subscription != null)

            {

                EditingSubscriptionId = subscription.Id;

                SubModalTitle = "Редактировать подписку";

                SubModalSubmitText = "Сохранить";

                NewSubName = subscription.Name;

                NewSubUrl = subscription.Url;

                NewSubFetchMode = subscription.FetchMode switch

                {

                    SubscriptionFetchMode.Direct => "Direct",

                    SubscriptionFetchMode.Proxy => "Proxy",

                    _ => "Auto",

                };

                NewSubUpdateIntervalMinutes = Math.Max(0, subscription.UpdateIntervalMinutes);

                OnNewSubUrlChanged(subscription.Url);

                IsAddSubModalOpen = true;

            }

        }

    }



    [RelayCommand]

    private void SelectSubFetchMode(string mode)

    {

        NewSubFetchMode = mode;

    }



    [RelayCommand]

    private void CloseAddSubModal()

    {

        IsAddSubModalOpen = false;

    }



    [RelayCommand]

    private void DetectSubFormat()

    {

        if (string.IsNullOrWhiteSpace(NewSubUrl))

        {

            AddSubFormatPreviewText = "Формат: Ссылка не указана";

            IsAddSubPreviewReady = false;

            return;

        }



        string text = NewSubUrl.Trim();

        if (text.Contains("clash", StringComparison.OrdinalIgnoreCase) || text.EndsWith(".yaml") || text.EndsWith(".yml"))

        {

            AddSubFormatPreviewText = "Формат: Clash / Mihomo YAML";

            AddSubPreviewDetailsText = "Автоматическое распознавание узлов Shadowsocks, VMess, Trojan, Hysteria 2";

        }

        else if (text.Contains("sing-box", StringComparison.OrdinalIgnoreCase) || text.EndsWith(".json"))

        {

            AddSubFormatPreviewText = "Формат: sing-box JSON Outbounds";

            AddSubPreviewDetailsText = "Автоматическое распознавание VLESS Reality, TUIC, Hysteria 2";

        }

        else

        {

            AddSubFormatPreviewText = "Формат: V2Ray / Base64 Subscription Feed";

            AddSubPreviewDetailsText = "Стандартный Base64 список узлов (vless://, vmess://, ss://, trojan://)";

        }



        IsAddSubPreviewReady = true;

    }



    [RelayCommand]

    public async Task AddSubscriptionAsync()

    {

        if (IsBusy) return;

        SubscriptionFormError = SubscriptionFormValidation.Validate(NewSubUrl, NewSubUpdateIntervalMinutes);

        if (!string.IsNullOrEmpty(SubscriptionFormError))

        {

            StatusMessage = SubscriptionFormError;

            return;

        }



        SubscriptionFetchMode subscriptionFetchMode;

        switch (NewSubFetchMode)

        {

            case "Direct":

            case "Напрямую":

                subscriptionFetchMode = SubscriptionFetchMode.Direct;

                break;

            case "Proxy":

            case "Через VPN":

                subscriptionFetchMode = SubscriptionFetchMode.Proxy;

                break;

            default:

                subscriptionFetchMode = SubscriptionFetchMode.Auto;

                break;

        }



        SubscriptionFetchMode fetchMode = subscriptionFetchMode;

        int interval = NewSubUpdateIntervalMinutes;

        string name = (string.IsNullOrWhiteSpace(NewSubName) ? $"Подписка {Subscriptions.Count + 1}" : NewSubName.Trim());

        IsBusy = true;

        try

        {

            if (!string.IsNullOrEmpty(EditingSubscriptionId))

            {

                Subscription subscription = await _repository.GetSubscriptionByIdAsync(EditingSubscriptionId);

                if (subscription != null)

                {

                    subscription.Name = name;

                    subscription.Url = NewSubUrl.Trim();

                    subscription.FetchMode = fetchMode;

                    subscription.UpdateIntervalMinutes = interval;

                    subscription.NextUpdateAt = ((interval > 0) ? new DateTime? (DateTime.UtcNow.AddMinutes(interval)) : ((DateTime? )null));

                    await _repository.UpdateSubscriptionAsync(subscription);

                    await ReloadSubscriptionsAsync();

                    StatusMessage = $"Подписка '{name}' сохранена (авто-обновление: {((interval > 0) ? $"{interval} мин" : "Выкл")}).";

                    IsAddSubModalOpen = false;

                    return;

                }



                SubscriptionFormError = "Подписка уже удалена. Закройте форму и обновите список подписок.";

                StatusMessage = SubscriptionFormError;

                return;

            }



            Subscription sub = new Subscription

            {

                Name = name,

                Url = NewSubUrl.Trim(),

                Enabled = true,

                FetchMode = fetchMode,

                UpdateIntervalMinutes = interval,

                NextUpdateAt = ((interval > 0) ? new DateTime? (DateTime.UtcNow.AddMinutes(interval)) : ((DateTime? )null))

            };

            StatusMessage = "Синхронизация подписки '" + name + "'...";

            await _repository.AddSubscriptionAsync(sub);

            SubscriptionSyncResult syncResult = await _syncService.SyncSubscriptionAsync(sub.Id);

            await ReloadSubscriptionsAsync();

            await ReloadNodesAsync();

            if (syncResult.IsSuccess)

            {

                IsAddSubModalOpen = false;

                List<ProxyNodeItemViewModel> list = Nodes.Where((ProxyNodeItemViewModel n) => n.DomainNode.SubscriptionId == sub.Id).ToList();

                StatusMessage = $"Подписка '{name}' добавлена: {syncResult.ImportedNodeCount} серверов.";

            }

            else
            {
                StatusMessage = ((!string.IsNullOrWhiteSpace(syncResult.ErrorMessage)) ? syncResult.ErrorMessage : $"Не удалось загрузить подписку '{name}' ({syncResult.ErrorType}).");
                SubscriptionFormError = StatusMessage + " Подписка сохранена, но загрузка не удалась — проверьте URL или выберите режим «Через VPN».";
                EditingSubscriptionId = sub.Id;
                SubModalTitle = "Редактировать подписку";
                SubModalSubmitText = "Сохранить и повторить";
                IsAddSubModalOpen = true;
            }

        }

        catch (Exception ex)

        {

            StatusMessage = "Ошибка сохранения: " + ex.Message;

            SubscriptionFormError = "Не удалось сохранить подписку. Проверьте данные и повторите попытку.";

        }

        finally

        {

            IsBusy = false;

        }

    }



    [RelayCommand]

    public async Task ImportFromClipboardAsync()

    {

        if (IsBusy) return;

        try

        {

            if (!TryGetClipboardText(out string clipboardText))
            {
                StatusMessage = "Буфер обмена занят другим приложением. Повторите попытку.";
                return;
            }
            await ImportTextAsync(clipboardText);

        }

        catch (Exception)

        {

            StatusMessage = "Не удалось прочитать или импортировать текст из буфера. Повторите попытку.";

        }

    }



    internal async Task ImportTextAsync(string text)

    {

        if (IsBusy) return;

        try

        {

            if (string.IsNullOrWhiteSpace(text))

            {

                StatusMessage = "Буфер обмена пуст.";

                return;

            }



            text = text.Trim();

            if (Uri.TryCreate(text, UriKind.Absolute, out Uri result) && (result.Scheme == "http" || result.Scheme == "https"))

            {

                OpenAddSubModal();

                NewSubUrl = text;

                StatusMessage = "Обнаружена ссылка на подписку. Проверьте данные и сохраните.";

                return;

            }



            SubscriptionParseResult subscriptionParseResult = _subscriptionParser.Parse(text, "Буфер обмена");

            if (subscriptionParseResult.Nodes.Count == 0)

            {

                StatusMessage = "В буфере не найдено поддерживаемых узлов: vless/vmess/ss/trojan/hy2/tuic, Clash YAML, sing-box JSON или GXBRIEL JSON.";

                return;

            }



            IsBusy = true;

            StatusMessage = $"Импорт {subscriptionParseResult.Nodes.Count} узлов из буфера обмена...";

            int value = await ImportParsedNodesAsync(subscriptionParseResult);

            StatusMessage = $"Импортировано {value} серверов из буфера обмена.";

        }

        catch (Exception)

        {

            StatusMessage = "Не удалось импортировать данные из буфера. Проверьте формат и повторите попытку.";

        }

        finally

        {

            IsBusy = false;

        }

    }



    [RelayCommand]

    public async Task ImportFromFileAsync()

    {

        _ = 1;

        try

        {

            OpenFileDialog dialog = new OpenFileDialog

            {

                Title = "Импорт серверов",

                Filter = "Proxy configs (*.txt;*.json;*.yaml;*.yml)|*.txt;*.json;*.yaml;*.yml|JSON (*.json)|*.json|YAML (*.yaml;*.yml)|*.yaml;*.yml|All files (*.*)|*.*",

                CheckFileExists = true,

                Multiselect = false

            };

            if (dialog.ShowDialog() != true)

            {

                return;

            }



            string text = await File.ReadAllTextAsync(dialog.FileName);

            if (string.IsNullOrWhiteSpace(text))

            {

                StatusMessage = "Выбранный файл пуст.";

                return;

            }



            string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(dialog.FileName);

            SubscriptionParseResult subscriptionParseResult = _subscriptionParser.Parse(text.Trim(), fileNameWithoutExtension);

            if (subscriptionParseResult.Nodes.Count == 0)

            {

                StatusMessage = "В файле не найдено поддерживаемых узлов: vless/vmess/ss/trojan/hy2/tuic, Clash YAML, sing-box JSON или GXBRIEL JSON.";

                return;

            }



            IsBusy = true;

            StatusMessage = $"Импорт {subscriptionParseResult.Nodes.Count} узлов из файла...";

            int value = await ImportParsedNodesAsync(subscriptionParseResult);

            StatusMessage = $"Импортировано {value} серверов из файла '{Path.GetFileName(dialog.FileName)}'.";

        }

        catch (Exception ex)

        {

            StatusMessage = "Ошибка импорта файла: " + ex.Message;

        }

        finally

        {

            IsBusy = false;

        }

    }



    [RelayCommand]

    public async Task ExportServersJsonAsync(object? parameter = null)

    {

        List<ProxyNodeItemViewModel> targetNodes = ResolveNodeSelection(parameter, fallbackToFiltered: true);

        await ExportServersJsonCoreAsync(targetNodes, "servers", "Экспорт серверов GXBRIEL JSON");

    }



    [RelayCommand]

    public async Task ExportWorkingServersJsonAsync()

    {

        List<ProxyNodeItemViewModel> targetNodes = (

            from n in (FilteredNodes.Count > 0) ? FilteredNodes : Nodes

            where n.Status == "Работает" && n.HasMeasuredHealth

            orderby n.LatencyVal, n.SpeedVal descending

            select n).ToList();

        await ExportServersJsonCoreAsync(targetNodes, "working-servers", "Экспорт рабочих серверов GXBRIEL JSON");

    }



    private async Task ExportServersJsonCoreAsync(IReadOnlyList<ProxyNodeItemViewModel> targetNodes, string fileSuffix, string title)

    {

        _ = 1;

        try

        {

            if (targetNodes.Count == 0)

            {

                StatusMessage = "Нет серверов для экспорта.";

                return;

            }



            SaveFileDialog dialog = new SaveFileDialog

            {

                Title = title,

                Filter = "GXBRIEL JSON (*.json)|*.json|All files (*.*)|*.*",

                FileName = $"gxbriel-vpn-{fileSuffix}-{DateTime.Now:yyyyMMdd-HHmm}.json",

                AddExtension = true,

                DefaultExt = ".json"

            };

            if (dialog.ShowDialog() != true)

            {

                return;

            }



            var allDbNodes = (await _repository.GetAllNodesAsync()).ToDictionary(n => n.Id, StringComparer.Ordinal);
            List<object> exportNodes = new List<object>();

            foreach (ProxyNodeItemViewModel item in targetNodes)
            {
                ProxyNode proxyNode = allDbNodes.TryGetValue(item.Id, out var found) ? found : item.DomainNode;

                exportNodes.Add(new { protocol = proxyNode.Protocol.ToString(), displayName = proxyNode.DisplayName, remark = proxyNode.Remark, customRemark = proxyNode.CustomRemark, address = proxyNode.Address, port = proxyNode.Port, userId = proxyNode.UserId, password = proxyNode.Password, security = proxyNode.Security.ToString(), flow = proxyNode.Flow, transport = proxyNode.Transport.ToString(), host = proxyNode.Host, sni = proxyNode.Sni, fingerprintTls = proxyNode.FingerprintTls, publicKey = proxyNode.PublicKey, shortId = proxyNode.ShortId, spiderX = proxyNode.SpiderX, path = proxyNode.Path, serviceName = proxyNode.ServiceName, alpn = proxyNode.Alpn, alterId = proxyNode.AlterId, ssMethod = proxyNode.SsMethod, plugin = proxyNode.Plugin, pluginOpts = proxyNode.PluginOpts, obfsType = proxyNode.ObfsType, obfsPassword = proxyNode.ObfsPassword, headerType = proxyNode.HeaderType, congestionControl = proxyNode.CongestionControl, udpRelayMode = proxyNode.UdpRelayMode, insecure = proxyNode.Insecure, ports = proxyNode.Ports, hopInterval = proxyNode.HopInterval, upMbps = proxyNode.UpMbps, downMbps = proxyNode.DownMbps, countryCode = proxyNode.CountryCode, sourceUri = proxyNode.SourceUri, isFavorite = proxyNode.IsFavorite, isExcluded = proxyNode.IsExcluded });

            }



            string contents = JsonSerializer.Serialize(new { format = "gxbriel-vpn-nodes-v1", exportedAtUtc = DateTime.UtcNow, app = "GXBRIEL_VPN", count = exportNodes.Count, selection = fileSuffix, nodes = exportNodes }, new JsonSerializerOptions { WriteIndented = true });

            await File.WriteAllTextAsync(dialog.FileName, contents, Encoding.UTF8);

            StatusMessage = $"Экспортировано серверов: {exportNodes.Count}. Файл: {Path.GetFileName(dialog.FileName)}";

        }

        catch (Exception ex)

        {

            StatusMessage = "Ошибка экспорта JSON: " + ex.Message;

        }

    }



    private async Task<int> ImportParsedNodesAsync(SubscriptionParseResult parseResult)

    {

        Subscription importSub = (await _repository.GetAllSubscriptionsAsync()).FirstOrDefault((Subscription s) =>

        {

            bool flag = s.Name == "Импортированные узлы";

            if (!flag)

            {

                string url = s.Url;

                bool flag2 = ((url == "clipboard://import" || url == "local://import") ? true : false);

                flag = flag2;

            }



            return flag;

        });

        if (importSub == null)

        {

            importSub = new Subscription

            {

                Name = "Импортированные узлы",

                Url = "local://import",

                Enabled = true

            };

            await _repository.AddSubscriptionAsync(importSub);

        }



        int imported = 0;

        foreach (ProxyNode node in parseResult.Nodes)

        {

            try

            {

                await _repository.AddNodeAsync(node, importSub.Id);

                imported++;

            }

            catch

            {

            }

        }



        await ReloadSubscriptionsAsync();

        await ReloadNodesAsync();

        return imported;

    }



    private List<ProxyNodeItemViewModel> ResolveNodeSelection(object? parameter, bool fallbackToFiltered)

    {

        List<ProxyNodeItemViewModel> list = new List<ProxyNodeItemViewModel>();

        if (parameter is ProxyNodeItemViewModel item)

        {

            list.Add(item);

        }

        else if (parameter is IEnumerable source)

        {

            list.AddRange(source.OfType<ProxyNodeItemViewModel>());

        }



        if (list.Count > 1)

        {

            return list.GroupBy(n => n.Id).Select(g => g.First()).ToList();

        }



        if (fallbackToFiltered)

        {

            return ((FilteredNodes.Count > 0) ? FilteredNodes : Nodes).ToList();

        }



        if (list.Count == 0 && SelectedNode != null)

        {

            list.Add(SelectedNode);

        }



        return list.GroupBy(n => n.Id).Select(g => g.First()).ToList();

    }



    [RelayCommand]

    public async Task SyncAllSubscriptionsAsync()

    {

        if (IsBusy || IsAnyTestingRunning)
        {
            return;
        }

        IsBusy = true;

        StatusMessage = "Синхронизация всех подписок из источников...";

        try

        {

            foreach (Subscription s in await _repository.GetAllSubscriptionsAsync())
            {
                if (SubscriptionItemViewModel.IsLocalSubscriptionUrl(s.Url))
                {
                    continue;
                }

                s.ETag = null;
                s.LastModified = null;
                await _repository.UpdateSubscriptionAsync(s);
                await _syncService.SyncSubscriptionAsync(s.Id);
            }



            await ReloadSubscriptionsAsync();

            await ReloadNodesAsync();

            StatusMessage = $"Синхронизация завершена. Всего серверов: {Nodes.Count}.";

        }

        catch (Exception ex)

        {

            StatusMessage = "Ошибка синхронизации: " + ex.Message;

        }

        finally

        {

            IsBusy = false;

        }

    }



    [RelayCommand]

    public async Task DeleteSubscriptionAsync(SubscriptionItemViewModel? item)

    {

        if (item == null || IsBusy || IsAnyTestingRunning)
        {
            return;
        }

        try

        {

            IsBusy = true;

            await _repository.DeleteSubscriptionAsync(item.Id);

            await ReloadSubscriptionsAsync();

            await ReloadNodesAsync();

            StatusMessage = "Подписка '" + item.Name + "' удалена.";

        }

        catch (Exception ex)

        {

            StatusMessage = "Ошибка удаления подписки: " + ex.Message;

        }

        finally

        {

            IsBusy = false;

        }

    }



    [RelayCommand]

    public async Task SyncSingleSubscriptionAsync(SubscriptionItemViewModel? item)

    {

        if (item == null || IsBusy || IsAnyTestingRunning)
        {
            return;
        }

        if (item.IsLocalOnly)
        {
            StatusMessage = "Локально импортированные узлы не требуют синхронизации по URL.";
            return;
        }



        try

        {

            IsBusy = true;

            StatusMessage = "Обновление подписки '" + item.Name + "'...";

            Subscription subscription = await _repository.GetSubscriptionByIdAsync(item.Id);

            if (subscription != null)

            {

                subscription.ETag = null;

                subscription.LastModified = null;

                await _repository.UpdateSubscriptionAsync(subscription);

            }



            var syncResult = await _syncService.SyncSubscriptionAsync(item.Id);
            if (!syncResult.IsSuccess)
            {
                StatusMessage = $"Не удалось обновить подписку ({syncResult.ErrorType}). Сохранён предыдущий список серверов.";
                await ReloadSubscriptionsAsync();
                return;
            }

            await ReloadSubscriptionsAsync();

            await ReloadNodesAsync();

            List<ProxyNodeItemViewModel> list = Nodes.Where((ProxyNodeItemViewModel n) => n.DomainNode.SubscriptionId == item.Id).ToList();

            StatusMessage = $"Обновление подписки завершено. Всего серверов: {list.Count}.";

        }

        catch (Exception ex)

        {

            StatusMessage = "Ошибка обновления подписки: " + ex.Message;

        }

        finally

        {

            IsBusy = false;

        }

    }



    private void ReloadProfileApplications(RoutingProfile profile)
    {
        ProfileApplications.Clear();
        foreach (var app in profile.Applications.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            ProfileApplications.Add(app);
        }
    }

    private void RefreshGeoResourcesStatus()
    {
        try
        {
            var geoIp = _routingResourceProvider.IsGeoIpAvailable();
            var geoSite = _routingResourceProvider.IsGeoSiteAvailable();
            var mmdb = _routingResourceProvider.IsMmdbAvailable();
            int ready = (geoIp ? 1 : 0) + (geoSite ? 1 : 0) + (mmdb ? 1 : 0);
            GeoResourcesStatusText = ready == 3
                ? "Geo-базы: все готовы (GeoIP · GeoSite · Country.mmdb)"
                : ready == 0
                    ? "Geo-базы: не загружены (используются встроенные домены и удалённые правила)"
                    : $"Geo-базы: {ready}/3 установлены (GeoIP: {(geoIp ? "✓" : "✕")} · GeoSite: {(geoSite ? "✓" : "✕")} · MMDB: {(mmdb ? "✓" : "✕")})";
        }
        catch
        {
            GeoResourcesStatusText = "Geo-базы: статус недоступен";
        }
    }

    [RelayCommand]
    public async Task LoadDiscoveredAppsAsync()
    {
        if (IsLoadingApps) return;
        IsLoadingApps = true;
        AppRoutingFeedback = "Поиск запущенных и установленных приложений...";
        try
        {
            var runningTask = _appDiscoveryService.GetRunningApplicationsAsync();
            var wellKnownTask = _appDiscoveryService.GetWellKnownApplicationsAsync();
            await Task.WhenAll(runningTask, wellKnownTask);

            var combined = runningTask.Result
                .Concat(wellKnownTask.Result)
                .GroupBy(a => a.ExecutableName, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderByDescending(a => a.IsRunning)
                .ThenBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            AvailableApps.Clear();
            foreach (var app in combined) AvailableApps.Add(app);
            if (SelectedDiscoveredApp == null && AvailableApps.Count > 0)
            {
                SelectedDiscoveredApp = AvailableApps[0];
            }
            AppRoutingFeedback = $"Найдено приложений: {AvailableApps.Count}.";
        }
        catch (Exception ex)
        {
            AppRoutingFeedback = "Ошибка поиска приложений: " + ex.Message;
        }
        finally
        {
            IsLoadingApps = false;
        }
    }

    [RelayCommand]
    public async Task AddProfileApplicationAsync()
    {
        string rawName = !string.IsNullOrWhiteSpace(CustomAppExecutableInput)
            ? CustomAppExecutableInput.Trim()
            : SelectedDiscoveredApp?.ExecutableName ?? string.Empty;

        if (string.IsNullOrWhiteSpace(rawName))
        {
            AppRoutingFeedback = "Выберите приложение из списка или введите имя .exe (например, discord.exe).";
            return;
        }

        var exeName = Path.GetFileName(rawName);
        if (!exeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exeName += ".exe";
        var displayName = !string.IsNullOrWhiteSpace(CustomAppExecutableInput)
            ? Path.GetFileNameWithoutExtension(exeName)
            : (SelectedDiscoveredApp?.DisplayName ?? Path.GetFileNameWithoutExtension(exeName));

        try
        {
            var profile = await _routingRepo.GetDefaultProfileAsync();
            var target = string.Equals(CustomAppTarget, "Direct", StringComparison.OrdinalIgnoreCase)
                ? RoutingTarget.Direct
                : RoutingTarget.Proxy;

            var existing = profile.Applications.FirstOrDefault(a =>
                string.Equals(a.ExecutableName, exeName, StringComparison.OrdinalIgnoreCase));
            var appRule = new RoutingApplication
            {
                Id = existing?.Id ?? Guid.NewGuid().ToString("N")[..12],
                ProfileId = profile.Id,
                DisplayName = displayName,
                ExecutableName = exeName,
                ExecutablePath = SelectedDiscoveredApp?.ExecutablePath,
                Target = target,
                IsEnabled = true
            };

            await _routingRepo.SaveApplicationAsync(appRule);
            profile.Applications.RemoveAll(a => a.Id == appRule.Id);
            profile.Applications.Add(appRule);
            ReloadProfileApplications(profile);
            CustomAppExecutableInput = string.Empty;
            AppRoutingFeedback = $"✓ Приложение '{exeName}' добавлено ({(target == RoutingTarget.Proxy ? "через VPN" : "напрямую")}).";
            if (IsConnected && ConnectionMode == ConnectionMode.Tun)
            {
                await _connectionCoordinator.SetRoutingProfileAsync(profile.Id);
            }
        }
        catch (Exception ex)
        {
            AppRoutingFeedback = "Ошибка добавления приложения: " + ex.Message;
        }
    }

    [RelayCommand]
    public async Task ToggleProfileApplicationAsync(RoutingApplication? app)
    {
        if (app == null) return;
        try
        {
            app.IsEnabled = !app.IsEnabled;
            await _routingRepo.SaveApplicationAsync(app);
            var profile = await _routingRepo.GetDefaultProfileAsync();
            ReloadProfileApplications(profile);
            AppRoutingFeedback = $"Приложение '{app.ExecutableName}': {(app.IsEnabled ? "включено" : "отключено")}.";
            if (IsConnected && ConnectionMode == ConnectionMode.Tun)
            {
                await _connectionCoordinator.SetRoutingProfileAsync(profile.Id);
            }
        }
        catch (Exception ex)
        {
            AppRoutingFeedback = "Ошибка обновления приложения: " + ex.Message;
        }
    }

    [RelayCommand]
    public async Task RemoveProfileApplicationAsync(RoutingApplication? app)
    {
        if (app == null) return;
        try
        {
            await _routingRepo.DeleteApplicationAsync(app.Id);
            var profile = await _routingRepo.GetDefaultProfileAsync();
            profile.Applications.RemoveAll(a => a.Id == app.Id);
            ReloadProfileApplications(profile);
            AppRoutingFeedback = $"Приложение '{app.ExecutableName}' удалено.";
            if (IsConnected && ConnectionMode == ConnectionMode.Tun)
            {
                await _connectionCoordinator.SetRoutingProfileAsync(profile.Id);
            }
        }
        catch (Exception ex)
        {
            AppRoutingFeedback = "Ошибка удаления приложения: " + ex.Message;
        }
    }

    private async Task ReloadCustomDomainRulesAsync(string profileId)
    {
        var rules = await _routingRepo.GetRulesByProfileIdAsync(profileId);
        CustomDomainRules.Clear();
        foreach (var rule in rules.Where(r => r.IsUserCustom || r.Description?.StartsWith("Custom ") == true))
        {
            var label = rule.Target switch
            {
                RoutingTarget.Proxy => "Через VPN",
                RoutingTarget.Block => "Блокировать",
                _ => "Напрямую"
            };
            CustomDomainRules.Add(new CustomDomainRuleItem(rule.Id, rule.MatchValue, label));
        }
    }

    [RelayCommand]
    public async Task ExplainRouteAsync()
    {
        if (string.IsNullOrWhiteSpace(ExplainDomainInput))
        {
            return;
        }

        if (!RoutingDomainInput.TryNormalizeExplainTarget(ExplainDomainInput, out var normalizedTarget))
        {
            ExplainIsError = true;
            ExplainHasQuickDomain = false;
            _lastExplainedDomain = string.Empty;
            ExplainTargetText = "Некорректный адрес";
            ExplainReasonText = "Введите домен (youtube.com), URL (https://site.com) или IP (192.168.1.1).";
            ExplainStepsText = string.Empty;
            IsExplainResultVisible = true;
            return;
        }

        try
        {
            RoutingProfile profile = await _routingRepo.GetDefaultProfileAsync();
            var proc = string.IsNullOrWhiteSpace(ExplainProcessInput) ? null : ExplainProcessInput.Trim();
            RoutingExplainResult routingExplainResult = _routingDecisionEngine.ExplainRoute(normalizedTarget, proc, profile);
            ExplainIsError = false;
            ExplainTargetText = routingExplainResult.Decision.Target switch
            {
                RoutingTarget.Direct => "НАПРЯМУЮ (Direct)",
                RoutingTarget.Proxy => "ЧЕРЕЗ VPN (Proxy)",
                RoutingTarget.Block => "ЗАБЛОКИРОВАНО (Block)",
                _ => routingExplainResult.Decision.Target.ToString().ToUpperInvariant(),
            };
            ExplainReasonText = routingExplainResult.Decision.Reason;
            ExplainStepsText = string.Join(Environment.NewLine, routingExplainResult.EvaluationSteps);
            var hostCandidate = normalizedTarget.Split(':')[0];
            if (RoutingDomainInput.TryNormalize(hostCandidate, out var quickDomain))
            {
                _lastExplainedDomain = quickDomain;
                ExplainHasQuickDomain = true;
            }
            else
            {
                _lastExplainedDomain = string.Empty;
                ExplainHasQuickDomain = false;
            }
            IsExplainResultVisible = true;
        }
        catch (Exception ex)
        {
            ExplainIsError = true;
            ExplainHasQuickDomain = false;
            ExplainTargetText = "Ошибка";
            ExplainReasonText = ex.Message;
            ExplainStepsText = string.Empty;
            IsExplainResultVisible = true;
        }
    }

    [RelayCommand]
    public async Task QuickAddExplainedDomainAsync(string target)
    {
        if (string.IsNullOrWhiteSpace(_lastExplainedDomain)) return;
        CustomDomainInput = _lastExplainedDomain;
        CustomDomainTarget = target;
        await AddCustomDomainRuleAsync();
    }

    [RelayCommand]
    public async Task AddCustomDomainRuleAsync()
    {
        string rawInput = CustomDomainInput?.Trim() ?? string.Empty;
        if (!RoutingDomainInput.TryNormalize(rawInput, out var domain))
        {
            if (Uri.TryCreate(rawInput, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host)
                && (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) || uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
                && RoutingDomainInput.TryNormalize(uri.Host, out var cleanedHost))
            {
                domain = cleanedHost;
                CustomDomainInput = cleanedHost;
            }
            else
            {
                CustomDomainIsError = true;
                CustomDomainFeedback = "Введите домен без пути и порта (например, site.com).";
                return;
            }
        }

        try
        {
            RoutingProfile routingProfile = await _routingRepo.GetDefaultProfileAsync();
            var rules = await _routingRepo.GetRulesByProfileIdAsync(routingProfile.Id);
            var existing = rules.FirstOrDefault(r => r.IsUserCustom && r.MatchType == RoutingMatchType.DomainSuffix
                && string.Equals(r.MatchValue, domain, StringComparison.OrdinalIgnoreCase));
            RoutingTarget target = CustomDomainTarget?.Trim() switch
            {
                var t when string.Equals(t, "Direct", StringComparison.OrdinalIgnoreCase) => RoutingTarget.Direct,
                var t when string.Equals(t, "Block", StringComparison.OrdinalIgnoreCase) => RoutingTarget.Block,
                _ => RoutingTarget.Proxy
            };

            RoutingRule newRule = new RoutingRule
            {
                Id = existing?.Id ?? Guid.NewGuid().ToString("N")[..12],
                ProfileId = routingProfile.Id,
                Description = "Custom " + domain,
                MatchType = RoutingMatchType.DomainSuffix,
                MatchValue = domain,
                Target = target,
                Priority = 900,
                IsEnabled = true,
                IsUserCustom = true
            };
            await _routingRepo.SaveRuleAsync(newRule);
            await ReloadCustomDomainRulesAsync(routingProfile.Id);
            IsExplainResultVisible = false;
            await _connectionCoordinator.SetRoutingProfileAsync(routingProfile.Id);
            CustomDomainInput = string.Empty;
            CustomDomainIsError = false;
            var targetLabel = target switch
            {
                RoutingTarget.Proxy => "через VPN",
                RoutingTarget.Block => "блокировка",
                _ => "напрямую"
            };
            CustomDomainFeedback = $"✓ Домен '{domain}' добавлен ({targetLabel}).";
        }
        catch (Exception ex)
        {
            CustomDomainIsError = true;
            CustomDomainFeedback = "Ошибка добавления: " + ex.Message;
        }
    }

    [RelayCommand]
    public async Task RemoveCustomDomainRuleAsync(CustomDomainRuleItem? item)
    {
        if (item == null)
        {
            return;
        }

        try
        {
            await _routingRepo.DeleteRuleAsync(item.RuleId);
            var profile = await _routingRepo.GetDefaultProfileAsync();
            await ReloadCustomDomainRulesAsync(profile.Id);
            IsExplainResultVisible = false;
            await _connectionCoordinator.SetRoutingProfileAsync(profile.Id);
            CustomDomainIsError = false;
            CustomDomainFeedback = "Правило для '" + item.Domain + "' удалено.";
        }
        catch (Exception ex)
        {
            CustomDomainIsError = true;
            CustomDomainFeedback = "Ошибка удаления: " + ex.Message;
        }
    }



    [RelayCommand]

    public async Task SelectAutomationPresetAsync(string preset)

    {

        SelectedAutomationPreset = preset;

        try

        {

            AutomationPreset preset2 = ((preset.Contains("Latency", StringComparison.OrdinalIgnoreCase) || preset.Contains("Низк", StringComparison.OrdinalIgnoreCase) || preset.Contains("пинг", StringComparison.OrdinalIgnoreCase))
                ? AutomationPreset.LowestLatency
                : ((preset.Contains("Stability", StringComparison.OrdinalIgnoreCase) || preset.Contains("Стабильн", StringComparison.OrdinalIgnoreCase))
                    ? AutomationPreset.MaximumStability
                    : ((preset.Contains("Manual", StringComparison.OrdinalIgnoreCase) || preset.Contains("Ручн", StringComparison.OrdinalIgnoreCase))
                        ? AutomationPreset.Manual
                        : AutomationPreset.Balanced)));

            AutomationSettings currentSettings = _automationCoordinator.GetCurrentSettings();

            currentSettings.Preset = preset2;

            await _automationCoordinator.UpdateSettingsAsync(currentSettings);
            _connectionCoordinator.ConfigureAutomationPolicy(_automationCoordinator.GetCurrentPolicy(), ExcludeDeadFromAuto);

            StatusMessage = "Выбран профиль автоматизации: " + preset;
        }
        catch (Exception ex)
        {
            StatusMessage = "Ошибка смены профиля автоматизации: " + ex.Message;
        }
    }

    private void StartPeriodicHealthTimer()
    {
        if (_disposed || _periodicHealthTimer != null) return;
        if (System.Windows.Application.Current?.Dispatcher == null) return;

        _periodicHealthTimer = new DispatcherTimer(DispatcherPriority.Background, System.Windows.Application.Current.Dispatcher)
        {
            Interval = TimeSpan.FromMinutes(15)
        };
        _periodicHealthTimer.Tick += async (_, _) =>
        {
            if (_disposed || IsExiting || !BackgroundHealthEnabled || IsAnyActivityRunning || IsConnecting)
            {
                return;
            }
            try
            {
                await Task.Run(() => _automationCoordinator.RunPeriodicHealthAsync(_disposeCts.Token)).ConfigureAwait(false);
            }
            catch { }
        };
        _periodicHealthTimer.Start();
    }



    [RelayCommand(CanExecute = nameof(CanRunSettingsMaintenance))]

    public async Task RunHousekeepingPreviewAsync()

    {

        try

        {

            IsBusy = true;

            StatusMessage = "Анализ данных для очистки...";
            HousekeepingPreview housekeepingPreview = await _housekeepingService.PreviewHousekeepingAsync();

            StringBuilder stringBuilder = new StringBuilder();

            stringBuilder.AppendLine("Обнаружено объектов для очистки:");

            StringBuilder stringBuilder2 = stringBuilder;

            StringBuilder stringBuilder3 = stringBuilder2;

            StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(30, 1, stringBuilder2);

            handler.AppendLiteral("• ");

            handler.AppendFormatted(housekeepingPreview.OrphanNodesCount);

            handler.AppendLiteral(" устаревших/отвязанных узлов");

            stringBuilder3.AppendLine(ref handler);

            stringBuilder2 = stringBuilder;

            StringBuilder stringBuilder4 = stringBuilder2;

            handler = new StringBuilder.AppendInterpolatedStringHandler(39, 1, stringBuilder2);

            handler.AppendLiteral("• ");

            handler.AppendFormatted(housekeepingPreview.ExpiredHealthSamplesCount);

            handler.AppendLiteral(" старых образцов телеметрии (>7 дней)");

            stringBuilder4.AppendLine(ref handler);

            stringBuilder2 = stringBuilder;

            StringBuilder stringBuilder5 = stringBuilder2;

            handler = new StringBuilder.AppendInterpolatedStringHandler(40, 1, stringBuilder2);

            handler.AppendLiteral("• ");

            handler.AppendFormatted(housekeepingPreview.ExpiredEventsCount);

            handler.AppendLiteral(" архивных системных событий (>14 дней)");

            stringBuilder5.AppendLine(ref handler);

            stringBuilder2 = stringBuilder;

            StringBuilder stringBuilder6 = stringBuilder2;

            handler = new StringBuilder.AppendInterpolatedStringHandler(28, 1, stringBuilder2);

            handler.AppendLiteral("• ");

            handler.AppendFormatted(housekeepingPreview.TempDirectoriesCount);

            handler.AppendLiteral(" временных директорий ядер");

            stringBuilder6.AppendLine(ref handler);

            stringBuilder2 = stringBuilder;

            StringBuilder stringBuilder7 = stringBuilder2;

            handler = new StringBuilder.AppendInterpolatedStringHandler(24, 1, stringBuilder2);

            handler.AppendLiteral("• ");

            handler.AppendFormatted(housekeepingPreview.OldLogsCount);

            handler.AppendLiteral(" архивных файлов логов");

            stringBuilder7.AppendLine(ref handler);

            stringBuilder.AppendLine();

            stringBuilder2 = stringBuilder;

            StringBuilder stringBuilder8 = stringBuilder2;

            handler = new StringBuilder.AppendInterpolatedStringHandler(32, 1, stringBuilder2);

            handler.AppendLiteral("Очистка освободит ~");

            handler.AppendFormatted(housekeepingPreview.EstimatedBytesReclaimable / 1024);

            handler.AppendLiteral(" КБ на диске.");

            stringBuilder8.AppendLine(ref handler);

            HousekeepingPreviewText = stringBuilder.ToString();
            StatusMessage = "Предпросмотр очистки готов. Результаты показаны в разделе «Автоматизация».";

            IsHousekeepingPreviewVisible = true;

        }

        catch (Exception ex)

        {

            StatusMessage = HousekeepingPreviewText = "Ошибка анализа: " + ex.Message;

            IsHousekeepingPreviewVisible = true;

        }

        finally

        {

            IsBusy = false;

        }

    }



    [RelayCommand(CanExecute = nameof(CanRunSettingsMaintenance))]

    public async Task ExecuteHousekeepingAsync()

    {

        _ = 1;

        try

        {

            IsBusy = true;

            StatusMessage = "Выполняется фоновая очистка базы данных и временных файлов...";

            HousekeepingExecutionResult housekeepingExecutionResult = await _housekeepingService.ExecuteHousekeepingAsync();

            HousekeepingPreviewText = $"Очистка успешно выполнена!\n• Удалено узлов: {housekeepingExecutionResult.DeletedNodesCount}\n• Удалено замеров здоровья: {housekeepingExecutionResult.DeletedSamplesCount}\n• Удалено событий: {housekeepingExecutionResult.DeletedEventsCount}\n• Удалено временных файлов: {housekeepingExecutionResult.DeletedTempDirsCount}\n• Удалено старых логов: {housekeepingExecutionResult.DeletedLogsCount}.";
            IsHousekeepingPreviewVisible = true;

            StatusMessage = "Фоновая очистка базы данных завершена.";

            await ReloadNodesAsync();

        }

        catch (Exception ex)

        {

            StatusMessage = "Ошибка очистки: " + ex.Message;

        }

        finally

        {

            IsBusy = false;

        }

    }



    [RelayCommand(CanExecute = nameof(CanRunSettingsMaintenance))]

    public async Task UpdateGeoFilesAsync()

    {

        IsBusy = true;

        StatusMessage = "Загрузка актуальных баз GeoIP и GeoSite из GitHub...";

        try

        {

            string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;

            string[] targetDirs = new string[]
            {
                Path.Combine(baseDirectory, "assets"),
                Path.Combine(baseDirectory, "runtime", "assets"),
                Path.Combine(baseDirectory, "runtime", "resources"),
                Path.Combine(baseDirectory, "runtime")
            };

            string[] array = targetDirs;

            foreach (string path in array)

            {

                if (!Directory.Exists(path))

                {

                    Directory.CreateDirectory(path);

                }

            }



            using HttpClient client = new HttpClient

            {

                Timeout = TimeSpan.FromSeconds(30L)

            };

            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) GXBRIEL_VPN/2.0");

            (string url, string name)[] files = new (string, string)[3]

            {

                ("https://github.com/Loyalsoldier/v2ray-rules-dat/releases/latest/download/geoip.dat", "geoip.dat"),

                ("https://github.com/Loyalsoldier/v2ray-rules-dat/releases/latest/download/geosite.dat", "geosite.dat"),

                ("https://github.com/MetaCubeX/meta-rules-dat/releases/download/latest/country.mmdb", "Country.mmdb")

            };

            int success = 0;

            (string url, string name)[] array2 = files;

            for (int j = 0; j < array2.Length; j++)

            {

                var(requestUri, name) = array2[j];

                try

                {

                    StatusMessage = "Загрузка " + name + "...";

                    byte[] data = await client.GetByteArrayAsync(requestUri);

                    if (data.Length > 1000)

                    {

                        string[] array3 = targetDirs;

                        for (int k = 0; k < array3.Length; k++)

                        {

                            await File.WriteAllBytesAsync(Path.Combine(array3[k], name), data);

                        }



                        success++;

                    }

                }

                catch (Exception ex)

                {

                    Console.Error.WriteLine("Failed to download geo asset " + name + ": " + ex.Message);

                }

            }



            StatusMessage = ((success > 0) ? $"Базы геоданных успешно обновлены ({success}/{files.Length} файлов)." : "Не удалось загрузить базы геоданных (проверьте подключение к интернету).");
            RefreshGeoResourcesStatus();

        }

        catch (Exception ex2)

        {

            StatusMessage = "Ошибка обновления геобаз: " + ex2.Message;

        }

        finally

        {

            IsBusy = false;

        }

    }



    [RelayCommand]

    public Task CheckAppUpdateAsync()

    {

        HasAppUpdate = false;

        _latestManifest = null;

        AppUpdateStatusText = "Это локальная сборка. Для обновления пересоберите scripts\\build-local.ps1 и запускайте local-build\\GXBRIEL_VPN\\GXBRIEL_VPN.exe.";

        StatusMessage = "Удаленная проверка обновлений отключена для локального использования.";

        return Task.CompletedTask;

    }



    [RelayCommand]

    public async Task ApplyAppUpdateAsync()

    {

        if (_latestManifest == null || IsUpdatingApp)

        {

            return;

        }



        IsUpdatingApp = true;

        StatusMessage = "Загрузка обновления " + _latestManifest.Version + "...";

        AppUpdateProgressText = "Загрузка дистрибутива...";

        try

        {

            Progress<double> progress = new Progress<double>((double p) =>

            {

                int value = Math.Clamp((int)Math.Round(p * 100.0), 0, 100);

                AppUpdateProgressText = $"Загрузка: {value}%";

            });

            if (await _appUpdateService.DownloadAndStageUpdateAsync(_latestManifest, progress, CancellationToken.None))

            {

                AppUpdateProgressText = "Установка и перезапуск...";

                StatusMessage = "Обновление готово. Перезапуск приложения...";

                var(flag, text) = await _appUpdateService.ApplyUpdateAndRestartAsync(keepCoreAlive: false, CancellationToken.None);

                if (!flag)

                {

                    StatusMessage = "Ошибка перезапуска: " + text;

                }

            }

            else

            {

                StatusMessage = "Не удалось загрузить файл обновления.";

            }

        }

        catch (Exception ex)

        {

            StatusMessage = "Ошибка обновления: " + ex.Message;

        }

        finally

        {

            IsUpdatingApp = false;

            AppUpdateProgressText = string.Empty;

        }

    }



    [RelayCommand]

    public async Task SelectDnsPresetAsync(string preset)

    {

        _ = 1;

        try

        {

            if (preset.Equals("Cloudflare", StringComparison.OrdinalIgnoreCase))

            {

                DirectDnsText = "1.1.1.1, 1.0.0.1 (Cloudflare)";

                ProxyDnsText = "https://cloudflare-dns.com/dns-query";

            }

            else if (preset.Equals("Google", StringComparison.OrdinalIgnoreCase))

            {

                DirectDnsText = "8.8.8.8, 8.8.4.4 (Google)";

                ProxyDnsText = "https://dns.google/dns-query";

            }

            else if (preset.Equals("AdGuard", StringComparison.OrdinalIgnoreCase))

            {

                DirectDnsText = "94.140.14.14, 94.140.15.15 (AdGuard)";

                ProxyDnsText = "https://dns.adguard-dns.com/dns-query";

            }

            else

            {

                DirectDnsText = "77.88.8.8, 1.1.1.1 (Яндекс / Cloudflare)";

                ProxyDnsText = "https://1.1.1.1/dns-query, 8.8.8.8 (DoH / DoT encrypted)";

            }



            if (!SaveCurrentPreferences()) return;

            RoutingProfile routingProfile = await _routingRepo.GetDefaultProfileAsync();
            if (routingProfile != null)
            {
                routingProfile.DnsSettings.DirectDnsServer = ExtractCleanDnsAddress(DirectDnsText, "77.88.8.8");
                routingProfile.DnsSettings.ProxyDnsServer = ExtractCleanDnsAddress(ProxyDnsText, "https://1.1.1.1/dns-query");
                await _routingRepo.SaveProfileAsync(routingProfile);
                if (IsConnected)
                {
                    await _connectionCoordinator.SetRoutingProfileAsync(routingProfile.Id);
                }
            }



            StatusMessage = "Применён DNS-профиль: " + preset;

        }

        catch (Exception ex)

        {

            StatusMessage = "Ошибка сохранения DNS: " + ex.Message;

        }

    }



    [RelayCommand]

    public async Task ResetDnsSettingsAsync()

    {

        await SelectDnsPresetAsync("Standard");

    }



    [RelayCommand]

    public void ResetTestUrls()

    {

        SpeedTestUrl = "https://cachefly.cachefly.net/50mb.test";

        RealDelayUrl = "https://www.google.com/generate_204";

        SaveCurrentPreferences();

        StatusMessage = "URL для тестирования серверов сброшены по умолчанию.";

    }



    [RelayCommand(CanExecute = nameof(CanRunSettingsMaintenance))]

    public async Task BackupDatabaseAsync()

    {

        try

        {

            IsBusy = true;

            StatusMessage = "Создание снимка базы данных (VACUUM INTO)...";

            DatabaseBackupInfo databaseBackupInfo = await _backupService.BackupDatabaseAsync();

            StatusMessage = $"Резервная копия создана: {databaseBackupInfo.FileName} ({databaseBackupInfo.SizeBytes / 1024} КБ)";

        }

        catch (Exception ex)

        {

            StatusMessage = "Ошибка резервного копирования: " + ex.Message;

        }

        finally

        {

            IsBusy = false;

        }

    }



    [RelayCommand]

    private void OpenLogsFolder()

    {

        try

        {

            string logsDirectory = _appEnvironment.LogsDirectory;

            if (!Directory.Exists(logsDirectory))

            {

                Directory.CreateDirectory(logsDirectory);

            }



            Process.Start(new ProcessStartInfo { FileName = logsDirectory, UseShellExecute = true });
            StatusMessage = "Папка логов открыта в Проводнике.";

        }

        catch (Exception ex)

        {

            StatusMessage = "Не удалось открыть папку: " + ex.Message;

        }

    }



    [RelayCommand]

    private void OpenDataFolder()

    {

        try

        {

            string dataDirectory = _appEnvironment.DataDirectory;

            if (!Directory.Exists(dataDirectory))

            {

                Directory.CreateDirectory(dataDirectory);

            }



            Process.Start(new ProcessStartInfo { FileName = dataDirectory, UseShellExecute = true });
            StatusMessage = "Папка данных открыта в Проводнике.";

        }

        catch (Exception ex)

        {

            StatusMessage = "Не удалось открыть папку: " + ex.Message;

        }

    }



    [RelayCommand]

    public async Task CopyWorkingLinksForFriendsAsync(object? parameter = null)

    {

        try

        {

            List<ProxyNodeItemViewModel> list2;

            if (parameter is IList list && list.Count > 1)

            {

                list2 = list.OfType<ProxyNodeItemViewModel>().Where(n => n.Status == "Работает").ToList();

                if (list2.Count == 0) list2 = list.OfType<ProxyNodeItemViewModel>().ToList();

            }

            else

            {

                var baseCollection = (FilteredNodes.Count > 0) ? FilteredNodes : Nodes;

                List<ProxyNodeItemViewModel> list3 = baseCollection.Where((ProxyNodeItemViewModel n) => n.Status == "Работает").ToList();

                list2 = ((list3.Count > 0) ? list3 : baseCollection.ToList());

            }



            if (list2.Count == 0)

            {

                StatusMessage = "Нет серверов для копирования.";

                return;

            }



            var allDbNodes = (await _repository.GetAllNodesAsync()).ToDictionary(n => n.Id, StringComparer.Ordinal);
            List<string> links = new List<string>();

            foreach (ProxyNodeItemViewModel item in list2)
            {
                ProxyNode proxyNode = allDbNodes.TryGetValue(item.Id, out var found) ? found : item.DomainNode;

                string text = proxyNode?.SourceUri;

                if (string.IsNullOrWhiteSpace(text) && proxyNode != null)

                {

                    string value = ((proxyNode.Security != SecurityType.None) ? ("&security=" + proxyNode.Security.ToString().ToLowerInvariant()) : "");

                    string value2 = ((!string.IsNullOrWhiteSpace(proxyNode.Sni)) ? ("&sni=" + proxyNode.Sni) : "");

                    string value3 = ((!string.IsNullOrWhiteSpace(proxyNode.FingerprintTls)) ? ("&fp=" + proxyNode.FingerprintTls) : "");

                    string value4 = ((!string.IsNullOrWhiteSpace(proxyNode.PublicKey)) ? ("&pbk=" + proxyNode.PublicKey) : "");

                    string value5 = ((!string.IsNullOrWhiteSpace(proxyNode.ShortId)) ? ("&sid=" + proxyNode.ShortId) : "");

                    string value6 = ((!string.IsNullOrWhiteSpace(proxyNode.SpiderX)) ? ("&spx=" + Uri.EscapeDataString(proxyNode.SpiderX)) : "");

                    string value7 = ((!string.IsNullOrWhiteSpace(proxyNode.Flow)) ? ("&flow=" + proxyNode.Flow) : "");

                    string value8 = ((!string.IsNullOrWhiteSpace(proxyNode.Path)) ? ("&path=" + Uri.EscapeDataString(proxyNode.Path)) : "");

                    string value9 = ((!string.IsNullOrWhiteSpace(proxyNode.Host)) ? ("&host=" + proxyNode.Host) : "");

                    string value10 = ((proxyNode.Transport != TransportType.Tcp) ? ("type=" + proxyNode.Transport.ToString().ToLowerInvariant()) : "type=tcp");

                    string value11 = Uri.EscapeDataString(proxyNode.DisplayName);

                    string value12 = proxyNode.UserId ?? proxyNode.Password ?? Guid.NewGuid().ToString();

                    text = $"{proxyNode.Protocol.ToString().ToLowerInvariant()}://{value12}@{proxyNode.Address}:{proxyNode.Port}?{value10}{value}{value2}{value3}{value4}{value5}{value6}{value7}{value8}{value9}#{value11}";

                }



                if (!string.IsNullOrWhiteSpace(text))

                {

                    links.Add(text);

                }

            }



            if (links.Count == 0)

            {

                StatusMessage = "Не удалось сформировать ссылки серверов.";

                return;

            }



            if (!TrySetClipboardText(string.Join(Environment.NewLine, links)))
            {
                StatusMessage = "Не удалось получить доступ к буферу обмена. Повторите попытку.";
                return;
            }

            StatusMessage = $"✓ Скопировано {links.Count} ссылок на серверы для отправки друзьям!";

        }

        catch (Exception ex)

        {

            StatusMessage = "Ошибка копирования для друзей: " + ex.Message;

        }

    }



    [RelayCommand(CanExecute = nameof(CanRunEmergencyReset))]

    public async Task EmergencyNetworkResetAsync()

    {

        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try

        {

            StatusMessage = "Выполняется экстренный сброс сети...";

            try
            {
                await _privateRouteOrchestrator.StopAsync();
            }
            catch { }

            try

            {

                await _connectionCoordinator.DisconnectAsync();

            }

            catch

            {

            }



            try

            {

                await _systemProxyManager.RestoreSnapshotAsync();

            }

            catch

            {

            }



            await Task.Run(() =>
            {
                try
                {
                    using Process? process = Process.Start(new ProcessStartInfo { FileName = "ipconfig", Arguments = "/flushdns", CreateNoWindow = true, UseShellExecute = false });
                    process?.WaitForExit(2000);
                }
                catch { }

                try
                {
                    string appDir = Path.GetFullPath(_appEnvironment.AppDirectory);
                    string dataDir = Path.GetFullPath(_appEnvironment.DataDirectory);
                    string[] array = { "xray", "sing-box", "tor" };

                    foreach (string procName in array)
                    {
                        foreach (Process process2 in Process.GetProcessesByName(procName))
                        {
                            try
                            {
                                string? exePath = process2.MainModule?.FileName;
                                if (!string.IsNullOrEmpty(exePath)
                                    && (exePath.StartsWith(appDir, StringComparison.OrdinalIgnoreCase)
                                        || exePath.StartsWith(dataDir, StringComparison.OrdinalIgnoreCase)))
                                {
                                    process2.Kill(entireProcessTree: true);
                                }
                            }
                            catch { }
                            finally
                            {
                                process2.Dispose();
                            }
                        }
                    }
                }
                catch { }
            });

            try
            {
                await WindowsPrivacyLockService.CleanOrphanedRulesOnStartupAsync();
            }
            catch { }

            WindowsMemoryOptimizer.TrimWorkingSet();

            IsKillSwitchActive = false;
            IsConnected = false;

            IsConnecting = false;

            ConnectionStateText = "Отключено";

            StatusMessage = "✓ Сеть полностью восстановлена: системный прокси отключен, DNS-кэш очищен, порты освобождены.";

        }

        catch (Exception ex)

        {

            StatusMessage = "Ошибка экстренного сброса: " + ex.Message;

        }
        finally
        {
            IsBusy = false;
        }

    }



    [RelayCommand(CanExecute = nameof(CanRunSettingsMaintenance))]

    public async Task ExportDiagnosticsAsync()

    {

        _ = 10;

        try

        {

            IsBusy = true;

            string statusMessageBeforeDiagnostics = StatusMessage;

            ActiveConnectionStatus connectionSnapshot = _connectionCoordinator.CurrentStatus;

            StatusMessage = "Сбор диагностики подключения...";

            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");

            string diagDir = Path.Combine(_appEnvironment.DataDirectory, "diagnostics", stamp);

            Directory.CreateDirectory(diagDir);

            string reportPath = Path.Combine(diagDir, "diagnostics.txt");

            StringBuilder sb = new StringBuilder();

            sb.AppendLine("GXBRIEL_VPN diagnostics");

            StringBuilder stringBuilder = sb;

            StringBuilder stringBuilder2 = stringBuilder;

            StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(17, 1, stringBuilder);

            handler.AppendLiteral("Generated local: ");

            handler.AppendFormatted(DateTime.Now, "O");

            stringBuilder2.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder3 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(17, 1, stringBuilder);

            handler.AppendLiteral("Generated UTC:   ");

            handler.AppendFormatted(DateTime.UtcNow, "O");

            stringBuilder3.AppendLine(ref handler);

            sb.AppendLine();

            sb.AppendLine("[App]");

            stringBuilder = sb;

            StringBuilder stringBuilder4 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("Version:       ");

            handler.AppendFormatted(AppVersionText);

            stringBuilder4.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder5 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("Mode:          ");

            handler.AppendFormatted(_appEnvironment.Mode);

            stringBuilder5.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder6 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("AppDirectory:  ");

            handler.AppendFormatted(_appEnvironment.AppDirectory);

            stringBuilder6.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder7 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("DataDirectory: ");

            handler.AppendFormatted(_appEnvironment.DataDirectory);

            stringBuilder7.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder8 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("LogsDirectory: ");

            handler.AppendFormatted(_appEnvironment.LogsDirectory);

            stringBuilder8.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder9 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("DatabasePath:  ");

            handler.AppendFormatted(_appEnvironment.DatabasePath);

            stringBuilder9.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder10 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("DB exists:     ");

            handler.AppendFormatted(File.Exists(_appEnvironment.DatabasePath));

            stringBuilder10.AppendLine(ref handler);

            sb.AppendLine();

            IReadOnlyList<Subscription> subs = await _repository.GetAllSubscriptionsAsync();

            IReadOnlyList<ProxyNode> nodes = await _repository.GetAllNodesAsync();

            IReadOnlyDictionary<string, NodeHealth> readOnlyDictionary = await _healthRepo.GetAllNodeHealthAsync();

            sb.AppendLine("[Data]");

            stringBuilder = sb;

            StringBuilder stringBuilder11 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("Subscriptions: ");

            handler.AppendFormatted(subs.Count);

            stringBuilder11.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder12 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("Nodes:         ");

            handler.AppendFormatted(nodes.Count);

            stringBuilder12.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder13 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("Health rows:   ");

            handler.AppendFormatted(readOnlyDictionary.Count);

            stringBuilder13.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder14 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("UI nodes:      ");

            handler.AppendFormatted(Nodes.Count);

            stringBuilder14.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder15 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("Healthy UI:    ");

            handler.AppendFormatted(HealthyNodesCount);

            stringBuilder15.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder16 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("Dead UI:       ");

            handler.AppendFormatted(QuarantinedNodesCount);

            stringBuilder16.AppendLine(ref handler);

            sb.AppendLine();

            sb.AppendLine("[Connection]");

            stringBuilder = sb;

            StringBuilder stringBuilder17 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(34, 1, stringBuilder);

            handler.AppendLiteral("StatusMessage before diagnostics: ");

            handler.AppendFormatted(statusMessageBeforeDiagnostics);

            stringBuilder17.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder18 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(19, 1, stringBuilder);

            handler.AppendLiteral("Coordinator state: ");

            handler.AppendFormatted(connectionSnapshot.State);

            stringBuilder18.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder19 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(21, 1, stringBuilder);

            handler.AppendLiteral("Coordinator details: ");

            handler.AppendFormatted(connectionSnapshot.StatusDetails ?? "-");

            stringBuilder19.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder20 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("IsConnected:   ");

            handler.AppendFormatted(IsConnected);

            stringBuilder20.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder21 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("IsConnecting:  ");

            handler.AppendFormatted(IsConnecting);

            stringBuilder21.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder22 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("Mode:          ");

            handler.AppendFormatted(ConnectionMode);

            stringBuilder22.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder23 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("PrivateRoute:  ");

            handler.AppendFormatted(IsPrivateRouteMode);

            stringBuilder23.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder24 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("ActiveNode:    ");

            handler.AppendFormatted(connectionSnapshot.ActiveNode?.DisplayName ?? "-");

            stringBuilder24.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder25 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("ActiveCore:    ");

            handler.AppendFormatted(connectionSnapshot.ActiveCoreId ?? "-");

            stringBuilder25.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder26 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("ActiveBinary:  ");

            handler.AppendFormatted(connectionSnapshot.ActiveBinaryPath ?? "-");

            stringBuilder26.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder27 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("HTTP port:     ");

            handler.AppendFormatted(connectionSnapshot.LocalHttpPort);

            stringBuilder27.AppendLine(ref handler);

            stringBuilder = sb;

            StringBuilder stringBuilder28 = stringBuilder;

            handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder);

            handler.AppendLiteral("SOCKS port:    ");

            handler.AppendFormatted(connectionSnapshot.LocalSocksPort);

            stringBuilder28.AppendLine(ref handler);

            sb.AppendLine();

            sb.AppendLine("[Recent connection events]");

            foreach (ActiveConnectionEvent item in await _connectionCoordinator.GetRecentEventsAsync(25))

            {

                stringBuilder = sb;

                StringBuilder stringBuilder29 = stringBuilder;

                handler = new StringBuilder.AppendInterpolatedStringHandler(54, 7, stringBuilder);

                handler.AppendFormatted(item.Timestamp, "O");

                handler.AppendLiteral(" | ");

                handler.AppendFormatted(item.EventType);

                handler.AppendLiteral(" | node=");

                handler.AppendFormatted(item.ToNodeId ?? item.FromNodeId ?? "-");

                handler.AppendLiteral(" | core=");

                handler.AppendFormatted(item.CoreId ?? "-");

                handler.AppendLiteral(" | reason=");

                handler.AppendFormatted(item.Reason ?? "-");

                handler.AppendLiteral(" | failure=");

                handler.AppendFormatted(item.FailureType);

                handler.AppendLiteral(" | duration=");

                handler.AppendFormatted(item.DurationMs);

                handler.AppendLiteral("ms");

                stringBuilder29.AppendLine(ref handler);

            }



            sb.AppendLine();

            AppendFileCheck(sb, "Main EXE", Path.Combine(_appEnvironment.AppDirectory, "GXBRIEL_VPN.exe"));

            AppendFileCheck(sb, "installed.marker", Path.Combine(_appEnvironment.AppDirectory, "installed.marker"));

            AppendFileCheck(sb, "install-health.json", Path.Combine(_appEnvironment.AppDirectory, "install-health.json"));

            string text = _packageManager.GetCoreExecutablePath("xray")
                ?? Path.Combine(_appEnvironment.AppDirectory, "runtime", "cores", "xray", "versions", "26.7.28", "xray.exe");
            string singBox = _packageManager.GetCoreExecutablePath("sing-box")
                ?? Path.Combine(_appEnvironment.AppDirectory, "runtime", "cores", "sing-box", "versions", "1.13.19", "sing-box.exe");

            AppendFileCheck(sb, "xray.exe", text);

            AppendFileCheck(sb, "sing-box.exe", singBox);

            AppendFileCheck(sb, "geoip.dat", Path.Combine(_appEnvironment.AppDirectory, "runtime", "resources", "geoip.dat"));

            AppendFileCheck(sb, "geosite.dat", Path.Combine(_appEnvironment.AppDirectory, "runtime", "resources", "geosite.dat"));

            AppendFileCheck(sb, "Country.mmdb", Path.Combine(_appEnvironment.AppDirectory, "runtime", "resources", "Country.mmdb"));

            sb.AppendLine();

            sb.AppendLine("[Core versions]");

            StringBuilder stringBuilder30 = sb;

            stringBuilder30.AppendLine(await CaptureProcessAsync(text, "version"));

            stringBuilder30 = sb;

            stringBuilder30.AppendLine(await CaptureProcessAsync(singBox, "version"));

            sb.AppendLine();

            sb.AppendLine("[Windows proxy]");

            AppendRegistryValue(sb, Registry.CurrentUser, "Software\\Microsoft\\Windows\\CurrentVersion\\Internet Settings", "ProxyEnable");

            AppendRegistryValue(sb, Registry.CurrentUser, "Software\\Microsoft\\Windows\\CurrentVersion\\Internet Settings", "ProxyServer");

            AppendRegistryValue(sb, Registry.CurrentUser, "Software\\Microsoft\\Windows\\CurrentVersion\\Internet Settings", "ProxyOverride");

            stringBuilder30 = sb;

            stringBuilder30.AppendLine(await CaptureProcessAsync("netsh.exe", "winhttp show proxy"));

            sb.AppendLine();

            sb.AppendLine("[Firewall / network]");

            stringBuilder30 = sb;

            stringBuilder30.AppendLine(await CaptureProcessAsync("netsh.exe", "advfirewall show currentprofile"));

            stringBuilder30 = sb;

            stringBuilder30.AppendLine(await CaptureProcessAsync("powershell.exe", "-NoProfile -Command \"Get-NetTCPConnection -State Listen | Where-Object {$_.LocalAddress -in '127.0.0.1','0.0.0.0','::'} | Select-Object LocalAddress,LocalPort,OwningProcess | Sort-Object LocalPort | Format-Table -AutoSize | Out-String\""));

            stringBuilder30 = sb;

            stringBuilder30.AppendLine(await CaptureProcessAsync("powershell.exe", "-NoProfile -Command \"Get-Process xray,'sing-box',GXBRIEL_VPN -ErrorAction SilentlyContinue | Select-Object Id,ProcessName,Path,StartTime | Format-Table -AutoSize | Out-String\""));

            sb.AppendLine();

            await File.WriteAllTextAsync(reportPath, sb.ToString(), Encoding.UTF8);

            CopyIfExists(Path.Combine(_appEnvironment.AppDirectory, "install-health.json"), Path.Combine(diagDir, "install-health.json"));

            CopyIfExists(Path.Combine(_appEnvironment.DataDirectory, "system-proxy-snapshot.json"), Path.Combine(diagDir, "system-proxy-snapshot.json"));

            string text2 = Path.Combine(_appEnvironment.DataDirectory, "gxbriel-diagnostics-" + stamp + ".zip");

            if (File.Exists(text2))

            {

                File.Delete(text2);

            }



            ZipFile.CreateFromDirectory(diagDir, text2);

            StatusMessage = "Диагностика собрана: " + Path.GetFileName(text2);

            Process.Start(new ProcessStartInfo { FileName = _appEnvironment.DataDirectory, UseShellExecute = true });

        }

        catch (Exception ex)

        {

            StatusMessage = "Ошибка диагностики: " + ex.Message;

        }

        finally

        {

            IsBusy = false;

        }

    }



    private static void AppendFileCheck(StringBuilder sb, string name, string path)

    {

        FileInfo fileInfo = new FileInfo(path);

        StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(2, 2, sb);

        handler.AppendFormatted(name);

        handler.AppendLiteral(": ");

        handler.AppendFormatted(fileInfo.Exists ? $"OK ({fileInfo.Length:N0} bytes) {fileInfo.FullName}" : ("MISSING " + path));

        sb.AppendLine(ref handler);

    }



    private static void AppendRegistryValue(StringBuilder sb, RegistryKey root, string subKeyPath, string valueName)

    {

        try

        {

            using RegistryKey registryKey = root.OpenSubKey(subKeyPath);

            object obj = registryKey?.GetValue(valueName);

            StringBuilder stringBuilder = sb;

            StringBuilder stringBuilder2 = stringBuilder;

            StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(3, 3, stringBuilder);

            handler.AppendFormatted(subKeyPath);

            handler.AppendLiteral("\\");

            handler.AppendFormatted(valueName);

            handler.AppendLiteral(": ");

            handler.AppendFormatted<object>(obj ?? "<null>");

            stringBuilder2.AppendLine(ref handler);

        }

        catch (Exception ex)

        {

            StringBuilder stringBuilder = sb;

            StringBuilder stringBuilder3 = stringBuilder;

            StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(9, 3, stringBuilder);

            handler.AppendFormatted(subKeyPath);

            handler.AppendLiteral("\\");

            handler.AppendFormatted(valueName);

            handler.AppendLiteral(": ERROR ");

            handler.AppendFormatted(ex.Message);

            stringBuilder3.AppendLine(ref handler);

        }

    }



    private static void CopyIfExists(string source, string destination)

    {

        if (File.Exists(source))

        {

            File.Copy(source, destination, overwrite: true);

        }

    }



    private static async Task<string> CaptureProcessAsync(string fileName, string arguments)

    {

        _ = 2;

        try

        {

            if (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && fileName.Contains(Path.DirectorySeparatorChar) && !File.Exists(fileName))

            {

                return fileName + " " + arguments + ": missing";

            }



            Process process = new Process();

            try

            {

                process.StartInfo = new ProcessStartInfo

                {

                    FileName = fileName,

                    Arguments = arguments,

                    UseShellExecute = false,

                    RedirectStandardOutput = true,

                    RedirectStandardError = true,

                    CreateNoWindow = true

                };

                process.Start();

                if (!(await Task.Run(() => process.WaitForExit(7000))))

                {

                    try

                    {

                        process.Kill(entireProcessTree: true);

                    }

                    catch

                    {

                    }



                    return fileName + " " + arguments + ": timed out";

                }



                string stdout = await process.StandardOutput.ReadToEndAsync();

                string value = await process.StandardError.ReadToEndAsync();

                return $"> {fileName} {arguments}\nExitCode: {process.ExitCode}\n{stdout}{value}".TrimEnd();

            }

            finally

            {

                if (process != null)

                {

                    ((IDisposable)process).Dispose();

                }

            }

        }

        catch (Exception ex)

        {

            return $"> {fileName} {arguments}\nERROR: {ex.Message}";

        }

    }



    [RelayCommand]

    private void StartOnboardingWizard()

    {

        OnboardingStep = 1;

        IsOnboardingOpen = true;

    }



    [RelayCommand]

    private void NextOnboardingStep()

    {

        if (OnboardingStep < 4)

        {

            OnboardingStep++;

        }

        else

        {

            CompleteOnboarding();

        }

    }



    [RelayCommand]

    private void PrevOnboardingStep()

    {

        if (OnboardingStep > 1)

        {

            OnboardingStep--;

        }

    }



    [RelayCommand]

    private void CompleteOnboarding()

    {

        IsOnboardingOpen = false;

        CurrentScreen = "Home";

        StatusMessage = "Мастер настройки завершён. GXBRIEL_VPN готов к работе!";

    }



    private async Task EnsureDefaultSubscriptionsSeededAsync()
    {
        try
        {
            var existingSubs = await _repository.GetAllSubscriptionsAsync();
            const string defaultSubscriptionUrl = "https://raw.githubusercontent.com/VpnforWindowsSub/configs/refs/heads/master/Eternity";
            if (existingSubs != null && existingSubs.Count > 0)
            {
                var defaultSubscription = existingSubs.FirstOrDefault(subscription =>
                    string.Equals(subscription.Url.TrimEnd('/'), defaultSubscriptionUrl, StringComparison.OrdinalIgnoreCase));

                if (defaultSubscription != null)
                {
                    if (!string.Equals(defaultSubscription.Name, "Default #1", StringComparison.Ordinal))
                    {
                        defaultSubscription.Name = "Default #1";
                        defaultSubscription.UpdatedAt = DateTime.UtcNow;
                        await _repository.UpdateSubscriptionAsync(defaultSubscription);
                    }
                }
                else
                {
                    defaultSubscription = new Subscription
                    {
                        Name = "Default #1",
                        Url = defaultSubscriptionUrl,
                        Enabled = true,
                        UpdateIntervalMinutes = 180,
                        FetchMode = SubscriptionFetchMode.Auto
                    };
                    await _repository.AddSubscriptionAsync(defaultSubscription);

                    var seededSubscription = defaultSubscription;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var result = await _syncService.SyncSubscriptionAsync(seededSubscription.Id, _disposeCts.Token);
                            if (result.IsSuccess && !_disposeCts.IsCancellationRequested)
                            {
                                await DispatchToUiAsync(async () =>
                                {
                                    await ReloadSubscriptionsAsync();
                                    await ReloadNodesAsync();
                                    ApplyGrouping();
                                });
                            }
                        }
                        catch (OperationCanceledException) { }
                        catch (Exception ex)
                        {
                            await DispatchToUiAsync(() => StatusMessage = "Не удалось обновить Default #1: " + ex.Message);
                        }
                    }, _disposeCts.Token);
                }

                return;
            }

            var defaultSubs = new[]
            {
                new Subscription
                {
                    Name = "Default #1",
                    Url = defaultSubscriptionUrl,
                    Enabled = true,
                    UpdateIntervalMinutes = 180,
                    FetchMode = SubscriptionFetchMode.Auto
                },
                new Subscription
                {
                    Name = "Россия VLESS (Clean Mirror)",
                    Url = "https://raw.githubusercontent.com/kort0881/vpn-vless-configs-russia/main/data/githubmirror/clean/vless.txt",
                    Enabled = true,
                    UpdateIntervalMinutes = 180,
                    FetchMode = SubscriptionFetchMode.Auto
                },
                new Subscription
                {
                    Name = "Россия VLESS (Основная)",
                    Url = "https://raw.githubusercontent.com/kort0881/vpn-vless-configs-russia/main/output/vless.txt",
                    Enabled = true,
                    UpdateIntervalMinutes = 180,
                    FetchMode = SubscriptionFetchMode.Auto
                },
                new Subscription
                {
                    Name = "V2Ray Top 100",
                    Url = "https://raw.githubusercontent.com/0xRadikal/Free-v2ray-Configs/main/top100.txt",
                    Enabled = true,
                    UpdateIntervalMinutes = 360,
                    FetchMode = SubscriptionFetchMode.Auto
                }
            };

            foreach (var sub in defaultSubs)
            {
                await _repository.AddSubscriptionAsync(sub);
            }

            // Immediately seed embedded backup nodes so the app has working nodes even before first sync
            try
            {
                var asm = typeof(MainViewModel).Assembly;
                var resName = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("default_nodes.txt", StringComparison.OrdinalIgnoreCase));
                if (resName != null)
                {
                    using var stream = asm.GetManifestResourceStream(resName);
                    if (stream != null)
                    {
                        using var reader = new StreamReader(stream);
                        var text = await reader.ReadToEndAsync();
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            var parsed = _subscriptionParser.Parse(text, "Встроенные узлы");
                            if (parsed.Nodes.Count > 0)
                            {
                                await ImportParsedNodesAsync(parsed);
                            }
                        }
                    }
                }
            }
            catch { }

            _ = Task.Run(async () =>
            {
                try
                {
                    foreach (var sub in defaultSubs)
                    {
                        if (_disposeCts.IsCancellationRequested) break;
                        var res = await _syncService.SyncSubscriptionAsync(sub.Id, _disposeCts.Token);
                        if (res.IsSuccess && !_disposeCts.IsCancellationRequested)
                        {
                            await DispatchToUiAsync(async () =>
                            {
                                await ReloadSubscriptionsAsync();
                                await ReloadNodesAsync();
                                ApplyGrouping();
                            });
                        }
                    }
                }
                catch { }
            }, _disposeCts.Token);
        }
        catch
        {
            // Ignore in stubbed tests or read-only stores
        }
    }

    private async Task ReloadSubscriptionsAsync()

    {

        Subscriptions.Clear();

        foreach (Subscription item in await _repository.GetAllSubscriptionsAsync())

        {

            Subscriptions.Add(new SubscriptionItemViewModel(item));

        }



        HasNoSubscriptions = Subscriptions.Count == 0;

    }



    private static void DispatchToUi(Action action)

    {

        System.Windows.Application current = System.Windows.Application.Current;

        if (current?.Dispatcher != null && !current.Dispatcher.CheckAccess())

        {

            current.Dispatcher.Invoke(action);

        }

        else

        {

            action();

        }

    }



    private static async Task DispatchToUiAsync(Action action)

    {

        System.Windows.Application current = System.Windows.Application.Current;

        if (current?.Dispatcher != null && !current.Dispatcher.CheckAccess())

        {

            await current.Dispatcher.InvokeAsync(action);

        }

        else

        {

            action();

        }

    }



    private static async Task DispatchToUiAsync(Func<Task> action)
    {
        System.Windows.Application current = System.Windows.Application.Current;
        if (current?.Dispatcher == null || current.Dispatcher.CheckAccess())
        {
            await action();
        }
        else
        {
            await current.Dispatcher.InvokeAsync(action).Task.Unwrap();
        }
    }

    private static bool TrySetClipboardText(string text)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                Thread.Sleep(35);
            }
        }
        return false;
    }

    private static bool TryGetClipboardText(out string text)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                text = Clipboard.GetText();
                return true;
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                Thread.Sleep(35);
            }
        }
        text = string.Empty;
        return false;
    }



    private void RecalculateNodeCounts()

    {

        DispatchToUi(() =>

        {

            int num = 0;

            int num2 = 0;

            int num3 = 0;

            foreach (ProxyNodeItemViewModel node in Nodes)

            {

                if (node.Status == "Работает" || node.Status == "Healthy")

                {

                    num++;

                }

                else if (node.Status == "Не отвечает" || node.Status == "Нестабилен" || node.QualityStatus == "Нестабилен" || node.Status == "Degraded" || node.Status == "Probation")

                {

                    num2++;

                }

                else if (IsDeadNodeStatus(node.Status))

                {

                    num3++;

                }

            }



            TotalNodesCount = Nodes.Count;

            HealthyNodesCount = num;

            DegradedNodesCount = num2;

            QuarantinedNodesCount = num3;

        });

    }



    private CountryChoice CreateCountryChoice(string code)

    {

        if (string.IsNullOrEmpty(code))

        {

            int count = Nodes.Count;

            string text = ((count > 0) ? $"Все страны · Автоматически ({count})" : "Все страны · Автоматически");

            return new CountryChoice("", text, "\ud83c\udf10", count, text, "/GXBRIEL_VPN;component/Assets/Flags/GX.png");

        }



        string norm = CountryFlagResolver.NormalizeIso(code);

        string flagEmoji = CountryFlagResolver.FromIsoCode(norm);

        string countryName = CountryFlagResolver.GetCountryName(norm);

        int num = Nodes.Count((ProxyNodeItemViewModel n) => string.Equals(NodeCountry.GetCode(n.DomainNode), norm, StringComparison.OrdinalIgnoreCase));

        string text2 = $"{countryName} ({num})";

        string flagIconSource = "/GXBRIEL_VPN;component/Assets/Flags/" + norm + ".png";

        return new CountryChoice(norm, text2, flagEmoji, num, text2, flagIconSource);

    }



    private void RebuildCountryChoices()

    {

        DispatchToUi(() =>

        {

            string text = SelectedCountryCode ?? "";

            if (text.Contains("DisconnectedItem"))

            {

                text = "";

            }

            if (!string.IsNullOrEmpty(text))
            {
                text = CountryFlagResolver.NormalizeIso(text);
            }

            List<string> source = (
                from n in Nodes
                select NodeCountry.GetCode(n.DomainNode) into c
                where !string.IsNullOrEmpty(c) && !c.Equals("XX", StringComparison.OrdinalIgnoreCase) && !c.Equals("GX", StringComparison.OrdinalIgnoreCase)
                select c).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            // Do not clear a persisted country filter while Nodes is empty (e.g. initial load or failed sync).
            if (Nodes.Count > 0 && !string.IsNullOrEmpty(text) && !source.Contains(text, StringComparer.OrdinalIgnoreCase))

            {

                text = "";

            }



            List<CountryChoice> list = new List<CountryChoice>

            {

                CreateCountryChoice("")

            };

            foreach (string item in source.OrderBy((string c) => CountryFlagResolver.GetCountryName(CountryFlagResolver.NormalizeIso(c))))

            {

                list.Add(CreateCountryChoice(item));

            }



            _refreshingCountryChoices = true;

            try

            {

                int i;

                for (i = CountryChoices.Count - 1; i >= 0; i--)

                {

                    if (!list.Any((CountryChoice nc) => nc.Code == CountryChoices[i].Code))

                    {

                        CountryChoices.RemoveAt(i);

                    }

                }



                for (int num = 0; num < list.Count; num++)

                {

                    CountryChoice countryChoice = list[num];

                    int num2 = -1;

                    for (int num3 = 0; num3 < CountryChoices.Count; num3++)

                    {

                        if (CountryChoices[num3].Code == countryChoice.Code)

                        {

                            num2 = num3;

                            break;

                        }

                    }



                    if (num2 >= 0)

                    {

                        if (CountryChoices[num2] != countryChoice)

                        {

                            CountryChoices[num2] = countryChoice;

                        }

                    }

                    else

                    {

                        CountryChoices.Insert(Math.Min(num, CountryChoices.Count), countryChoice);

                    }

                }



                SelectedCountryCode = text;

            }

            finally

            {

                _refreshingCountryChoices = false;

            }



            _connectionCoordinator?.SetCountryFilter(SelectedCountryCode);

            ApplyNodeFilters();

        });

    }



    private void RestoreCountrySelectionWithoutReconnect(string countryCode)
    {
        _isRestoringCountrySelection = true;
        try
        {
            SelectedCountryCode = countryCode;
        }
        finally
        {
            _isRestoringCountrySelection = false;
        }
    }

    private async Task<bool> RestoreCountryConnectionAsync(string countryCode, string? previousNodeId)
    {
        _connectionCoordinator.SetCountryFilter(countryCode);
        RestoreCountrySelectionWithoutReconnect(countryCode);

        if (_connectionCoordinator.CurrentStatus.State == ConnectionState.Connected)
            return true;

        if (!string.IsNullOrWhiteSpace(previousNodeId) && await _connectionCoordinator.ConnectNodeAsync(previousNodeId))
            return true;

        // The last node may have gone offline. Try AUTO in the previous country.
        _connectionCoordinator.SetCountryFilter(countryCode);
        return await _connectionCoordinator.ConnectAutoAsync();
    }

    private async Task ReconnectForCountryAsync(string previousCountryCode, string requestedCountryCode, string? previousNodeId)
    {
        await DispatchToUiAsync(async () =>
        {
            if (IsBusy || IsAnyTestingRunning || IsConnectionStartPending || IsConnectionStopping)
            {
                RestoreCountrySelectionWithoutReconnect(previousCountryCode);
                StatusMessage = "Смена страны отменена: дождитесь завершения текущей операции.";
                return;
            }

            IsBusy = true;
            StatusMessage = $"Переключаем серверы на страну {requestedCountryCode}…";
            try
            {
                await _connectionCoordinator.DisconnectAsync();
                _connectionCoordinator.SetCountryFilter(requestedCountryCode);

                if (await _connectionCoordinator.ConnectAutoAsync())
                {
                    StatusMessage = $"Подключено к серверу страны {requestedCountryCode}.";
                    return;
                }

                var targetFailure = _connectionCoordinator.CurrentStatus.StatusDetails
                    ?? $"В стране {requestedCountryCode} нет доступных серверов.";
                StatusMessage = $"{targetFailure} Возвращаем прежнее подключение…";

                if (await RestoreCountryConnectionAsync(previousCountryCode, previousNodeId))
                {
                    StatusMessage = $"Не удалось перейти в страну {requestedCountryCode}. Восстановлено прежнее подключение ({previousCountryCode}).";
                }
                else
                {
                    StatusMessage = $"Не удалось подключиться в стране {requestedCountryCode}; прежний маршрут тоже недоступен. Проверьте сеть и список серверов.";
                }
            }
            catch (Exception ex)
            {
                var restored = false;
                try
                {
                    restored = await RestoreCountryConnectionAsync(previousCountryCode, previousNodeId);
                }
                catch
                {
                    // Report both the original failure and the loss of rollback below.
                }

                StatusMessage = restored
                    ? $"Смена страны не удалась ({ex.Message}); прежнее подключение восстановлено."
                    : $"Не удалось сменить страну: {ex.Message}. Прежний маршрут восстановить не удалось.";
            }
            finally
            {
                IsBusy = false;
            }
        });
    }



    private void OnActiveNodeHealthChanged(NodeHealth health)

    {

        DispatchToUi(() =>

        {

            Nodes.FirstOrDefault((ProxyNodeItemViewModel n) => n.Id == health.NodeId)?.UpdateHealth(health);

            RecalculateNodeCounts();

            ApplyNodeFilters();

        });

    }



    private void OnNodeDeadDetected(string nodeId, string reason)

    {

        DispatchToUi(() =>

        {

            ProxyNodeItemViewModel proxyNodeItemViewModel = Nodes.FirstOrDefault((ProxyNodeItemViewModel n) => n.Id == nodeId);

            if (proxyNodeItemViewModel != null)

            {

                proxyNodeItemViewModel.Status = "Недоступен";

                proxyNodeItemViewModel.Latency = "—";

                proxyNodeItemViewModel.LatencyVal = int.MaxValue;

                proxyNodeItemViewModel.FailureReason = ((!string.IsNullOrWhiteSpace(reason)) ? reason : "Сервер недоступен");

                proxyNodeItemViewModel.QualityStatus = "—";

                proxyNodeItemViewModel.Score = "0";

                proxyNodeItemViewModel.Confidence = "0%";

                RecalculateNodeCounts();

                ApplyNodeFilters();

            }

        });

    }



    [RelayCommand]

    public async Task ReloadNodesAsync()

    {

        IReadOnlyList<ProxyNode> nodes = await _repository.GetAllNodesAsync();

        IReadOnlyDictionary<string, NodeHealth> readOnlyDictionary = await _healthRepo.GetAllNodeHealthAsync(CancellationToken.None);

        var prepared = await Task.Run(() => nodes.Select(node =>

        {

            readOnlyDictionary.TryGetValue(node.Id, out var health);

            return new ProxyNodeItemViewModel(node, health);

        }).ToList());

        Nodes.ReplaceAll(prepared);



        UpdateNodesActiveState(_connectionCoordinator?.CurrentStatus?.ActiveNode?.Id, IsConnected);

        RebuildCountryChoices();

        RecalculateNodeCounts();

        ApplyNodeFilters();

    }



    [RelayCommand]

    public void SelectCoreFilter(string filter)

    {

        SelectedCoreFilter = filter;

    }



    [RelayCommand]
    public async Task ReloadCoresAsync()
    {
        try
        {
            var metadata = await _packageManager.GetAllPackageMetadataAsync(CancellationToken.None);
            var items = metadata.Select(item => new CorePackageItemViewModel(item))
                .Where(item => SelectedCoreFilter != "Supported" || item.HasAdapter).ToList();
            Cores.ReplaceAll(items);
        }
        catch (Exception)
        {
            CoreMaintenanceStatusText = StatusMessage = "Не удалось прочитать каталог ядер. Повторите попытку или откройте диагностику.";
        }
    }



    [RelayCommand(CanExecute = nameof(CanRunSettingsMaintenance))]
    public async Task CheckCoreUpdatesAsync()
    {
        if (IsCoreMaintenanceRunning) return;
        IsCoreMaintenanceRunning = true;
        StatusMessage = "Проверка обновлений сетевых ядер...";
        CoreMaintenanceStatusText = "Проверяем доступные версии ядер...";
        try
        {
            // ReloadCoresAsync replaces the observable collection, so work on a snapshot.
            foreach (var core in Cores.ToList())
                await _packageManager.CheckForUpdateAsync(core.CoreId, includePrereleases: false, CancellationToken.None);
            await ReloadCoresAsync();
            CoreMaintenanceStatusText = StatusMessage = "Проверка сетевых ядер завершена.";
        }
        catch (Exception ex)
        {
            CoreMaintenanceStatusText = StatusMessage = "Ошибка проверки ядер: " + ex.Message;
        }
        finally { IsCoreMaintenanceRunning = false; }
    }



    [RelayCommand(CanExecute = nameof(CanRunSettingsMaintenance))]

    public async Task DownloadCorePackageAsync(CorePackageItemViewModel? core)

    {

        if (core == null || IsCoreMaintenanceRunning) return;

        if (core.HasAdapter)

        {

            await InstallOrUpdateCoreAsync(core);

            return;

        }



        IsCoreMaintenanceRunning = true;

        CoreMaintenanceStatusText = $"{core.DisplayName}: скачивание пакета…";

        try

        {

            var progress = new Progress<double>(p =>

                CoreMaintenanceStatusText = $"{core.DisplayName}: загрузка {Math.Clamp((int)(p * 100), 0, 100)}%…");

            var metadata = await _packageManager.DownloadCandidateAsync(core.CoreId, CoreDownloadMode.Auto, progress, CancellationToken.None);

            var downloaded = metadata?.State == CoreInstallState.Staged

                && !string.IsNullOrWhiteSpace(metadata.CandidateExecutablePath)

                && File.Exists(metadata.CandidateExecutablePath);

            StatusMessage = downloaded

                ? $"{core.DisplayName}: пакет скачан и проверен по SHA-256. Запуск пока недоступен: требуется адаптер. Действующее ядро не изменено."

                : $"Не удалось скачать {core.DisplayName}: {metadata?.Events.LastOrDefault()?.Message ?? "нет подходящего проверенного пакета для Windows"}.";

        }

        catch (Exception)

        {

            StatusMessage = $"Не удалось скачать {core.DisplayName}. Проверьте подключение и повторите попытку.";

        }

        finally

        {

            CoreMaintenanceStatusText = StatusMessage;

            IsCoreMaintenanceRunning = false;

            await ReloadCoresAsync();

        }

    }



    [RelayCommand(CanExecute = nameof(CanRunSettingsMaintenance))]

    public async Task InstallOrUpdateCoreAsync(CorePackageItemViewModel? core)

    {

        if (core == null || IsCoreMaintenanceRunning)

        {

            return;

        }



        if (!core.HasAdapter)

        {

            StatusMessage = "Для " + core.DisplayName + " пока нет адаптера запуска в GXBRIEL_VPN.";

            CoreMaintenanceStatusText = StatusMessage;

            return;

        }



        StatusMessage = "Загрузка и установка ядра " + core.DisplayName + "...";

        CoreMaintenanceStatusText = "Готовим установку " + core.DisplayName + "...";

        IsCoreMaintenanceRunning = true;

        try

        {

            _ = 3;

            try

            {

                Progress<double> progress = new Progress<double>((double p) =>

                {

                    int value = Math.Clamp((int)Math.Round(p * 100.0), 0, 100);

                    CoreMaintenanceStatusText = $"{core.DisplayName}: загрузка {value}%...";

                });

                bool success = await _packageManager.InstallOrUpdateAsync(core.CoreId, null, progress, CancellationToken.None);

                await ReloadCoresAsync();

                var metadata = await _packageManager.GetPackageMetadataAsync(core.CoreId);

                StatusMessage = success

                    ? "Ядро " + core.DisplayName + " установлено. Действующее соединение не прерывается; новая версия используется при следующем подключении."

                    : "Не удалось установить " + core.DisplayName + ": " + (metadata?.Events.LastOrDefault()?.Message ?? "Подробности в диагностике.");

                CoreMaintenanceStatusText = StatusMessage;

            }

            catch (Exception ex)

            {

                StatusMessage = "Ошибка установки ядра: " + ex.Message;

                CoreMaintenanceStatusText = StatusMessage;

            }

        }

        finally

        {

            IsCoreMaintenanceRunning = false;

            await ReloadCoresAsync();

        }

    }



    [RelayCommand(CanExecute = nameof(CanRunSettingsMaintenance))]

    public async Task RepairCoreAsync(CorePackageItemViewModel? core)

    {

        if (core == null || IsCoreMaintenanceRunning)

        {

            return;

        }



        if (!core.HasAdapter)

        {

            StatusMessage = "Для " + core.DisplayName + " пока нет адаптера запуска в GXBRIEL_VPN.";

            CoreMaintenanceStatusText = StatusMessage;

            return;

        }



        StatusMessage = "Восстановление ядра " + core.DisplayName + "...";

        CoreMaintenanceStatusText = "Проверяем текущий путь и known-good версию для " + core.DisplayName + "...";

        IsCoreMaintenanceRunning = true;

        try

        {

            _ = 3;

            try

            {

                bool success = await _packageManager.RepairAsync(core.CoreId, CancellationToken.None);

                await ReloadCoresAsync();

                StatusMessage = (success ? ("Ядро " + core.DisplayName + " восстановлено.") : ("Не удалось восстановить " + core.DisplayName + "."));

                CoreMaintenanceStatusText = StatusMessage;

            }

            catch (Exception ex)

            {

                StatusMessage = "Ошибка восстановления ядра: " + ex.Message;

                CoreMaintenanceStatusText = StatusMessage;

            }

        }

        finally

        {

            IsCoreMaintenanceRunning = false;

            await ReloadCoresAsync();

        }

    }



    [RelayCommand(CanExecute = nameof(CanRunSettingsMaintenance))]

    public async Task InstallMinimalCoresAsync()

    {

        List<CorePackageItemViewModel> targets = Cores.Where((CorePackageItemViewModel c) =>

        {

            string coreId = c.CoreId;

            return (coreId == "xray" || coreId == "sing-box") ? true : false;

        }).ToList();

        await InstallCoreBatchAsync(targets, "минимальный набор");

    }



    [RelayCommand(CanExecute = nameof(CanRunSettingsMaintenance))]

    public async Task InstallAllSupportedCoresAsync()

    {

        List<CorePackageItemViewModel> targets = Cores.Where((CorePackageItemViewModel c) => c.HasAdapter).ToList();

        await InstallCoreBatchAsync(targets, "все поддерживаемые ядра");

    }



    [RelayCommand(CanExecute = nameof(CanRunSettingsMaintenance))]
    public async Task UpdateInstalledCoresAsync()
    {
        if (!CanRunSettingsMaintenance) return;
        List<CorePackageItemViewModel> targets;
        IsBusy = true;
        StatusMessage = "Чтение списка установленных ядер...";
        try
        {
            targets = (await _packageManager.GetAllPackageMetadataAsync(CancellationToken.None))
                .Select(m => new CorePackageItemViewModel(m)).Where(c => c.HasAdapter && c.IsInstalled).ToList();
        }
        catch (Exception)
        {
            CoreMaintenanceStatusText = StatusMessage = "Не удалось прочитать список установленных ядер. Повторите попытку или откройте диагностику.";
            return;
        }
        finally { IsBusy = false; }

        if (targets.Count == 0)
            CoreMaintenanceStatusText = StatusMessage = "Нет установленных поддерживаемых ядер для обновления.";
        else
            await InstallCoreBatchAsync(targets, "обновление установленных ядер");
    }



    private async Task InstallCoreBatchAsync(IReadOnlyList<CorePackageItemViewModel> targets, string label)

    {

        if (IsCoreMaintenanceRunning) return;

        if (targets.Count == 0)

        {

            CoreMaintenanceStatusText = StatusMessage = "Нет поддерживаемых ядер для установки.";

            return;

        }

        IsCoreMaintenanceRunning = true;

        var results = new List<string>();

        int ok = 0;

        try

        {

            for (int i = 0; i < targets.Count; i++)

            {

                var core = targets[i];

                if (core.IsPinned)

                {

                    results.Add(core.DisplayName + ": пропущено — версия закреплена.");

                    continue;

                }

                CoreMaintenanceStatusText = StatusMessage = $"{label}: {core.DisplayName} ({i + 1}/{targets.Count})…";

                try

                {

                    var progress = new Progress<double>(p =>

                        CoreMaintenanceStatusText = $"{core.DisplayName}: загрузка {Math.Clamp((int)(p * 100), 0, 100)}%…");

                    bool success = await _packageManager.InstallOrUpdateAsync(core.CoreId, null, progress, CancellationToken.None);

                    var metadata = await _packageManager.GetPackageMetadataAsync(core.CoreId);

                    if (success) ok++;

                    results.Add(success

                        ? $"{core.DisplayName}: установлено {metadata?.CurrentVersion}."

                        : $"{core.DisplayName}: {metadata?.Events.LastOrDefault()?.Message ?? "не удалось установить; подробности в диагностике"}.");

                }

                catch (Exception ex)

                {

                    results.Add(core.DisplayName + ": " + ex.Message);

                }

            }

            CoreMaintenanceStatusText = StatusMessage = $"{label}: успешно {ok}/{targets.Count}.\n" + string.Join("\n", results);
            ShowToast("Обслуживание ядер завершено", $"Успешно: {ok} из {targets.Count}. Подробности по каждому ядру — в разделе «Ядра».", ok == targets.Count ? NotificationSeverity.Success : NotificationSeverity.Warning);

        }

        finally

        {

            IsCoreMaintenanceRunning = false;

            await ReloadCoresAsync();

        }

    }



    [RelayCommand(CanExecute = nameof(CanRunSettingsMaintenance))]
    public async Task RollbackCoreAsync(CorePackageItemViewModel? core)
    {
        if (core == null || !core.CanRollback || IsCoreMaintenanceRunning) return;
        IsCoreMaintenanceRunning = true;
        CoreMaintenanceStatusText = StatusMessage = "Откат ядра " + core.DisplayName + "...";
        try
        {
            bool success = await _packageManager.RollbackAsync(core.CoreId, CancellationToken.None);
            await ReloadCoresAsync();
            CoreMaintenanceStatusText = StatusMessage = success
                ? "Ядро " + core.DisplayName + " возвращено на предыдущую версию."
                : "Не удалось выполнить откат ядра. Подробности доступны в диагностике.";
        }
        catch (Exception ex) { CoreMaintenanceStatusText = StatusMessage = "Ошибка отката ядра: " + ex.Message; }
        finally { IsCoreMaintenanceRunning = false; }
    }



    [RelayCommand(CanExecute = nameof(CanPinCore))]
    public async Task TogglePinCoreAsync(CorePackageItemViewModel? core)
    {
        if (!CanPinCore(core)) return;
        IsCoreMaintenanceRunning = true;
        CoreMaintenanceStatusText = StatusMessage = "Фиксация версии ядра...";
        try
        {
            bool success = await _packageManager.PinVersionAsync(core!.CoreId, core.CurrentVersion, CancellationToken.None);
            await ReloadCoresAsync();
            CoreMaintenanceStatusText = StatusMessage = success
                ? $"Версия ядра {core.DisplayName} зафиксирована ({core.CurrentVersion})."
                : "Не удалось закрепить версию ядра.";
            if (success) ShowToast("Версия ядра закреплена", "Эта версия будет пропускаться при пакетном обновлении ядер.", NotificationSeverity.Success, notifyTray: false);
        }
        catch (Exception ex) { CoreMaintenanceStatusText = StatusMessage = "Ошибка фиксации ядра: " + ex.Message; }
        finally { IsCoreMaintenanceRunning = false; }
    }



    private void OnHealthProgressChanged(HealthProgress p)
    {
        _ = DispatchToUiAsync(() =>
        {
            int num = p.Passed + p.Failed + p.Skipped;
            int value = ((p.Total > 0) ? (num * 100 / p.Total) : 0);
            TestProgressText = $"Проверено {num} из {p.Total} ({value}%)";
        });
    }

    private void OnNodeTested(NodeProbeResult r)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                NodeHealth? nodeHealth = await _healthRepo.GetNodeHealthAsync(r.NodeId).ConfigureAwait(false);
                await DispatchToUiAsync(() =>
                {
                    ProxyNodeItemViewModel? vm = Nodes.FirstOrDefault((ProxyNodeItemViewModel n) => n.Id == r.NodeId);
                    if (vm == null) return;
                    if (nodeHealth != null) vm.UpdateHealth(nodeHealth);
                    else vm.UpdateProbeResult(r);

                    if (!IsAnyTestingRunning)
                    {
                        RecalculateNodeCounts();
                    }
                });
            }
            catch
            {
            }
        });
    }



    [RelayCommand]

    public void ToggleStartWithWindows()

    {

        StartWithWindows = !StartWithWindows;

    }



    [RelayCommand]
    public async Task ExitApplicationAsync()
    {
        if (IsExiting && _shutdownCompleted) return;
        IsExiting = true;
        StatusMessage = "Завершение работы и восстановление сети...";

        try
        {
            _durationTimer?.Stop();
            _durationTimer = null;
            StopTrafficGraphAnimation();
            _toastDismissTimer?.Stop();
        }
        catch { }

        try
        {
            using var shutdownCts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            if (_subscriptionScheduler != null)
                await _subscriptionScheduler.StopAsync(shutdownCts.Token);
            if (_privateRouteOrchestrator != null &&
                (IsPrivateRouteMode || _privateRouteOrchestrator.CurrentStatus.State != PrivateRouteState.Disabled || _privateRouteOrchestrator.CurrentStatus.PrivacyLockActive))
                await _privateRouteOrchestrator.StopAsync(shutdownCts.Token);
            if (_connectionCoordinator != null)
                await _connectionCoordinator.DisconnectAsync(shutdownCts.Token);
        }
        catch { }
        finally
        {
            _shutdownCompleted = true;
        }

        System.Windows.Application.Current?.Shutdown(0);
    }



    public void CloseAllModals()

    {

        IsAddSubModalOpen = false;

        IsNodeDetailOpen = false;

        IsOnboardingOpen = false;

        IsExplainResultVisible = false;

    }



    partial void OnCurrentScreenChanged(string value)

    {

        if (value == "Home" && IsConnected && IsTrafficGraphVisible && !IsWindowSuspended)

        {

            RenderTrafficGraph();

        }

    }



    partial void OnInterfaceScalePercentChanged(int value)

    {

        if (!InterfaceScaleOptions.Contains(value))

        {

            InterfaceScalePercent = 100;

        }

        else

        {

            SaveCurrentPreferences();

        }

    }



    partial void OnMixedConcurrencyChanged(int value)

    {

        if (!MixedConcurrencyOptions.Contains(value) || value <= 0)

        {

            MixedConcurrency = 10;

        }

        else

        {

            SaveCurrentPreferences();

        }

    }



    private void SaveCurrentPreferencesDebounced(Func<Task>? postSaveAsync = null)
    {
        if (_isLoadingPreferences || _disposed) return;

        _savePrefsDebounceCts?.Cancel();
        _savePrefsDebounceCts?.Dispose();
        _savePrefsDebounceCts = new CancellationTokenSource();
        var token = _savePrefsDebounceCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(350, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || _disposed) return;
                await DispatchToUiAsync(() => SaveCurrentPreferences());
                if (postSaveAsync != null && !token.IsCancellationRequested)
                {
                    await postSaveAsync().ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        }, token);
    }

    private async Task SyncManualDnsToRoutingProfileAsync()
    {
        try
        {
            var profile = await _routingRepo.GetDefaultProfileAsync().ConfigureAwait(false);
            if (profile == null) return;

            var direct = ExtractCleanDnsAddress(DirectDnsText, "77.88.8.8");
            var proxy = ExtractCleanDnsAddress(ProxyDnsText, "https://1.1.1.1/dns-query");
            profile.DnsSettings.DirectDnsServer = direct;
            profile.DnsSettings.ProxyDnsServer = proxy;
            await _routingRepo.SaveProfileAsync(profile).ConfigureAwait(false);
        }
        catch { }
    }

    private static string ExtractCleanDnsAddress(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var first = raw.Split(',')[0].Trim();
        var parenIdx = first.IndexOf('(');
        if (parenIdx > 0) first = first[..parenIdx].Trim();
        return string.IsNullOrWhiteSpace(first) ? fallback : first;
    }

    partial void OnIsWindowSuspendedChanged(bool value)
    {
        if (!value && IsConnected)
        {
            ConnectionDurationText = (DateTime.UtcNow - _connectedAt).ToString("hh\\:mm\\:ss");
            if (IsTrafficGraphVisible)
            {
                RenderTrafficGraph();
            }
        }
    }

    partial void OnSelectedCoreFilterChanged(string value)
    {
        ObserveBackgroundTask(ReloadCoresAsync, "Ошибка загрузки ядер");
    }

    partial void OnSearchQueryChanged(string value)
    {
        _searchFilterDebounceCts?.Cancel();
        _searchFilterDebounceCts?.Dispose();
        _searchFilterDebounceCts = new CancellationTokenSource();
        CancellationToken token = _searchFilterDebounceCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(180, token);
                await DispatchToUiAsync((Action)ApplyNodeFilters);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                await DispatchToUiAsync(() => StatusMessage = "Ошибка фильтрации: " + ex.Message);
            }
        }, token);
    }

    partial void OnAutoPurgeDeadOnTestChanged(bool value)
    {
        SaveCurrentPreferences();
    }

    partial void OnNewSubUrlChanged(string value)
    {
        SubscriptionFormError = string.Empty;
        DetectSubFormat();
    }

    partial void OnNewSubUpdateIntervalMinutesChanged(int value)
    {
        SubscriptionFormError = string.Empty;
    }

    partial void OnDirectDnsTextChanged(string value)
    {
        SaveCurrentPreferencesDebounced(SyncManualDnsToRoutingProfileAsync);
    }

    partial void OnProxyDnsTextChanged(string value)
    {
        SaveCurrentPreferencesDebounced(SyncManualDnsToRoutingProfileAsync);
    }

    partial void OnSelectedAutomationPresetChanged(string value)
    {
        SaveCurrentPreferences();
    }

    partial void OnAutoSelectEnabledChanged(bool value)
    {
        SaveCurrentPreferences();
        ObserveBackgroundTask(SyncAutomationSettingsAsync, "Ошибка синхронизации автоматизации");
    }

    partial void OnAutoFailoverEnabledChanged(bool value)
    {
        _connectionCoordinator?.SetAutoFailoverEnabled(value);
        SaveCurrentPreferences();
        ObserveBackgroundTask(SyncAutomationSettingsAsync, "Ошибка синхронизации failover");
    }

    partial void OnBackgroundHealthEnabledChanged(bool value)
    {
        SaveCurrentPreferences();
        ObserveBackgroundTask(SyncAutomationSettingsAsync, "Ошибка синхронизации фоновой проверки");
    }

    partial void OnTestNewNodesAfterUpdateChanged(bool value)
    {
        SaveCurrentPreferences();
    }

    partial void OnExcludeDeadFromAutoChanged(bool value)
    {
        SaveCurrentPreferences();
        ObserveBackgroundTask(SyncAutomationSettingsAsync, "Ошибка синхронизации фильтра мёртвых узлов");
    }

    partial void OnHousekeepingEnabledChanged(bool value)
    {
        SaveCurrentPreferences();
    }

    partial void OnStartWithWindowsChanged(bool value)
    {
        if (!_isLoadingPreferences)
        {
            ApplyStartupPreference();
            ObserveBackgroundTask(SyncDesiredStartupSettingsAsync, "Ошибка сохранения настроек автозапуска");
        }
    }

    partial void OnStartMinimizedChanged(bool value)
    {
        SaveCurrentPreferences();
        ObserveBackgroundTask(SyncDesiredStartupSettingsAsync, "Ошибка сохранения настроек запуска в трей");
        if (!_isLoadingPreferences && StartWithWindows)
        {
            ApplyStartupPreference();
        }
    }

    partial void OnCloseToTrayChanged(bool value)
    {
        SaveCurrentPreferences();
    }

    partial void OnNotificationsEnabledChanged(bool value)
    {
        SaveCurrentPreferences();
    }

    partial void OnKillSwitchEnabledChanged(bool value)
    {
        if (!_isLoadingPreferences && value && OperatingSystem.IsWindows())
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            if (!new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
            {
                _isLoadingPreferences = true;
                KillSwitchEnabled = false;
                _isLoadingPreferences = false;
                StatusMessage = "Для работы Kill Switch требуются права администратора Windows.";
                ShowToast("Kill Switch", "Запустите GXBRIEL VPN от имени администратора для включения аппаратного Kill Switch.", NotificationSeverity.Warning);
                return;
            }
        }

        _connectionCoordinator?.SetKillSwitchEnabled(value);
        SaveCurrentPreferences();
        StatusMessage = (value ? "Kill Switch включён в настройках." : "Kill Switch выключен.");
    }

    partial void OnIsGroupingByCountryChanged(bool value)
    {
        SaveCurrentPreferences();
        ApplyGrouping();
    }

    partial void OnSpeedTestUrlChanged(string value)
    {
        SaveCurrentPreferencesDebounced();
    }

    partial void OnRealDelayUrlChanged(string value)
    {
        SaveCurrentPreferencesDebounced();
    }



    partial void OnIsPrivateRouteModeChanged(bool value)

    {

        SaveCurrentPreferences();

        if (value)

        {

            if (!IsConnected && !IsConnecting)

            {

                ConnectionStateText = "Private Route (Готов)";

            }

        }

        else if (!IsConnected && !IsConnecting)

        {

            ConnectionStateText = "Отключено";

        }

    }



    partial void OnSelectedCountryCodeChanged(string value)
    {
        if (_refreshingCountryChoices || value == null)
        {
            return;
        }

        if (_isRestoringCountrySelection)
        {
            _connectionCoordinator?.SetCountryFilter(value);
            _privateRouteOrchestrator?.SetCountryFilter(value);
            ApplyNodeFilters();
            SaveCurrentPreferences();
            _lastSelectedCountryCode = value;
            return;
        }

        var previousCountryCode = _lastSelectedCountryCode;
        if (!_isLoadingPreferences && (IsBusy || IsConnecting || IsAnyTestingRunning || IsConnectionStartPending || IsConnectionStopping))
        {
            RestoreCountrySelectionWithoutReconnect(previousCountryCode);
            StatusMessage = "Смену страны нельзя выполнить во время другой операции. Повторите после её завершения.";
            return;
        }

        _connectionCoordinator?.SetCountryFilter(value);
        _privateRouteOrchestrator?.SetCountryFilter(value);
        ApplyNodeFilters();
        SaveCurrentPreferences();

        if (!_isLoadingPreferences && IsPrivateRouteMode && IsConnected && _privateRouteOrchestrator != null)
        {
            var entryCountry = _privateRouteOrchestrator.CurrentStatus.EntryNodeCountry;
            if (!string.IsNullOrEmpty(value) && !string.Equals(entryCountry, value, StringComparison.OrdinalIgnoreCase))
            {
                ObserveBackgroundTask(
                    () => ReconnectPrivateRouteForCountryAsync(previousCountryCode, value),
                    "Ошибка смены входного сервера Private Route");
            }
            else if (string.IsNullOrEmpty(value))
            {
                StatusMessage = "Для Private Route выбран автовыбор страны входного узла.";
            }
        }

        if (!_isLoadingPreferences && IsConnected && !IsPrivateRouteMode && _connectionCoordinator != null)
        {
            var activeNode = _connectionCoordinator.CurrentStatus.ActiveNode;
            var shouldSwitch = _connectionCoordinator.IsAutoMode ||
                               (!string.IsNullOrEmpty(value) && (activeNode == null || !NodeCountry.Matches(activeNode, value)));
            if (shouldSwitch)
            {
                ObserveBackgroundTask(
                    () => ReconnectForCountryAsync(previousCountryCode, value, activeNode?.Id),
                    "Ошибка смены страны");
            }
        }

        _lastSelectedCountryCode = value;
    }

    private async Task ReconnectPrivateRouteForCountryAsync(string previousCountryCode, string requestedCountryCode)
    {
        await DispatchToUiAsync(async () =>
        {
            if (IsBusy || IsAnyTestingRunning || IsConnectionStartPending || IsConnectionStopping)
            {
                RestoreCountrySelectionWithoutReconnect(previousCountryCode);
                _privateRouteOrchestrator?.SetCountryFilter(previousCountryCode);
                StatusMessage = "Смена страны отменена: дождитесь завершения текущей операции.";
                return;
            }

            IsBusy = true;
            StatusMessage = $"Переключаем входной узел Private Route на страну {requestedCountryCode}…";
            try
            {
                await _privateRouteOrchestrator.StopAsync();
                _privateRouteOrchestrator.SetCountryFilter(requestedCountryCode);
                await _privateRouteOrchestrator.StartAsync(null);
            }
            catch (Exception ex)
            {
                StatusMessage = $"Не удалось переключить входной узел Private Route: {ex.Message}";
            }
            finally
            {
                IsBusy = false;
            }
        });
    }

}

