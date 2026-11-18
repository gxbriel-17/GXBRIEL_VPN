using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GXBRIEL.VPN.App;
using GXBRIEL.VPN.App.ViewModels;

namespace GXBRIEL.VPN.AcceptanceRunner.Scenarios;

public static class ScenarioUxScreenshots
{
    public static async Task<ScenarioResult> RunAsync(ArtifactWriter artifacts)
    {
        var startedAt = DateTime.UtcNow;
        var result = new ScenarioResult { ScenarioId = "SCENARIO_UX_SCREENSHOTS", Name = "CaptureHiddifyUxScreenshots" };
        var outputDir = Path.Combine(artifacts.OutputDirectory, "screenshots");
        Directory.CreateDirectory(outputDir);

        artifacts.Log("[SCREENSHOTS] Generating real WPF UI screenshots for all 12 views with automated non-black validation...");

        var tcs = new TaskCompletionSource<bool>();

        var thread = new Thread(() =>
        {
            try
            {
                if (System.Windows.Application.Current == null)
                {
                    var app = new System.Windows.Application();
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/GXBRIEL_VPN;component/Styles/Colors.xaml", UriKind.Absolute) });
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/GXBRIEL_VPN;component/Styles/Typography.xaml", UriKind.Absolute) });
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/GXBRIEL_VPN;component/Styles/Controls.xaml", UriKind.Absolute) });
                }

                GXBRIEL.VPN.App.Diagnostics.ScreenshotCapture.CaptureScreenshots(outputDir);
                tcs.SetResult(true);
            }
            catch (Exception ex)
            {
                artifacts.Log($"[SCREENSHOT ERROR] {ex}");
                tcs.SetException(ex);
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        try
        {
            await tcs.Task;
            result.Status = "PASS";
            result.Reason = "All 12 actual UI screenshots rendered, saved, and algorithmically verified for non-black pixel variance.";
            result.Evidence["ScreenshotsDirectory"] = outputDir;
        }
        catch (Exception ex)
        {
            result.Status = "FAIL";
            result.Reason = $"Screenshot capture failed: {ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            result.DurationMs = (long)(DateTime.UtcNow - startedAt).TotalMilliseconds;
        }

        return result;
    }
}
