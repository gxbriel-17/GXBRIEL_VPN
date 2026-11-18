using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GXBRIEL.VPN.App;
using GXBRIEL.VPN.App.Services;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class ServerTableLayoutTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SavedLayoutKeepsSpeedLabelsAndEveryRowActionVisible(bool active) => WpfHost.RunAsync(async () =>
    {
        var model = PresentationFixture.CreateModel();
        model.CurrentScreen = "Servers";
        model.Nodes[0].IsActive = active;
        model.Nodes[0].Speed = "Пропущен";
        model.Nodes[1].Speed = "Тест...";
        model.Nodes[2].Speed = "999.9 МБ/с";
        var preferences = new UserPreferences();
        preferences.ColumnLayouts["Пинг"] = new() { DisplayIndex = 1, Width = 91 };
        preferences.ColumnLayouts["Скорость"] = new() { DisplayIndex = 2, Width = 92 };
        preferences.ColumnLayouts["Сервер"] = new() { DisplayIndex = 3 };
        preferences.ColumnLayouts["Тип"] = new() { DisplayIndex = 4, Width = 92 };
        preferences.ColumnLayouts["Состояние"] = new() { DisplayIndex = 5, Width = 110 };
        var window = new MainWindow(model) { SuppressAutoInitialize = true, ShowActivated = false, ShowInTaskbar = false, Width = 1426, Height = 718 };
        try
        {
            window.Show();
            var grid = (DataGrid)window.FindName("ServersDataGrid");
            UserPreferencesManager.RestoreDataGridLayout(grid, preferences);
            foreach (var width in new[] { 1426, 1024, 706, 1426 })
            {
                window.Width = width;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                var scroll = Descendants<ScrollViewer>(grid).First();
                if (width == 1426) Assert.True(scroll.ScrollableWidth < 1, "The complete table must fit at the reported window size.");
                else Assert.Equal(ScrollBarVisibility.Auto, ScrollViewer.GetHorizontalScrollBarVisibility(grid));
                scroll.ScrollToRightEnd();
                window.UpdateLayout();
                foreach (var index in new[] { 0, 1, 2 })
                {
                    var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(index);
                    var cells = Descendants<DataGridCell>(row).ToArray();
                    var action = cells.Single(c => string.IsNullOrEmpty(c.Column.Header?.ToString()));
                    var buttons = Descendants<Button>(action).Where(b => b.Visibility == Visibility.Visible).ToArray();
                    Assert.Equal(active && index == 0 ? 2 : 3, buttons.Length);
                    foreach (var button in buttons)
                    {
                        AssertInside(button, action);
                        AssertInside(button, scroll);
                        Assert.True(button.ActualWidth >= 32);
                    }
                    var speed = cells.Single(c => c.Column.SortMemberPath == "SpeedVal");
                    var text = Descendants<TextBlock>(speed).Single();
                    AssertInside(text, speed);
                    var measured = new FormattedText(text.Text, CultureInfo.CurrentUICulture, text.FlowDirection,
                        new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, Brushes.White, VisualTreeHelper.GetDpi(text).PixelsPerDip);
                    Assert.True(text.ActualWidth >= measured.WidthIncludingTrailingWhitespace - 1, $"Speed label is clipped: {text.Text}");
                }
                SaveReview(window, $"servers-{width}-{(active ? "active" : "idle")}.png");
                scroll.ScrollToLeftEnd();
            }
        }
        finally { window.DataContext = null; window.Close(); }
    });

    private static void AssertInside(FrameworkElement child, FrameworkElement parent)
    {
        var bounds = child.TransformToAncestor(parent).TransformBounds(new Rect(child.RenderSize));
        Assert.True(bounds.Left >= -1 && bounds.Right <= parent.ActualWidth + 1, $"{child.GetType().Name} is clipped: {bounds} inside {parent.ActualWidth}");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void SaveReview(Window window, string name, [System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        var output = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../../artifacts/server-table-review"));
        Directory.CreateDirectory(output);
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(output, name));
        encoder.Save(file);
    }
}
