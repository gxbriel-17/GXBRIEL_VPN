using GXBRIEL.VPN.App.ViewModels;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Windows.IPC;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;

namespace GXBRIEL.VPN.App;

/// <summary>
/// Interaction logic for App.xaml
/// Handles single-instance enforcement via Named Mutex + Named Pipe IPC.
/// Secondary instances dispatch ShowWindow IPC and exit immediately.
/// Also manages the system-tray NotifyIcon for "close to tray" support.
/// </summary>
public partial class App : System.Windows.Application
{
    public App()
    {
        // Generated Main loads XAML after construction; hook errors before that load.
        WriteStartupStage("Constructed");
        AppDomain.CurrentDomain.UnhandledException += (s, args) =>
        {
            try
            {
                var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GXBRIEL_VPN", "logs");
                Directory.CreateDirectory(logDir);
                File.AppendAllText(Path.Combine(logDir, "crash.log"), $"[{DateTime.UtcNow:O}] UnhandledException: {args.ExceptionObject}\n");

                if (_isPrimaryInstance)
                {
                    var proxyManager = new GXBRIEL.VPN.Windows.Proxy.SystemProxyManager();
                    proxyManager.RestoreSnapshotAsync(null).GetAwaiter().GetResult();
                    GXBRIEL.VPN.Windows.PrivacyLock.WindowsPrivacyLockService.CleanOrphanedRulesOnStartupAsync().Wait(1500);
                }
            }
            catch { }
        };

        DispatcherUnhandledException += (s, args) =>
        {
            try
            {
                var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GXBRIEL_VPN", "logs");
                Directory.CreateDirectory(logDir);
                File.AppendAllText(Path.Combine(logDir, "crash.log"), $"[{DateTime.UtcNow:O}] DispatcherUnhandledException: {args.Exception}\n");

                // Do NOT tear down active VPN proxy or Privacy Lock on recoverable UI exceptions;
                // keep the tunnel protected and notify via status if possible.
                if (MainWindow?.DataContext is MainViewModel vm)
                {
                    vm.StatusMessage = $"Ошибка интерфейса: {args.Exception.Message}";
                }
                args.Handled = true;
            }
            catch { }
        };

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            WriteStartupStage($"ProcessExit code={System.Environment.ExitCode}");
            if (!_isPrimaryInstance) return;
            try
            {
                var proxyManager = new GXBRIEL.VPN.Windows.Proxy.SystemProxyManager();
                proxyManager.RestoreSnapshotAsync(null).GetAwaiter().GetResult();
            }
            catch { }
        };
    }

    private static void WriteStartupStage(string stage)
    {
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GXBRIEL_VPN", "logs");
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "startup.log"),
                $"[{DateTime.UtcNow:O}] pid={System.Environment.ProcessId} {stage}\n");
        }
        catch { /* Diagnostics must not prevent startup or shutdown. */ }
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private const int ASFW_ANY = -1;
    private const int SW_RESTORE = 9;

    private static void GrantForegroundPermission()
    {
        try
        {
            AllowSetForegroundWindow(ASFW_ANY);
        }
        catch { }
    }

    private static void BringWindowToFront(System.Windows.Window? window)
    {
        if (window == null) return;
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle != IntPtr.Zero)
            {
                ShowWindow(handle, SW_RESTORE);
                SetForegroundWindow(handle);
            }
        }
        catch { }
    }

    private SingleInstanceManager? _singleInstanceManager;
    private NotifyIcon? _trayIcon;
    private ContextMenuStrip? _trayMenu;
    private Font? _trayMenuBoldFont;
    private Icon? _trayIconResource;
    private MainViewModel? _boundTrayViewModel;
    private Action<string, string, NotificationSeverity>? _trayNotificationHandler;
    private System.ComponentModel.PropertyChangedEventHandler? _trayPropertyChangedHandler;
    private volatile bool _isPrimaryInstance;
    private volatile bool _isExiting;
    private volatile bool _mainWindowClosed;

    private static bool HasAnotherLiveAppProcess()
    {
        try
        {
            using var current = System.Diagnostics.Process.GetCurrentProcess();
            var candidates = System.Diagnostics.Process.GetProcessesByName(current.ProcessName);
            try
            {
                return candidates.Any(p => p.Id != current.Id && p.SessionId == current.SessionId && !p.HasExited);
            }
            finally
            {
                foreach (var p in candidates) p.Dispose();
            }
        }
        catch
        {
            return false;
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        WriteStartupStage("Resources loaded; OnStartup");

        var isSilentLaunch = e.Args.Any(arg => string.Equals(arg, "--silent", StringComparison.OrdinalIgnoreCase));

        for (int i = 0; i < e.Args.Length; i++)
        {
            if (e.Args[i] == "--capture-adaptive-home-screenshots" && i + 1 < e.Args.Length)
            {
                var dir = e.Args[++i];
                Diagnostics.ScreenshotCapture.CaptureAdaptiveHomeScreenshots(dir);
                Shutdown(0);
                return;
            }

            if (e.Args[i] == "--capture-screenshots" && i + 1 < e.Args.Length)
            {
                var dir = e.Args[++i];
                Diagnostics.ScreenshotCapture.CaptureScreenshots(dir);
                Shutdown(0);
                return;
            }
        }

        _singleInstanceManager = new SingleInstanceManager();
        var isFirst = _singleInstanceManager.TryAcquireSingleInstanceAsync().GetAwaiter().GetResult();
        WriteStartupStage($"SingleInstance primary={isFirst}");

        if (!isFirst)
        {
            // Secondary instance: forward ShowWindow to existing primary (with a brief retry during startup)
            bool forwarded = false;
            for (int attempt = 0; attempt < 2 && !forwarded; attempt++)
            {
                if (attempt > 0) Thread.Sleep(350);
                try
                {
                    GrantForegroundPermission();
                    var resp = Task.Run(() => _singleInstanceManager.SendCommandToExistingInstanceAsync(
                        IpcCommandType.ShowWindow,
                        null)).GetAwaiter().GetResult();
                    forwarded = resp != null && resp.Success;
                }
                catch
                {
                    forwarded = false;
                }
            }

            if (forwarded || HasAnotherLiveAppProcess())
            {
                WriteStartupStage(forwarded
                    ? "Existing window activated; secondary instance exiting"
                    : "Existing live process detected; secondary instance exiting without clobbering");
                _singleInstanceManager.Dispose();
                _singleInstanceManager = null;
                Shutdown(0);
                return;
            }

            // Only fall through if the previous owner genuinely died (no live process found)
            try { _singleInstanceManager.Dispose(); } catch { }
            _singleInstanceManager = null;
        }

        _isPrimaryInstance = true;

        // Clean stale proxy / orphaned firewall rules only after confirming we are the primary instance
        try
        {
            var proxyManager = new GXBRIEL.VPN.Windows.Proxy.SystemProxyManager();
            proxyManager.DetectAndRecoverStaleProxyAsync().GetAwaiter().GetResult();
        }
        catch { }

        try
        {
            _ = GXBRIEL.VPN.Windows.PrivacyLock.WindowsPrivacyLockService.CleanOrphanedRulesOnStartupAsync();
        }
        catch { }

        if (_singleInstanceManager != null)
        {
            _singleInstanceManager.CommandReceived += OnIpcCommandReceived;
        }
        base.OnStartup(e);

        var mainWindow = new MainWindow
        {
            IsSilentLaunch = isSilentLaunch
        };
        mainWindow.Closed += (_, _) => _mainWindowClosed = true;
        MainWindow = mainWindow;

        WriteStartupStage("MainWindow constructed");
        mainWindow.Loaded += (_, _) => WriteStartupStage("MainWindow loaded");
        InitTrayIcon(mainWindow);
        WriteStartupStage("Tray initialized");

        if (isSilentLaunch)
        {
            mainWindow.WindowState = WindowState.Minimized;
            mainWindow.Hide();

            // Window.Loaded does not fire until Show() is called, so initialize ViewModel explicitly for silent boot.
            if (mainWindow.DataContext is MainViewModel vm)
            {
                _ = Dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        await vm.InitializeAsync(isSilentLaunch: true);
                    }
                    catch (Exception ex)
                    {
                        WriteStartupStage($"Silent InitializeAsync failed: {ex.Message}");
                    }
                }, System.Windows.Threading.DispatcherPriority.Background);
            }
        }
        else
        {
            mainWindow.Show();
            mainWindow.WindowState = WindowState.Normal;
            mainWindow.Activate();
            mainWindow.Focus();
            BringWindowToFront(mainWindow);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isExiting = true;
        WriteStartupStage($"OnExit code={e.ApplicationExitCode}");

        if (_boundTrayViewModel != null)
        {
            if (_trayNotificationHandler != null)
                _boundTrayViewModel.NotificationDispatched -= _trayNotificationHandler;
            if (_trayPropertyChangedHandler != null)
                _boundTrayViewModel.PropertyChanged -= _trayPropertyChangedHandler;
            _boundTrayViewModel = null;
        }

        try
        {
            (MainWindow?.DataContext as IDisposable)?.Dispose();
        }
        catch
        {
            // Ignore during app teardown
        }

        try
        {
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            _trayMenu?.Dispose();
            _trayMenu = null;
            _trayMenuBoldFont?.Dispose();
            _trayMenuBoldFont = null;
            _trayIconResource?.Dispose();
            _trayIconResource = null;
        }
        catch { }

        if (_isPrimaryInstance)
        {
            try
            {
                var proxyManager = new GXBRIEL.VPN.Windows.Proxy.SystemProxyManager();
                proxyManager.RestoreSnapshotAsync(null).GetAwaiter().GetResult();
                GXBRIEL.VPN.Windows.PrivacyLock.WindowsPrivacyLockService.CleanOrphanedRulesOnStartupAsync().Wait(1500);
            }
            catch { }
        }

        _singleInstanceManager?.Release();
        _singleInstanceManager?.Dispose();
        _singleInstanceManager = null;
        base.OnExit(e);
    }

    // ─── Tray Icon ──────────────────────────────────────────────────────────

    private MainViewModel? GetActiveViewModel() => MainWindow?.DataContext as MainViewModel ?? _boundTrayViewModel;

    private void InitTrayIcon(MainWindow mainWindow)
    {
        var loadedIcon = LoadTrayIcon();
        if (!ReferenceEquals(loadedIcon, SystemIcons.Application))
        {
            _trayIconResource = loadedIcon;
        }

        _trayIcon = new NotifyIcon
        {
            Text = "GXBRIEL VPN",
            Icon = loadedIcon,
            Visible = true,
        };

        // Single left-click opens/restores the window cleanly without duplicate triggers
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ShowMainWindow();
            }
        };

        // Context menu
        var menu = new ContextMenuStrip();
        _trayMenu = menu;

        var showItem = new ToolStripMenuItem("Открыть GXBRIEL VPN");
        _trayMenuBoldFont = new Font(showItem.Font, System.Drawing.FontStyle.Bold);
        showItem.Font = _trayMenuBoldFont;
        showItem.Click += (_, _) => ShowMainWindow();
        menu.Items.Add(showItem);

        menu.Items.Add(new ToolStripSeparator());

        var connectItem = new ToolStripMenuItem("Подключить");
        connectItem.Click += (_, _) =>
        {
            var vm = GetActiveViewModel();
            if (vm != null && vm.HomePowerCommand.CanExecute(null))
            {
                vm.HomePowerCommand.Execute(null);
            }
        };
        menu.Items.Add(connectItem);

        var bestServerItem = new ToolStripMenuItem("⚡ Подключить лучший сервер");
        bestServerItem.Click += (_, _) =>
        {
            var vm = GetActiveViewModel();
            if (vm != null && vm.ConnectBestServerCommand.CanExecute(null))
            {
                vm.ConnectBestServerCommand.Execute(null);
            }
        };
        menu.Items.Add(bestServerItem);

        var countryMenu = new ToolStripMenuItem("🌍 Страна подключения");
        countryMenu.DropDownOpening += (_, _) =>
        {
            countryMenu.DropDownItems.Clear();
            if (GetActiveViewModel() is MainViewModel vm)
            {
                var allItem = new ToolStripMenuItem("🌐 Все страны (Автовыбор)", null, (_, _) =>
                {
                    vm.SelectedCountryCode = "";
                    if (!vm.IsConnected && !vm.IsConnecting) vm.ToggleConnectionCommand.Execute(null);
                })
                {
                    Checked = string.IsNullOrEmpty(vm.SelectedCountryCode)
                };
                countryMenu.DropDownItems.Add(allItem);
                countryMenu.DropDownItems.Add(new ToolStripSeparator());

                var choices = vm.CountryChoices.Where(c => !string.IsNullOrEmpty(c.Code)).ToList();
                if (choices.Count == 0)
                {
                    var emptyItem = new ToolStripMenuItem("Нет доступных стран") { Enabled = false };
                    countryMenu.DropDownItems.Add(emptyItem);
                }
                else
                {
                    foreach (var choice in choices)
                    {
                        var flag = string.IsNullOrWhiteSpace(choice.FlagEmoji) ? "📍" : choice.FlagEmoji;
                        var title = $"{flag} {choice.Name} ({choice.Count})";
                        var item = new ToolStripMenuItem(title, null, (_, _) =>
                        {
                            vm.SelectedCountryCode = choice.Code;
                            if (!vm.IsConnected && !vm.IsConnecting) vm.ToggleConnectionCommand.Execute(null);
                        })
                        {
                            Checked = string.Equals(vm.SelectedCountryCode, choice.Code, StringComparison.OrdinalIgnoreCase)
                        };
                        countryMenu.DropDownItems.Add(item);
                    }
                }
            }
        };
        menu.Items.Add(countryMenu);

        menu.Items.Add(new ToolStripSeparator());

        var routingMenu = new ToolStripMenuItem("Маршрутизация");
        var smartItem = new ToolStripMenuItem("Умный режим", null, (_, _) => GetActiveViewModel()?.SelectRoutingPresetCommand.Execute("Smart"));
        var fullItem = new ToolStripMenuItem("Весь трафик", null, (_, _) => GetActiveViewModel()?.SelectRoutingPresetCommand.Execute("Full"));
        var appsItem = new ToolStripMenuItem("Только приложения", null, (_, _) => GetActiveViewModel()?.SelectRoutingPresetCommand.Execute("Apps"));
        routingMenu.DropDownItems.Add(smartItem);
        routingMenu.DropDownItems.Add(fullItem);
        routingMenu.DropDownItems.Add(appsItem);
        menu.Items.Add(routingMenu);

        var modeTunItem = new ToolStripMenuItem("Режим: TUN (Весь трафик)");
        modeTunItem.Click += (_, _) =>
        {
            if (GetActiveViewModel() is MainViewModel vm)
            {
                if (vm.IsPrivateRouteMode) vm.SetProtectionModeCommand.Execute("Standard");
                vm.SetConnectionModeCommand.Execute("Tun");
            }
        };
        menu.Items.Add(modeTunItem);

        var modeProxyItem = new ToolStripMenuItem("Режим: Системный прокси");
        modeProxyItem.Click += (_, _) =>
        {
            if (GetActiveViewModel() is MainViewModel vm)
            {
                if (vm.IsPrivateRouteMode) vm.SetProtectionModeCommand.Execute("Standard");
                vm.SetConnectionModeCommand.Execute("SystemProxy");
            }
        };
        menu.Items.Add(modeProxyItem);

        var modePrivateItem = new ToolStripMenuItem("Режим: Private Route (Tor over VPN)");
        modePrivateItem.Click += (_, _) => GetActiveViewModel()?.SetProtectionModeCommand.Execute("PrivateRoute");
        menu.Items.Add(modePrivateItem);

        menu.Opening += (_, _) =>
        {
            if (GetActiveViewModel() is MainViewModel vm)
            {
                connectItem.Text = vm.IsConnectionStartPending ? "Отменить подключение"
                    : (vm.IsConnected || vm.IsConnecting) ? "Отключить VPN"
                    : "Подключить VPN";
                bestServerItem.Enabled = vm.ConnectBestServerCommand.CanExecute(null);

                smartItem.Checked = vm.IsSmartRoutingActive;
                fullItem.Checked = vm.IsFullRoutingActive;
                appsItem.Checked = vm.IsAppsRoutingActive;

                modeTunItem.Checked = !vm.IsPrivateRouteMode && vm.IsTunModeActive;
                modeProxyItem.Checked = !vm.IsPrivateRouteMode && vm.IsSystemProxyModeActive;
                modePrivateItem.Checked = vm.IsPrivateRouteMode;
            }
        };

        menu.Items.Add(new ToolStripSeparator());

        var repairItem = new ToolStripMenuItem("🛠️ Экстренный ремонт сети (Сброс)");
        repairItem.Click += (_, _) => GetActiveViewModel()?.EmergencyNetworkResetCommand.Execute(null);
        menu.Items.Add(repairItem);

        menu.Items.Add(new ToolStripSeparator());

        var exitItem = new ToolStripMenuItem("Выход");
        exitItem.Click += (_, _) =>
        {
            if (GetActiveViewModel() is MainViewModel vm)
                vm.ExitApplicationCommand.Execute(null);
            else
                Shutdown(0);
        };
        menu.Items.Add(exitItem);

        _trayIcon.ContextMenuStrip = menu;

        if (mainWindow.DataContext is MainViewModel mainVm)
        {
            _boundTrayViewModel = mainVm;

            _trayNotificationHandler = (title, message, severity) =>
            {
                if (_isExiting || Dispatcher.HasShutdownStarted) return;
                Dispatcher.BeginInvoke(() =>
                {
                    if (_isExiting || _trayIcon == null || !mainVm.NotificationsEnabled) return;
                    var tipIcon = severity switch
                    {
                        NotificationSeverity.Error => ToolTipIcon.Error,
                        NotificationSeverity.Warning => ToolTipIcon.Warning,
                        _ => ToolTipIcon.Info
                    };
                    _trayIcon.ShowBalloonTip(3500, $"GXBRIEL VPN · {title}", message, tipIcon);
                });
            };
            mainVm.NotificationDispatched += _trayNotificationHandler;

            _trayPropertyChangedHandler = (_, propArgs) =>
            {
                if (propArgs.PropertyName is nameof(MainViewModel.IsConnected) or nameof(MainViewModel.ConnectionStateText) or nameof(MainViewModel.SelectedNode) or nameof(MainViewModel.ServerNodeLabel))
                {
                    if (_isExiting || Dispatcher.HasShutdownStarted) return;
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_isExiting || _trayIcon == null) return;
                        var isConn = mainVm.IsConnected;
                        var status = isConn
                            ? $"GXBRIEL VPN · Подключено: {mainVm.ServerNodeLabel}"
                            : "GXBRIEL VPN · Отключено";
                        if (status.Length > 63) status = status[..60] + "...";
                        _trayIcon.Text = status;
                    });
                }
            };
            mainVm.PropertyChanged += _trayPropertyChangedHandler;
        }
    }

    private void ShowMainWindow()
    {
        void RestoreWindow()
        {
            if (_isExiting) return;
            try
            {
                var window = MainWindow as MainWindow;
                if (window == null || _mainWindowClosed)
                {
                    var existingVm = GetActiveViewModel();
                    window = new MainWindow(existingVm ?? new MainViewModel());
                    window.Closed += (_, _) => _mainWindowClosed = true;
                    _mainWindowClosed = false;
                    MainWindow = window;
                }

                // Ensure first-time show after --silent does not immediately re-hide in Loaded.
                window.IsSilentLaunch = false;

                if (!window.IsVisible)
                {
                    window.Show();
                }

                if (window.WindowState == WindowState.Minimized)
                {
                    window.WindowState = WindowState.Normal;
                }

                window.ShowInTaskbar = true;

                if (window.DataContext is MainViewModel viewModel)
                {
                    viewModel.IsWindowSuspended = false;
                }

                window.Activate();
                window.Topmost = true;
                window.Topmost = false;
                window.Focus();
                BringWindowToFront(window);
            }
            catch (Exception ex)
            {
                WriteStartupStage($"RestoreWindow exception: {ex.Message}");
            }
        }

        try
        {
            if (Dispatcher.CheckAccess())
            {
                RestoreWindow();
            }
            else
            {
                Dispatcher.BeginInvoke((Action)RestoreWindow, System.Windows.Threading.DispatcherPriority.Normal);
            }
        }
        catch (Exception ex)
        {
            WriteStartupStage($"ShowMainWindow exception: {ex.Message}");
        }
    }

    private static Icon LoadTrayIcon()
    {
        try
        {
            // Try to load the .ico from the app directory first
            var icoPath = Path.Combine(AppContext.BaseDirectory, "GXBRIEL_VPN.ico");
            if (File.Exists(icoPath))
                return new Icon(icoPath);

            // Walk up a few levels looking for the icon (dev / repo layout)
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent!)
            {
                var candidate = Path.Combine(dir.FullName, "GXBRIEL_VPN.ico");
                if (File.Exists(candidate))
                    return new Icon(candidate);
                candidate = Path.Combine(dir.FullName, "src", "GXBRIEL.VPN.App", "GXBRIEL_VPN.ico");
                if (File.Exists(candidate))
                    return new Icon(candidate);
            }

            // Last resort: extract the icon embedded in our own executable
            var exePath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            if (!string.IsNullOrEmpty(exePath))
            {
                var extracted = Icon.ExtractAssociatedIcon(exePath);
                if (extracted != null) return extracted;
            }
        }
        catch { }

        return SystemIcons.Application;
    }

    // ─── IPC ────────────────────────────────────────────────────────────────

    private async System.Threading.Tasks.Task<IpcResponse> OnIpcCommandReceived(IpcMessage msg)
    {
        string? stateSummary = null;

        if (msg.Command == IpcCommandType.ShowWindow)
        {
            await Dispatcher.InvokeAsync(ShowMainWindow);
        }
        else if (msg.Command == IpcCommandType.Connect)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (MainWindow?.DataContext is MainViewModel vm)
                {
                    vm.NavigateCommand.Execute("Home");
                    if (!vm.IsConnected && !vm.IsConnecting)
                    {
                        if (vm.ToggleConnectionCommand.CanExecute(null))
                            vm.ToggleConnectionCommand.Execute(null);
                        else if (vm.ConnectBestServerCommand.CanExecute(null))
                            vm.ConnectBestServerCommand.Execute(null);
                    }
                }
            });
        }
        else if (msg.Command == IpcCommandType.Disconnect)
        {
            await Dispatcher.InvokeAsync(async () =>
            {
                if (MainWindow?.DataContext is MainViewModel vm)
                {
                    await vm.StopConnectionForModeAsync(vm.IsPrivateRouteMode);
                }
            }).Task.Unwrap();
        }

        await Dispatcher.InvokeAsync(() =>
        {
            if (MainWindow?.DataContext is MainViewModel vm)
            {
                if (!string.IsNullOrWhiteSpace(msg.Payload))
                {
                    var payload = msg.Payload.Trim();
                    if (payload.StartsWith("Navigate:", StringComparison.OrdinalIgnoreCase))
                    {
                        var page = payload["Navigate:".Length..].Trim();
                        vm.NavigateCommand.Execute(page);
                    }
                    else if (payload.StartsWith("SetProtectionMode:", StringComparison.OrdinalIgnoreCase))
                    {
                        var mode = payload["SetProtectionMode:".Length..].Trim();
                        vm.SetProtectionModeCommand.Execute(mode);
                    }
                    else if (payload.StartsWith("SelectPreset:", StringComparison.OrdinalIgnoreCase))
                    {
                        var preset = payload["SelectPreset:".Length..].Trim();
                        vm.SelectRoutingPresetCommand.Execute(preset);
                    }
                    else if (payload.Equals("RunSpeedTest", StringComparison.OrdinalIgnoreCase))
                    {
                        if (vm.RunSpeedTestAllCommand.CanExecute(null))
                            vm.RunSpeedTestAllCommand.Execute(null);
                    }
                }

                stateSummary = System.Text.Json.JsonSerializer.Serialize(new
                {
                    IsConnected = vm.IsConnected,
                    IsConnecting = vm.IsConnecting,
                    IsPrivateRouteMode = vm.IsPrivateRouteMode,
                    ActiveNode = vm.SelectedNode?.DisplayName,
                    StatusMessage = vm.StatusMessage,
                    ConnectionStateText = vm.ConnectionStateText,
                    DownSpeed = vm.TrafficDownText,
                    UpSpeed = vm.TrafficUpText,
                    ActiveRoutingPreset = vm.ActiveRoutingPreset
                });
            }
        });

        return new IpcResponse
        {
            Success = true,
            Message = "Handled",
            StateSummary = stateSummary
        };
    }
}
