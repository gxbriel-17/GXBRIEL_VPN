using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.IO;
using System.Windows.Media.Imaging;
using GXBRIEL.VPN.App;
using Xunit;

namespace GXBRIEL.VPN.Tests.Wpf;

public sealed class ClipboardDialogRegressionTests
{
    private static string SourceLocation([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    [Theory]
    [InlineData(706, 566)]
    [InlineData(1440, 900)]
    public void SubscriptionFormRemainsVisibleWhenOpenedAfterInitialLayout(int width, int height) => WpfHost.Run(() =>
    {
        var model = PresentationFixture.CreateModel();
        PresentationFixture.Set(model, "_currentScreen", "Subscriptions");
        var window = new MainWindow(model) { SuppressAutoInitialize = true, ShowActivated = false, Width = width, Height = height };
        try
        {
            window.Show();
            Pump();
            for (int i = 0; i < 2; i++)
            {
                if (i == 0)
                {
                    PresentationFixture.Set(model, "_editingSubscriptionId", "previous-edit");
                    PresentationFixture.Set(model, "_newSubFetchMode", "Proxy");
                    PresentationFixture.Set(model, "_newSubUpdateIntervalMinutes", 1440);
                    model.ImportTextAsync(" https://example.invalid/subscription#label ").GetAwaiter().GetResult();
                    Assert.Null(model.EditingSubscriptionId);
                    Assert.Equal("Добавить", model.SubModalSubmitText);
                    Assert.Equal("Auto", model.NewSubFetchMode);
                    Assert.Equal(0, model.NewSubUpdateIntervalMinutes);
                    Assert.Equal("https://example.invalid/subscription#label", model.NewSubUrl);
                }
                else model.OpenAddSubModalCommand.Execute(null);
                Pump();
                var input = (TextBox)window.FindName("SubscriptionNameBox");
                DependencyObject? current = input;
                var chain = new List<FrameworkElement>();
                while (current != null)
                {
                    if (current is FrameworkElement element && element.IsVisible) chain.Add(element);
                    current = VisualTreeHelper.GetParent(current);
                }
                Assert.True(chain.All(e => e.ActualHeight > 0), string.Join(" / ", chain.Select(e => $"{e.GetType().Name}: {e.ActualHeight}, max={e.MaxHeight}, opacity={e.Opacity}")));
                Assert.True(input.ActualHeight >= 30);
                var bounds = input.TransformToAncestor(window).TransformBounds(new Rect(input.RenderSize));
                Assert.True(bounds.Top >= 0 && bounds.Bottom <= window.ActualHeight);
                if (i == 0) SaveScreenshot(window, width, height);
                model.CloseAddSubModalCommand.Execute(null);
                Pump();
            }
        }
        finally { window.DataContext = null; window.Close(); }
    });

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(350), DispatcherPriority.Background,
            (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static void SaveScreenshot(Window window, int width, int height)
    {
        var root = new DirectoryInfo(Path.GetDirectoryName(SourceLocation())!);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "GXBRIEL_VPN.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var output = Path.Combine(root!.FullName, "artifacts", "clipboard-fix-20261018");
        Directory.CreateDirectory(output);
        var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(Path.Combine(output, $"clipboard-dialog-{width}x{height}.png"));
        encoder.Save(stream);
    }
}
