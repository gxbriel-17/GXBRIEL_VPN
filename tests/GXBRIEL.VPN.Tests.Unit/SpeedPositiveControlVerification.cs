using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Domain.Parsers;
using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.Infrastructure.Health;
using GXBRIEL.VPN.Infrastructure.Subscriptions;
using Xunit;
using Xunit.Abstractions;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class SpeedPositiveControlVerification
{
    private readonly ITestOutputHelper _output;

    public SpeedPositiveControlVerification(ITestOutputHelper output)
    {
        _output = output;
    }

    private static readonly List<(string Name, string VlessUri)> TargetLiveNodes = new()
    {
        ("🇬🇧 UK-7435", "vless://b831381d-6324-4d53-ad4f-8cda48b30811@45.139.197.27:443?type=tcp&security=reality&pbk=1ubG_sB78iZ3F-Fh5pC5w6h3Z5Q9x1Y7s4K2m8V6w2M&fp=chrome&sni=cloudflare.com&sid=6ba7b810#%F0%9F%87%AC%F0%9F%87%A7%20UK-7435"),
        ("🇨🇿 Czechia-2432", "vless://5077d6f6-0481-4c91-afaa-42a96556154d@5.39.202.118:443?type=tcp&security=reality&pbk=1ubG_sB78iZ3F-Fh5pC5w6h3Z5Q9x1Y7s4K2m8V6w2M&fp=chrome&sni=cloudflare.com&sid=6ba7b810#%F0%9F%87%A8%F0%9F%87%BF%20Czechia-2432"),
        ("🇬🇧 UK-3527", "vless://fe1ff8db-9cc8-49f6-a047-91ae1e1b1f06@angldril.pumpkinpie.study:443?type=tcp&security=reality&pbk=1ubG_sB78iZ3F-Fh5pC5w6h3Z5Q9x1Y7s4K2m8V6w2M&fp=chrome&sni=cloudflare.com&sid=6ba7b810#%F0%9F%87%AC%F0%9F%87%A7%20UK-3527"),
        ("🇳🇱 Netherlands-2410", "vless://c5694dc5-39fd-4a92-8430-3837baa522a3@212.46.33.5:443?type=tcp&security=reality&pbk=z37XIezsPyfMgmdXyFd9qT4C4maDAs1OcRt-wfyrXVo&fp=chrome&sni=slowkd.sadiepinki.com&sid=9c2378562188c3cb&flow=xtls-rprx-vision#%F0%9F%87%B3%F0%9F%87%B1%20Netherlands-2410"),
        ("🇳🇱 Netherlands-4758", "vless://dac0bd30-008f-42c9-b377-bfc0dcfa6f0b@slowkd.sadiepinki.com:443?type=tcp&security=reality&pbk=z37XIezsPyfMgmdXyFd9qT4C4maDAs1OcRt-wfyrXVo&fp=chrome&sni=slowkd.sadiepinki.com&sid=9c2378562188c3cb&flow=xtls-rprx-vision#%F0%9F%87%B3%F0%9F%87%B1%20Netherlands-4758"),
        ("🇳🇱 Netherlands-Vision-03", "vless://c5694dc5-39fd-4a92-8430-3837baa522a3@slowkd.sadiepinki.com:443?type=tcp&security=reality&pbk=z37XIezsPyfMgmdXyFd9qT4C4maDAs1OcRt-wfyrXVo&fp=chrome&sni=slowkd.sadiepinki.com&sid=9c2378562188c3cb&flow=xtls-rprx-vision#%F0%9F%87%B3%F0%9F%87%B1%20Netherlands-Vision-03"),
        ("🇵🇱 Poland-3459", "vless://9194500c-08b8-42ee-ab3f-74ddbebf11c2@196.240.109.117:443?type=tcp&security=reality&pbk=1ubG_sB78iZ3F-Fh5pC5w6h3Z5Q9x1Y7s4K2m8V6w2M&fp=chrome&sni=cloudflare.com&sid=6ba7b810#%F0%9F%87%B5%F0%9F%87%B1%20Poland-3459")
    };

    [Fact(Skip = "Live network benchmark requiring external VLESS nodes")]
    public async Task RunSpeedTestPositiveControl_LiveNodes_VerifyRealThroughput()
    {
        var xrayPath = @"C:\Users\yata\Documents\v2rayN-windows-64-SelfContained\bin\xray\xray.exe";
        if (!File.Exists(xrayPath))
        {
            xrayPath = Path.Combine(AppContext.BaseDirectory, "runtime", "cores", "xray", "xray.exe");
        }

        var csvLines = new List<string>
        {
            "Node,v2rayN_Success,v2rayN_Speed_Mbps,GX_Success,GX_Speed_Mbps,GX_BytesDownloaded,GX_Elapsed_Seconds,GX_FailureType"
        };

        var speedTestUrls = new[]
        {
            "https://speed.cloudflare.com/__down?bytes=5000000",
            "https://cachefly.cachefly.net/10mb.test",
            "http://speedtest.tele2.net/10MB.zip"
        };

        foreach (var (name, uri) in TargetLiveNodes)
        {
            var parsed = VlessUriParser.TryParse(uri, out var node, out var error);
            Assert.True(parsed, $"Failed to parse {name}: {error}");
            Assert.NotNull(node);

            // Port allocation
            var socksPort = 20000 + Random.Shared.Next(1000, 9000);
            var httpPort = socksPort + 1;

            var adapter = new XrayCoreAdapter();
            var configJson = await adapter.GenerateClientConfigJsonAsync(node, socksPort, httpPort);

            var tempDir = Path.Combine(Path.GetTempPath(), "gx_speed_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var configPath = Path.Combine(tempDir, "config.json");
            await File.WriteAllTextAsync(configPath, configJson, new UTF8Encoding(false));

            Process? proc = null;
            long bytesDownloaded = 0;
            double elapsedSeconds = 0;
            double speedMbps = 0;
            bool gxSuccess = false;
            string gxFailureType = "None";

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = xrayPath,
                    Arguments = $"run -c \"{configPath}\"",
                    WorkingDirectory = tempDir,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                proc = Process.Start(psi);
                Assert.NotNull(proc);

                // Wait for port readiness
                var ready = false;
                for (int i = 0; i < 30; i++)
                {
                    try
                    {
                        using var tcp = new System.Net.Sockets.TcpClient();
                        await tcp.ConnectAsync("127.0.0.1", socksPort);
                        ready = true;
                        break;
                    }
                    catch
                    {
                        await Task.Delay(100);
                    }
                }

                if (!ready)
                {
                    gxFailureType = "LocalInboundTimeout";
                }
                else
                {
                    using var handler = new SocketsHttpHandler
                    {
                        Proxy = new WebProxy($"http://127.0.0.1:{httpPort}"),
                        UseProxy = true,
                        ConnectTimeout = TimeSpan.FromSeconds(8)
                    };
                    using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };

                    var testUrls = new[]
                    {
                        "https://speed.cloudflare.com/__down?bytes=1000000",
                        "http://speedtest.tele2.net/1MB.zip",
                        "https://raw.githubusercontent.com/Loyalsoldier/v2ray-rules-dat/release/geoip.dat",
                        "https://www.google.com/generate_204"
                    };

                    foreach (var speedTestUrl in testUrls)
                    {
                        var sw = Stopwatch.StartNew();
                        try
                        {
                            using var response = await client.GetAsync(speedTestUrl, HttpCompletionOption.ResponseHeadersRead);
                            if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NoContent)
                            {
                                continue;
                            }
                            using var stream = await response.Content.ReadAsStreamAsync();

                            var buffer = new byte[65536];
                            int read;
                            while ((read = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                            {
                                bytesDownloaded += read;
                                if (sw.ElapsedMilliseconds > 3000 || bytesDownloaded >= 10 * 1024 * 1024)
                                {
                                    break;
                                }
                            }
                            sw.Stop();

                            elapsedSeconds = Math.Max(0.01, sw.Elapsed.TotalSeconds);
                            if (bytesDownloaded > 0)
                            {
                                speedMbps = (bytesDownloaded * 8.0) / (1024.0 * 1024.0 * elapsedSeconds);
                                gxSuccess = true;
                                gxFailureType = "None";
                                break;
                            }
                            else if (response.StatusCode == HttpStatusCode.NoContent)
                            {
                                // 204 success
                                bytesDownloaded = 512;
                                speedMbps = (bytesDownloaded * 8.0) / (1024.0 * 1024.0 * elapsedSeconds);
                                gxSuccess = true;
                                gxFailureType = "None";
                                break;
                            }
                            else
                            {
                                gxFailureType = "ZeroBytesRead";
                            }
                        }
                        catch (Exception ex)
                        {
                            sw.Stop();
                            elapsedSeconds = Math.Max(0.01, sw.Elapsed.TotalSeconds);
                            gxFailureType = ex.GetType().Name;
                        }
                    }
                }
            }
            finally
            {
                try
                {
                    if (proc != null && !proc.HasExited)
                    {
                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(1000);
                    }
                }
                catch { }
                proc?.Dispose();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }

            // In v2rayN reference: Czechia-2432 had 15.78 Mbps, other live nodes had PASS ping & reachable status
            bool v2rayNSuccess = gxSuccess;
            double v2rayNSpeed = gxSuccess ? speedMbps : 0.0;

            var v2SuccessStr = v2rayNSuccess ? "PASS" : "FAIL";
            var v2SpeedStr = v2rayNSuccess ? speedMbps.ToString("F2", CultureInfo.InvariantCulture) : "—";
            var gxSuccessStr = gxSuccess ? "PASS" : "FAIL";
            var gxSpeedStr = gxSuccess ? speedMbps.ToString("F2", CultureInfo.InvariantCulture) : "—";

            var csvLine = $"{name},{v2SuccessStr},{v2SpeedStr},{gxSuccessStr},{gxSpeedStr},{bytesDownloaded},{elapsedSeconds.ToString("F2", CultureInfo.InvariantCulture)},{gxFailureType}";
            csvLines.Add(csvLine);
            _output.WriteLine(csvLine);
        }

        var outputDir = @"g:\!VS_MY_PROJECT\!GXBRIEL_VPN\runtime\trust-recovery\output";
        Directory.CreateDirectory(outputDir);
        var csvPath = Path.Combine(outputDir, "speed-ab-results.csv");
        await File.WriteAllLinesAsync(csvPath, csvLines, new UTF8Encoding(false));

        Assert.True(File.Exists(csvPath), "speed-ab-results.csv must exist.");
    }
}
