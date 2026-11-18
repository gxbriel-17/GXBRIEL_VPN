using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using GXBRIEL.VPN.App;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class UiRegressionTests
{
    [Fact]
    public void WheelOverNonScrollingChildScrollsSettingsParent() => WpfHost.Run(() =>
    {
        var window = new MainWindow(null) { SuppressAutoInitialize = true, ShowActivated = false };
        var child = new ScrollViewer { Height = 100, Content = new TextBlock { Text = "table" } };
        var panel = new StackPanel();
        panel.Children.Add(child);
        panel.Children.Add(new Border { Height = 2000 });
        var parent = new ScrollViewer { Content = panel };
        window.Content = parent;
        try
        {
            window.Show();
            window.UpdateLayout();
            var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
            { RoutedEvent = Mouse.PreviewMouseWheelEvent };
            child.RaiseEvent(args);
            window.UpdateLayout();
            Assert.True(args.Handled);
            Assert.True(parent.VerticalOffset > 0);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void DoubleClickOnRowButtonDoesNotAlsoConnect() => WpfHost.Run(() =>
    {
        var vm = PresentationFixture.CreateModel();
        var calls = 0;
        PresentationFixture.Set(vm, "connectToNodeCommand", new AsyncRelayCommand<GXBRIEL.VPN.App.ViewModels.ProxyNodeItemViewModel?>(_ => { calls++; return Task.CompletedTask; }));
        var window = new MainWindow(vm) { SuppressAutoInitialize = true, ShowActivated = false };
        try
        {
            var row = new DataGridRow { Item = vm.Nodes[0] };
            var button = new Button { Content = "★" };
            button.AddHandler(Control.MouseDoubleClickEvent, new MouseButtonEventHandler((_, args) =>
                Invoke(window, "DataGridRow_MouseDoubleClick", row, args)));
            button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent });
            Assert.Equal(0, calls);
        }
        finally { window.DataContext = null; window.Close(); }
    });

    [Fact]
    public void NumericFieldShowsItsFullTextAndMarksInvalidInput() => WpfHost.Run(() =>
    {
        var vm = PresentationFixture.CreateModel();
        PresentationFixture.Set(vm, "_isAddSubModalOpen", true);
        var window = new MainWindow(vm) { SuppressAutoInitialize = true, ShowActivated = false };
        try
        {
            window.Show();
            window.UpdateLayout();
            var input = (TextBox)window.FindName("SubscriptionIntervalBox");
            var textBounds = input.GetRectFromCharacterIndex(0);
            Assert.True(textBounds.Height > 10);
            Assert.True(textBounds.Bottom <= input.ActualHeight);
            input.Text = "not a number";
            input.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            Assert.True(Validation.GetHasError(input));
            Assert.Equal(0, vm.NewSubUpdateIntervalMinutes);
        }
        finally { window.DataContext = null; window.Close(); }
    });

    [Theory]
    [InlineData("Settings", false)]
    [InlineData("Subscriptions", false)]
    [InlineData("Servers", true)]
    public void DeleteShortcutDoesNotActBehindAnotherPageOrDialog(string screen, bool dialog) => WpfHost.Run(() =>
    {
        var vm = PresentationFixture.CreateModel();
        PresentationFixture.Set(vm, "_currentScreen", screen);
        PresentationFixture.Set(vm, "_isAddSubModalOpen", dialog);
        var calls = 0;
        PresentationFixture.Set(vm, "deleteNodeCommand", new AsyncRelayCommand<object?>(_ => { calls++; return Task.CompletedTask; }));
        var window = new MainWindow(vm) { SuppressAutoInitialize = true, ShowActivated = false };
        try
        {
            window.Show();
            var grid = (DataGrid)window.FindName("ServersDataGrid");
            grid.SelectedItem = vm.Nodes[0];
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.Delete)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            grid.RaiseEvent(key);
            Assert.Equal(0, calls);
            Assert.False(key.Handled);
        }
        finally { window.DataContext = null; window.Close(); }
    });

    [Fact]
    public void RightClickPreservesBatchSelectionAndTargetsClickedNode() => WpfHost.Run(() =>
    {
        var vm = PresentationFixture.CreateModel();
        var window = new MainWindow(vm) { SuppressAutoInitialize = true, ShowActivated = false };
        try
        {
            window.Show();
            window.UpdateLayout();
            var grid = (DataGrid)window.FindName("ServersDataGrid");
            grid.SelectedItems.Add(vm.Nodes[0]);
            grid.SelectedItems.Add(vm.Nodes[1]);
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(vm.Nodes[1]);
            Invoke(window, "DataGridRow_MouseRightButtonDown", row, new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right));
            Assert.Equal(2, grid.SelectedItems.Count);
            Assert.Same(vm.Nodes[1], grid.ContextMenu.Tag);
        }
        finally { window.DataContext = null; window.Close(); }
    });

    [Fact]
    public void RightDoubleClickCannotConnect() => WpfHost.Run(() =>
    {
        var vm = PresentationFixture.CreateModel();
        var calls = 0;
        PresentationFixture.Set(vm, "connectToNodeCommand", new AsyncRelayCommand<GXBRIEL.VPN.App.ViewModels.ProxyNodeItemViewModel?>(_ => { calls++; return Task.CompletedTask; }));
        var window = new MainWindow(vm) { SuppressAutoInitialize = true, ShowActivated = false };
        try
        {
            var row = new DataGridRow { Item = vm.Nodes[0] };
            Invoke(window, "DataGridRow_MouseDoubleClick", row, new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right));
            Assert.Equal(0, calls);
        }
        finally { window.DataContext = null; window.Close(); }
    });

    [Theory]
    [InlineData(Orientation.Vertical)]
    [InlineData(Orientation.Horizontal)]
    public void ScrollBarSupportsOrientationAndPageClicks(Orientation orientation) => WpfHost.Run(() =>
    {
        var bar = new ScrollBar { Orientation = orientation, Minimum = 0, Maximum = 100, Value = 40, ViewportSize = 10 };
        var host = new Window { Content = bar, Width = 300, Height = 300, ShowActivated = false };
        try
        {
            host.Show();
            bar.ApplyTemplate();
            var track = (Track)bar.Template.FindName("PART_Track", bar);
            Assert.Equal(orientation, track.Orientation);
            Assert.Equal(orientation == Orientation.Vertical, track.IsDirectionReversed);
            Assert.Equal(orientation == Orientation.Vertical ? ScrollBar.PageUpCommand : ScrollBar.PageLeftCommand, track.DecreaseRepeatButton.Command);
            Assert.Equal(orientation == Orientation.Vertical ? ScrollBar.PageDownCommand : ScrollBar.PageRightCommand, track.IncreaseRepeatButton.Command);
            var command = (RoutedCommand)track.IncreaseRepeatButton.Command;
            Assert.True(command.CanExecute(null, track.IncreaseRepeatButton));
            command.Execute(null, track.IncreaseRepeatButton);
            Assert.True(bar.Value > 40);
        }
        finally { host.Close(); }
    });

    [Fact]
    public void CoreActionsResolveCommandsAndStatusUsesCenteredCellTemplate() => WpfHost.Run(() =>
    {
        var vm = PresentationFixture.CreateModel();
        PresentationFixture.Set(vm, "_currentScreen", "Settings");
        PresentationFixture.Set(vm, "_selectedSettingsSection", "Cores");
        var core = new GXBRIEL.VPN.App.ViewModels.CorePackageItemViewModel(new()
            { CoreId = "xray", DisplayName = "Xray-core" });
        vm.Cores.Add(core);
        var calls = 0;
        var command = new AsyncRelayCommand<GXBRIEL.VPN.App.ViewModels.CorePackageItemViewModel?>(item =>
        {
            Assert.Same(core, item);
            calls++;
            return Task.CompletedTask;
        });
        PresentationFixture.Set(vm, "installOrUpdateCoreCommand", command);
        var window = new MainWindow(vm)
            { SuppressAutoInitialize = true, ShowActivated = false, Width = 1426, Height = 718 };
        try
        {
            window.Show();
            window.UpdateLayout();
            var grid = Descendants<DataGrid>(window).Single(g => ReferenceEquals(g.ItemsSource, vm.Cores));
            var install = Descendants<Button>(grid).Single(b => ReferenceEquals(b.Command, command));
            Assert.True(install.IsEnabled);
            Assert.True(install.IsVisible);
            Assert.True(install.ActualWidth >= 32);
            install.Command.Execute(install.CommandParameter);
            Assert.Equal(1, calls);
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            var cells = Descendants<DataGridCell>(row).ToArray();
            Assert.Same(cells[0].Template, cells[3].Template);
        }
        finally { window.DataContext = null; window.Close(); }
    });

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Invoke(object target, string name, params object[] arguments) =>
        target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, arguments);
}
