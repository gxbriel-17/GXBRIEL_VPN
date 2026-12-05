using System.Windows;

using System.Windows.Controls;

using System.Windows.Input;

using System.Windows.Controls.Primitives;

using System.Windows.Media;

using System.Windows.Media.Media3D;

using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;

using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;

using ComboBox = System.Windows.Controls.ComboBox;

using ScrollBar = System.Windows.Controls.Primitives.ScrollBar;

using GXBRIEL.VPN.App.Services;

using GXBRIEL.VPN.App.ViewModels;

using System.Runtime.InteropServices;

using System.Windows.Interop;



namespace GXBRIEL.VPN.App;



public partial class MainWindow : Window

{

    public bool SuppressAutoInitialize { get; set; }

    public bool IsSilentLaunch { get; set; }

    private readonly Dictionary<FrameworkElement, IInputElement?> _modalFocus = new();



    private static bool IsInteractiveSource(DependencyObject? source)

    {

        while (source != null)

        {

            if (source is ButtonBase or TextBoxBase or PasswordBox or ComboBox or ScrollBar)

                return true;

            if (source is DataGridRow) return false;

            source = source is Visual or Visual3D

                ? VisualTreeHelper.GetParent(source)

                : LogicalTreeHelper.GetParent(source);

        }

        return false;

    }



    private void Modal_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)

    {

        if (sender is not FrameworkElement modal) return;

        if (modal.IsVisible)

        {

            _modalFocus[modal] = Keyboard.FocusedElement;

            Dispatcher.InvokeAsync(() =>

            {

                if (!modal.IsVisible) return;

                modal.Focus();

                modal.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));

            }, System.Windows.Threading.DispatcherPriority.Input);

        }

        else if (_modalFocus.Remove(modal, out var previous) && previous is UIElement { IsVisible: true, IsEnabled: true })

        {

            Keyboard.Focus(previous);

        }

    }



    public MainWindow() : this(new MainViewModel())

    {

    }



    // Presentation-only previews do not need to start networking services.

    public MainWindow(MainViewModel? viewModel)

    {

        InitializeComponent();

        DataContext = viewModel;

        Loaded += MainWindow_Loaded;

        StateChanged += MainWindow_StateChanged;

        PreviewMouseWheel += ForwardNestedScroll;

        HomeScrollViewer.AddHandler(RequestBringIntoViewEvent, new RequestBringIntoViewEventHandler((_, args) =>

        {

            args.Handled = true;

        }), true);

    }



    private void ForwardNestedScroll(object sender, MouseWheelEventArgs e)

    {

        if (e.Handled || e.Delta == 0) return;

        var source = e.OriginalSource as DependencyObject;

        ScrollViewer? inner = null;

        while (source != null)

        {

            if (source is ScrollViewer scroll)

            {

                bool canScroll = e.Delta > 0 ? scroll.VerticalOffset > 0

                    : scroll.VerticalOffset < scroll.ScrollableHeight;

                if (canScroll)

                {

                    if (inner == null) return; // Let the nearest scroll viewer handle its own input.

                    scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta);

                    e.Handled = true;

                    return;

                }

                inner ??= scroll;

            }

            source = source is Visual or Visual3D

                ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);

        }

    }



    private static bool IsTextInputSource(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is TextBoxBase or PasswordBox or ComboBox)
                return true;

            source = source is Visual or Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }

        return false;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!SuppressAutoInitialize && DataContext is MainViewModel vm)
            {
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                await vm.InitializeAsync(IsSilentLaunch);
                UserPreferencesManager.RestoreDataGridLayout(ServersDataGrid, vm.CurrentPreferences);

                if (IsSilentLaunch)
                {
                    WindowState = WindowState.Minimized;
                    if (vm.CloseToTray)
                    {
                        Hide();
                    }
                }
            }

            if (!SuppressAutoInitialize)
            {
                var workArea = SystemParameters.WorkArea;
                if (Height > workArea.Height)
                {
                    Height = Math.Max(566, workArea.Height - 30);
                }

                if (Width > workArea.Width)
                {
                    Width = Math.Max(706, workArea.Width - 30);
                }
            }

            MaxHeight = SystemParameters.WorkArea.Height + 14;
            MaxWidth = SystemParameters.WorkArea.Width + 14;
            UpdateMaximizeButtonVisuals();
            ApplyResponsiveLayout();
            HomeScrollViewer.ScrollToTop();
        }
        catch (Exception ex)
        {
            if (DataContext is MainViewModel vm)
            {
                vm.StatusMessage = $"Ошибка инициализации окна: {ex.Message}";
            }
        }
    }



    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)

    {

        ApplyResponsiveLayout();

    }



    private void ApplyResponsiveLayout()
    {
        if (!IsLoaded) return;

        var width = ActualWidth;
        var height = ActualHeight;
        var isCompact = width < 900;
        SidebarColumn.Width = new GridLength(isCompact ? 72 : 212);
        SidebarContainer.Padding = isCompact ? new Thickness(10, 16, 10, 16) : new Thickness(14, 16, 14, 16);
        MainViewport.Margin = new Thickness(16);
        MainContentContainer.MaxWidth = double.PositiveInfinity;
        MainContentContainer.HorizontalAlignment = global::System.Windows.HorizontalAlignment.Stretch;

        var availableWidth = Math.Max(0, width - (isCompact ? 72 : 212) - 32);
        var stackedHome = availableWidth < 700;
        var heroWidth = Math.Clamp(availableWidth * 0.36, 350, 440);
        MainContentContainer.ColumnDefinitions[0].Width = stackedHome
            ? new GridLength(1, GridUnitType.Star) : new GridLength(heroWidth);
        MainContentContainer.ColumnDefinitions[1].Width = stackedHome
            ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        MainContentContainer.RowDefinitions[0].Height = stackedHome ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        Grid.SetRow(SecondaryZone, stackedHome ? 1 : 0);
        Grid.SetColumn(SecondaryZone, stackedHome ? 0 : 1);

        var viewportHeight = HomeScrollViewer.ViewportHeight > 0
            ? HomeScrollViewer.ViewportHeight
            : (HomeScrollViewer.ActualHeight > 0 ? HomeScrollViewer.ActualHeight : Math.Max(580, height - 90));
        MainContentContainer.MinHeight = 0;
        MainContentContainer.Height = stackedHome ? double.NaN : Math.Max(560, HomeScrollViewer.ActualHeight);
        HeroZone.Height = stackedHome ? 400 : double.NaN;
        HeroZone.VerticalAlignment = global::System.Windows.VerticalAlignment.Stretch;
        HeroZone.HorizontalAlignment = global::System.Windows.HorizontalAlignment.Stretch;
        SecondaryZone.Height = stackedHome ? 540 : double.NaN;
        SecondaryZone.Width = double.NaN;
        SecondaryZone.VerticalAlignment = global::System.Windows.VerticalAlignment.Stretch;
        SecondaryZone.HorizontalAlignment = global::System.Windows.HorizontalAlignment.Stretch;

        HeroColumn.Width = double.NaN;
        HeroColumn.HorizontalAlignment = global::System.Windows.HorizontalAlignment.Stretch;
        HeroColumn.ColumnDefinitions[1].Width = stackedHome ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(HeroConnectionPanel, 0);
        Grid.SetRowSpan(HeroConnectionPanel, stackedHome ? 2 : 1);
        Grid.SetColumn(ServerSelectionCard, stackedHome ? 1 : 0);
        Grid.SetRow(ServerSelectionCard, stackedHome ? 1 : 2);
        ServerSelectionCard.VerticalAlignment = stackedHome ? VerticalAlignment.Center : VerticalAlignment.Stretch;
        Grid.SetColumn(RoutingModeCard, stackedHome ? 1 : 0);
        Grid.SetRow(RoutingModeCard, stackedHome ? 2 : 3);
        Grid.SetColumn(HeroSecurityFooter, 0);
        Grid.SetRow(HeroSecurityFooter, 1);

        HeroConnectionPanel.Margin = stackedHome ? new Thickness(0, 0, 16, 0) : new Thickness(0);
        HeroHeadline.FontSize = stackedHome ? 22 : 26;
        SecondaryZone.Margin = stackedHome ? new Thickness(0, 16, 0, 0) : new Thickness(16, 0, 0, 0);
        var fourColumns = stackedHome || availableWidth - heroWidth - 16 >= 620;
        TrafficStatsGrid.Columns = fourColumns ? 4 : 2;
        UpdateTrafficStatsMargins(fourColumns);

        var powerSize = stackedHome ? 108 : viewportHeight >= 760 ? 172 : viewportHeight >= 640 ? 140 : viewportHeight >= 600 ? 116 : 96;
        PowerButton.Width = PowerButton.Height = powerSize;
        // Reserve the aura's largest animation frame, including its scaled shadow,
        // so WPF layout clipping cannot cut off the right/bottom edges.
        HeroPowerWell.Width = HeroPowerWell.Height = Math.Ceiling((powerSize + 26 + 24) * 1.12);
        IdleAmbientRing.Width = IdleAmbientRing.Height = powerSize + 8;
        IdleAmbientRing.CornerRadius = new CornerRadius((powerSize + 8) / 2.0);
        ConnectedAuraRing.Width = ConnectedAuraRing.Height = powerSize + 26;
        ConnectedAuraRing.CornerRadius = new CornerRadius((powerSize + 26) / 2.0);
        ConnectingRadarRing.Width = ConnectingRadarRing.Height = powerSize + 12;
        ConnectingRadarRing.CornerRadius = new CornerRadius((powerSize + 12) / 2.0);

        SetSidebarRail(isCompact);
        SetReadyStripLayout(isCompact || (!stackedHome && availableWidth - heroWidth < 500));
        SetRouteVisualization(stackedHome || availableWidth - heroWidth < 700);
        if (DataContext is MainViewModel vm) vm.UpdateWindowWidth(width);
    }



    private void UpdateTrafficStatsMargins(bool fourColumns)
    {
        if (TileDownload == null || TileUpload == null || TilePeakSpeed == null || TileTotalTraffic == null) return;

        if (fourColumns)
        {
            TileDownload.Margin = new Thickness(0, 0, 6, 0);
            TileUpload.Margin = new Thickness(6, 0, 6, 0);
            TilePeakSpeed.Margin = new Thickness(6, 0, 6, 0);
            TileTotalTraffic.Margin = new Thickness(6, 0, 0, 0);
        }
        else
        {
            TileDownload.Margin = new Thickness(0, 0, 6, 8);
            TileUpload.Margin = new Thickness(6, 0, 0, 8);
            TilePeakSpeed.Margin = new Thickness(0, 0, 6, 0);
            TileTotalTraffic.Margin = new Thickness(6, 0, 0, 0);
        }
    }

    private void SetSidebarRail(bool isCompact)

    {

        SidebarHeader.Visibility = Visibility.Collapsed;

        foreach (var text in new[] { HomeNavText, ServersNavText, SubscriptionsNavText, RoutingNavText, SettingsNavText })

        {

            text.Visibility = isCompact ? Visibility.Collapsed : Visibility.Visible;

        }



        foreach (var icon in new[] { HomeNavIcon, ServersNavIcon, SubscriptionsNavIcon, RoutingNavIcon, SettingsNavIcon })

        {

            icon.Margin = isCompact ? new Thickness(0) : new Thickness(0, 0, 11, 0);

            icon.FontSize = isCompact ? 17 : 14;

            icon.HorizontalAlignment = isCompact ? global::System.Windows.HorizontalAlignment.Center : global::System.Windows.HorizontalAlignment.Left;

            if (icon.Parent is FrameworkElement parent)

            {

                parent.HorizontalAlignment = isCompact ? global::System.Windows.HorizontalAlignment.Center : global::System.Windows.HorizontalAlignment.Left;

            }

        }

    }



    private void SetRouteVisualization(bool isCompact)
    {
        RouteVisualization.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
        RouteVisualization.RowDefinitions[1].Height = isCompact ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        for (var i = 0; i < RouteVisualization.ColumnDefinitions.Count; i++)
            RouteVisualization.ColumnDefinitions[i].Width = isCompact
                ? (i == 0 || i == 2 ? new GridLength(1, GridUnitType.Star) : new GridLength(i == 1 ? 20 : 0))
                : (i % 2 == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(24));
        for (var i = 0; i < RouteVisualization.Children.Count; i++)
        {
            if (RouteVisualization.Children[i] is not FrameworkElement child) continue;
            Grid.SetColumn(child, isCompact ? (i < 3 ? i : i == 3 ? 1 : i - 4) : i);
            Grid.SetRow(child, isCompact && i >= 4 ? 1 : 0);
            child.Margin = isCompact && i >= 4 ? new Thickness(0, 12, 0, 0) : new Thickness(0);
            child.Visibility = isCompact && i == 3 ? Visibility.Collapsed : Visibility.Visible;
            if (child is TextBlock arrow) arrow.Text = "→";
        }
    }



    private void SetReadyStripLayout(bool isCompact)

    {

        if (ReadyStripGrid.ColumnDefinitions.Count != 3)

        {

            return;

        }



        if (isCompact)

        {

            ReadyStripGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);

            ReadyStripGrid.ColumnDefinitions[1].Width = new GridLength(0);

            ReadyStripGrid.ColumnDefinitions[2].Width = new GridLength(0);



            while (ReadyStripGrid.RowDefinitions.Count < 3)

            {

                ReadyStripGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            }



            for (var i = 0; i < ReadyStripGrid.Children.Count; i++)

            {

                if (ReadyStripGrid.Children[i] is FrameworkElement child)

                {

                    Grid.SetColumn(child, 0);

                    Grid.SetRow(child, i);

                    child.Margin = i == 0 ? new Thickness(8, 0, 8, 0) : new Thickness(8, 8, 8, 0);

                }

            }

        }

        else

        {

            ReadyStripGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);

            ReadyStripGrid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);

            ReadyStripGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);



            for (var i = 0; i < ReadyStripGrid.Children.Count; i++)

            {

                if (ReadyStripGrid.Children[i] is FrameworkElement child)

                {

                    Grid.SetColumn(child, i);

                    Grid.SetRow(child, 0);

                    child.Margin = new Thickness(8, 0, 8, 0);

                }

            }

        }

    }



    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)

    {

        if (e.ClickCount == 2)

        {

            MaximizeRestore();

        }

        else

        {

            DragMove();

        }

    }



    private void Minimize_Click(object sender, RoutedEventArgs e)

    {

        WindowState = WindowState.Minimized;

    }



    private void MaximizeRestore_Click(object sender, RoutedEventArgs e)

    {

        MaximizeRestore();

    }



    private void MainWindow_StateChanged(object? sender, EventArgs e)

    {

        UpdateMaximizeButtonVisuals();

        if (DataContext is MainViewModel vm)

        {

            if (WindowState == WindowState.Minimized)

            {

                vm.IsWindowSuspended = true;

                GXBRIEL.VPN.Windows.Diagnostics.WindowsMemoryOptimizer.TrimWorkingSet();

            }

            else

            {

                vm.IsWindowSuspended = false;

            }

        }

    }



    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.CloseToTray && !vm.IsExiting)
        {
            UserPreferencesManager.SaveDataGridLayout(ServersDataGrid, vm.CurrentPreferences);
            vm.IsWindowSuspended = true;
            Hide();
            GXBRIEL.VPN.Windows.Diagnostics.WindowsMemoryOptimizer.TrimWorkingSet();
            return;
        }

        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            UserPreferencesManager.SaveDataGridLayout(ServersDataGrid, vm.CurrentPreferences);
            if (vm.CloseToTray && !vm.IsExiting)
            {
                e.Cancel = true;
                vm.IsWindowSuspended = true;
                Hide();
                GXBRIEL.VPN.Windows.Diagnostics.WindowsMemoryOptimizer.TrimWorkingSet();
                return;
            }
            else if (!vm.IsExiting)
            {
                // Cancel synchronous close and perform non-blocking async teardown before Shutdown(0)
                e.Cancel = true;
                vm.ExitApplicationCommand.Execute(null);
                return;
            }
        }

        base.OnClosing(e);
    }

    private void ServersDataGrid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        if (DataContext is MainViewModel vm && !string.IsNullOrWhiteSpace(e.Column.SortMemberPath))
        {
            e.Handled = true;
            vm.SortServersByCommand.Execute(e.Column.SortMemberPath);
        }
    }



    private void ServersDataGrid_ColumnReordered(object? sender, System.Windows.Controls.DataGridColumnEventArgs e)

    {

        if (DataContext is MainViewModel vm)

        {

            UserPreferencesManager.SaveDataGridLayout(ServersDataGrid, vm.CurrentPreferences);

        }

    }



    private void DataGridRow_MouseDoubleClick(object sender, MouseButtonEventArgs e)

    {

        if (e.ChangedButton != MouseButton.Left || IsInteractiveSource(e.OriginalSource as DependencyObject)) return;

        if (sender is DataGridRow row && row.Item is ProxyNodeItemViewModel item && DataContext is MainViewModel vm

            && !vm.IsAnyTestingRunning && vm.ConnectToNodeCommand.CanExecute(item))

        {

            e.Handled = true;

            vm.ConnectToNodeCommand.Execute(item);

        }

    }



    private void MaximizeRestore()

    {

        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        UpdateMaximizeButtonVisuals();

    }



    private void UpdateMaximizeButtonVisuals()

    {

        if (MaximizeButton == null || MaximizeIcon == null) return;



        if (WindowState == WindowState.Maximized)

        {

            MaximizeButton.ToolTip = "Восстановить";

            MaximizeButton.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "Восстановить окно");

            MaximizeIcon.Data = System.Windows.Media.Geometry.Parse("M 2,0 L 10,0 L 10,8 L 8,8 M 8,2 L 0,2 L 0,10 L 8,10 Z");

        }

        else

        {

            MaximizeButton.ToolTip = "Развернуть";

            MaximizeButton.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "Развернуть окно");

            MaximizeIcon.Data = System.Windows.Media.Geometry.Parse("M 0,0 L 10,0 L 10,10 L 0,10 Z");

        }

    }



    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)

    {

        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        var hasControl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;



        if (e.Handled || DataContext is not MainViewModel model) return;

        if (model.IsNotificationCenterOpen && key == Key.Escape)
        {
            model.CloseNotificationCenterCommand.Execute(null);
            e.Handled = true;
            return;
        }

        var modalOpen = model.IsNotificationCenterOpen || model.IsAddSubModalOpen || model.IsNodeDetailOpen || model.IsDiagnosticModalOpen || model.IsOnboardingOpen;

        if (key != Key.Escape)

        {

            if (modalOpen) return;

            if (Keyboard.Modifiers == ModifierKeys.Control && key == Key.F)
            {
                e.Handled = true;
                model.CurrentScreen = "Servers";
                Dispatcher.InvokeAsync(() => { ServerSearchBox.Focus(); ServerSearchBox.SelectAll(); });
                return;
            }

            if (IsTextInputSource(e.OriginalSource as DependencyObject)) return;

            if (Keyboard.Modifiers == ModifierKeys.Control && key is Key.E or Key.R or Key.T)
            {
                e.Handled = true;
                if (key == Key.E) ExecuteServerTestShortcut(vm => vm.TestPingAndSpeedCommand);
                else if (key == Key.R) ExecuteServerTestShortcut(vm => vm.TestTcpPingBatchCommand);
                else ExecuteServerTestShortcut(vm => vm.RunSpeedTestBatchCommand);
                return;
            }

            if (model.CurrentScreen != "Servers") return;

            if (Keyboard.Modifiers != ModifierKeys.None && Keyboard.Modifiers != ModifierKeys.Control) return;

            if (key is Key.Enter or Key.Space or Key.Delete && (!ServersDataGrid.IsKeyboardFocusWithin || IsInteractiveSource(e.OriginalSource as DependencyObject))) return;

            if (hasControl && key is Key.A or Key.C or Key.V && IsInteractiveSource(e.OriginalSource as DependencyObject)) return;

        }



        if (hasControl)

        {

            if (key == Key.A)

            {

                if (e.OriginalSource is not System.Windows.Controls.TextBox)

                {

                    e.Handled = true;

                    ServersDataGrid.SelectAll();

                    ServersDataGrid.Focus();

                }

            }

            else if (key == Key.E)

            {

                e.Handled = true;

                ExecuteServerTestShortcut(vm => vm.TestPingAndSpeedCommand);

            }

            else if (key == Key.R)

            {

                e.Handled = true;

                ExecuteServerTestShortcut(vm => vm.TestTcpPingBatchCommand);

            }

            else if (key == Key.C)

            {

                if (e.OriginalSource is not System.Windows.Controls.TextBox && DataContext is MainViewModel vm && ServersDataGrid.SelectedItem is ProxyNodeItemViewModel selected)

                {

                    e.Handled = true;

                if (vm.CopyNodeUriCommand.CanExecute(selected)) vm.CopyNodeUriCommand.Execute(selected);

                }

            }

            else if (key == Key.V)

            {

                if (e.OriginalSource is not System.Windows.Controls.TextBox && DataContext is MainViewModel vm)

                {

                    e.Handled = true;

                    if (vm.ImportFromClipboardCommand.CanExecute(null)) vm.ImportFromClipboardCommand.Execute(null);

                }

            }

            else if (key == Key.T)

            {

                e.Handled = true;

                ExecuteServerTestShortcut(vm => vm.RunSpeedTestBatchCommand);

            }

        }

        else if (key == Key.Enter)

        {

            if (e.OriginalSource is not System.Windows.Controls.TextBox && DataContext is MainViewModel vm && ServersDataGrid.SelectedItem is ProxyNodeItemViewModel selected)

            {

                e.Handled = true;

                if (!vm.IsAnyTestingRunning && vm.ConnectToNodeCommand.CanExecute(selected)) vm.ConnectToNodeCommand.Execute(selected);

            }

        }

        else if (key == Key.Space)

        {

            if (e.OriginalSource is not System.Windows.Controls.TextBox && DataContext is MainViewModel vm && ServersDataGrid.SelectedItem is ProxyNodeItemViewModel selected)

            {

                e.Handled = true;

                if (vm.ToggleFavoriteCommand.CanExecute(selected)) vm.ToggleFavoriteCommand.Execute(selected);

            }

        }

        else if (key == Key.Delete)

        {

            if (e.OriginalSource is not System.Windows.Controls.TextBox && DataContext is MainViewModel vm && ServersDataGrid.SelectedItems.Count > 0)

            {

                e.Handled = true;

                var list = ServersDataGrid.SelectedItems.OfType<ProxyNodeItemViewModel>().ToList();

                if (vm.DeleteNodeCommand.CanExecute(list)) vm.DeleteNodeCommand.Execute(list);

            }

        }

        else if (key == Key.F5)

        {

            if (DataContext is MainViewModel vm)

            {

                e.Handled = true;

                if (!vm.IsAnyActivityRunning && vm.ReloadNodesCommand.CanExecute(null)) _ = vm.ReloadNodesCommand.ExecuteAsync(null);

            }

        }

        else if (key == Key.Escape)

        {

            if (DataContext is MainViewModel vm)

            {

                if (vm.IsDiagnosticModalOpen)

                {

                    e.Handled = true;

                    vm.IsDiagnosticModalOpen = false;

                    return;

                }

                if (vm.IsAddSubModalOpen)
                {
                    e.Handled = true;
                    if (!vm.IsBusy)
                    {
                        vm.IsAddSubModalOpen = false;
                    }
                    return;
                }

                if (vm.IsNodeDetailOpen)

                {

                    e.Handled = true;

                    vm.IsNodeDetailOpen = false;

                    return;

                }

                if (vm.IsOnboardingOpen)

                {

                    e.Handled = true;

                    vm.IsOnboardingOpen = false;

                    return;

                }

                if (!string.IsNullOrEmpty(vm.SearchQuery))

                {

                    e.Handled = true;

                    vm.ClearSearchCommand.Execute(null);

                    return;

                }

                if (vm.IsAnyTestingRunning)

                {

                    e.Handled = true;

                    vm.CancelTestingCommand.Execute(null);

                }

            }

        }

    }



    private void DiagnosticModalBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)

    {

        if (e.OriginalSource == sender && DataContext is MainViewModel vm)

        {

            vm.IsDiagnosticModalOpen = false;

        }

    }



    private void AddSubModalBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == sender && DataContext is MainViewModel vm && !vm.IsBusy)
        {
            vm.IsAddSubModalOpen = false;
        }
    }



    private void NodeDetailModalBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)

    {

        if (e.OriginalSource == sender && DataContext is MainViewModel vm)

        {

            vm.IsNodeDetailOpen = false;

        }

    }



    private void ExecuteServerTestShortcut(Func<MainViewModel, CommunityToolkit.Mvvm.Input.IRelayCommand> commandSelector)

    {

        if (DataContext is not MainViewModel vm)

        {

            return;

        }



        if (vm.IsAnyTestingRunning)

        {

            vm.StatusMessage = "Проверка уже выполняется. Нажмите Esc, чтобы остановить текущий тест.";

            return;

        }



        vm.CurrentScreen = "Servers";

        Dispatcher.InvokeAsync(() =>

        {

            var selected = ServersDataGrid.SelectedItems.OfType<ProxyNodeItemViewModel>().ToList();

            var parameter = selected.Count > 1 ? selected : null;

            var command = commandSelector(vm);

            if (command.CanExecute(parameter))

            {

                command.Execute(parameter);

            }

            else

            {

                vm.StatusMessage = "Команда проверки сейчас недоступна.";

            }

        }, System.Windows.Threading.DispatcherPriority.Background);

    }



    private void SelectAllServers_Click(object sender, RoutedEventArgs e)

    {

        ServersDataGrid.SelectAll();

        ServersDataGrid.Focus();

    }



    private void DataGridRow_MouseRightButtonDown(object sender, MouseButtonEventArgs e)

    {

        if (sender is System.Windows.Controls.DataGridRow row)

        {

            if (!row.IsSelected)

            {

                ServersDataGrid.SelectedItems.Clear();

                row.IsSelected = true;

            }

            // Preserve the multi-selection for batch actions; single-node actions use the clicked row.

            if (ServersDataGrid.ContextMenu != null) ServersDataGrid.ContextMenu.Tag = row.Item;

        }

    }



    private void ServersDataGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)

    {

        if (ServersDataGrid.ContextMenu == null) return;

        // Keyboard/background invocation must not reuse an old mouse context target.

        var row = e.OriginalSource is DependencyObject source

            ? ItemsControl.ContainerFromElement(ServersDataGrid, source) as DataGridRow

            : null;

        ServersDataGrid.ContextMenu.Tag = row?.Item ?? ServersDataGrid.SelectedItem;

    }



    [DllImport("dwmapi.dll")]

    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);



    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;

    private const int DWMWCP_ROUND = 2;



    protected override void OnSourceInitialized(EventArgs e)

    {

        base.OnSourceInitialized(e);

        ApplyModernWindowStyling();

    }



    private void ApplyModernWindowStyling()

    {

        try

        {

            var handle = new WindowInteropHelper(this).Handle;

            if (handle != IntPtr.Zero)

            {

                int darkMode = 1;

                DwmSetWindowAttribute(handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

                int cornerPreference = DWMWCP_ROUND;

                DwmSetWindowAttribute(handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPreference, sizeof(int));

            }

        }

        catch { }

    }

}

