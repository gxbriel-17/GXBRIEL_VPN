using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Reflection;
using System.IO;
using CommunityToolkit.Mvvm.Input;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.App;
using GXBRIEL.VPN.App.ViewModels;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class SettingsFeedbackTests
{
    [Fact]
    public Task CatalogReadFailureKeepsExistingRowsAndShowsError() => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        var core = new CorePackageItemViewModel(new() { CoreId = "xray", DisplayName = "Xray-core" });
        model.Cores.Add(core);
        var manager = DispatchProxy.Create<ICorePackageManager, ProbeStub>();
        ((ProbeStub)(object)manager).Handler = (_, _) =>
            Task.FromException<IReadOnlyList<CorePackageMetadata>>(new IOException("unavailable"));
        PresentationFixture.Set(model, "_packageManager", manager);
        await model.ReloadCoresAsync();
        Assert.Same(core, Assert.Single(model.Cores));
        Assert.Equal(NotificationSeverity.Error, model.ToastSeverity);
        await model.UpdateInstalledCoresAsync();
        Assert.False(model.IsBusy);
        Assert.Contains("Не удалось прочитать", model.StatusMessage);
        model.DismissToast();
    });

    [Fact]
    public Task CheckingCoresBlocksOtherMaintenanceAndReleasesOnFailure() => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        model.Cores.Add(new(new() { CoreId = "xray", DisplayName = "Xray-core" }));
        var pending = new TaskCompletionSource<CoreReleaseInfo?>();
        var manager = DispatchProxy.Create<ICorePackageManager, ProbeStub>();
        ((ProbeStub)(object)manager).Handler = (method, _) => method.Name == "CheckForUpdateAsync"
            ? pending.Task : throw new InvalidOperationException(method.Name);
        PresentationFixture.Set(model, "_packageManager", manager);
        var run = model.CheckCoreUpdatesCommand.ExecuteAsync(null);
        Assert.True(model.IsCoreMaintenanceRunning);
        Assert.False(model.InstallMinimalCoresCommand.CanExecute(null));
        Assert.False(model.BackupDatabaseCommand.CanExecute(null));
        pending.SetException(new InvalidOperationException("offline"));
        await run;
        Assert.False(model.IsCoreMaintenanceRunning);
        Assert.True(model.InstallMinimalCoresCommand.CanExecute(null));
        Assert.Equal(NotificationSeverity.Error, model.ToastSeverity);
        model.DismissToast();
    });

    [Fact]
    public void MaintenanceButtonsTrackOtherActivities() => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        var commands = new IRelayCommand[] { model.BackupDatabaseCommand, model.ExecuteHousekeepingCommand,
            model.RunHousekeepingPreviewCommand, model.UpdateGeoFilesCommand, model.ExportDiagnosticsCommand,
            model.CheckCoreUpdatesCommand, model.InstallMinimalCoresCommand, model.UpdateInstalledCoresCommand };
        Assert.All(commands, command => Assert.True(command.CanExecute(null)));
        model.IsTesting = true;
        Assert.All(commands, command => Assert.False(command.CanExecute(null)));
        model.TestProgressText = "Проверено 7 из 20 серверов";
        Assert.Equal(model.TestProgressText, model.ActivityStatusText);
        model.IsTesting = false;
        model.IsCoreMaintenanceRunning = true;
        model.CoreMaintenanceStatusText = "Xray: загрузка 42%";
        Assert.Equal(model.CoreMaintenanceStatusText, model.ActivityStatusText);
        Assert.All(commands, command => Assert.False(command.CanExecute(null)));
        model.IsCoreMaintenanceRunning = false;
        Assert.All(commands, command => Assert.True(command.CanExecute(null)));
    });

    [Fact]
    public void MaintenanceOutcomesAppearInHistoryWithoutRawDetails() => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        model.StatusMessage = "Резервная копия создана: private-path.db";
        Assert.Equal(NotificationSeverity.Success, model.ToastSeverity);
        Assert.DoesNotContain("private-path", model.ToastMessage);
        model.StatusMessage = "Диагностика собрана: private-report.zip";
        Assert.Contains("папке данных", model.ToastMessage);
        Assert.Equal(2, model.Notifications.Count);
        model.DismissToast();
    });

    [Fact]
    public void FailedPreferenceSaveIsVisibleAndDoesNotReportSuccess() => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        // Invalid JSON numbers fail serialization before the existing file is replaced.
        model.CurrentPreferences.ColumnLayouts["invalid"] = new() { Width = double.NaN };
        PresentationFixture.Set(model, "_isLoadingPreferences", false);
        Assert.False(model.SaveCurrentPreferences());
        Assert.Contains("Не удалось сохранить", model.SettingsSaveStatusText);
        Assert.Equal(NotificationSeverity.Error, model.ToastSeverity);
        model.DismissToast();
    });

    [Fact]
    public void StatusAndHistoryAreAvailableOnHome() => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        model.CurrentScreen = "Home";
        var window = new MainWindow(model) { SuppressAutoInitialize = true, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            window.UpdateLayout();
            var bar = (FrameworkElement)window.FindName("OperationStatusBar");
            Assert.True(bar.IsVisible);
            var history = Descendants<Button>(bar).Single(b => ReferenceEquals(b.Command, model.OpenNotificationCenterCommand));
            history.Command.Execute(null);
            Assert.True(model.IsNotificationCenterOpen);
        }
        finally { window.DataContext = null; window.Close(); }
    });

    [Fact]
    public void ProtectionShortcutOpensConnectionSettings() => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        model.SelectedSettingsSection = "About";
        model.OpenConnectionSettingsCommand.Execute(null);
        Assert.Equal("Settings", model.CurrentScreen);
        Assert.Equal("Connection", model.SelectedSettingsSection);
    });

    [Theory]
    [InlineData("General")]
    [InlineData("Connection")]
    [InlineData("Automation")]
    [InlineData("Routing")]
    [InlineData("Cores")]
    [InlineData("Updates")]
    [InlineData("Diagnostics")]
    [InlineData("About")]
    public void EveryVisibleSettingsButtonHasACommandAndHelp(string section) => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        model.CurrentScreen = "Settings";
        model.SelectedSettingsSection = section;
        model.Cores.Add(new(new() { CoreId = "xray", DisplayName = "Xray-core" }));
        model.Cores.Add(new(new() { CoreId = "mihomo", DisplayName = "Mihomo" }));
        var window = new MainWindow(model) { SuppressAutoInitialize = true, ShowActivated = false,
            ShowInTaskbar = false, Width = 1426, Height = 900 };
        try
        {
            window.Show();
            window.UpdateLayout();
            var panel = (FrameworkElement)window.FindName("SettingsScrollViewer");
            foreach (var button in Descendants<ButtonBase>(panel).Where(b => b.IsVisible && BindingOperations.IsDataBound(b, ButtonBase.CommandProperty)))
            {
                Assert.NotNull(button.Command);
                Assert.False(string.IsNullOrWhiteSpace(button.ToolTip?.ToString()), $"Missing help: {section}, {button.Command}");
            }
        }
        finally { window.DataContext = null; window.Close(); }
    });

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
