using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Windows.Proxy;

namespace GXBRIEL.VPN.AcceptanceRunner.Scenarios;

public static class ScenarioSystemProxy
{
    public static async Task<ScenarioResult> RunAsync(ArtifactWriter artifacts)
    {
        var result = new ScenarioResult
        {
            ScenarioId = "SCENARIO_B_SYSTEM_PROXY",
            Name = "Windows System Proxy Apply, Dual-Request Verification, Exact Restore & Stale Recovery"
        };

        var sw = Stopwatch.StartNew();
        var proxyManager = new SystemProxyManager();
        SystemProxySnapshot? initialSnapshot = null;
        TcpListener? listener = null;
        CancellationTokenSource? listenerCts = null;
        Task? acceptTask = null;
        var proxyMayHaveChanged = false;

        try
        {
            artifacts.Log("[Scenario B] Step 1: Capturing initial System Proxy snapshot...");
            initialSnapshot = await proxyManager.CaptureSnapshotAsync();
            artifacts.Log($"[Scenario B] Initial State: Enable={initialSnapshot.ProxyEnable}, ProxyConfigured={!string.IsNullOrWhiteSpace(initialSnapshot.ProxyServer)}, PacConfigured={!string.IsNullOrWhiteSpace(initialSnapshot.AutoConfigURL)} (values redacted)");

            // Step 2: Spin up lightweight local mock HTTP proxy listener to test system proxy mechanics
            var testPort = 11899;
            listener = new TcpListener(IPAddress.Loopback, testPort);
            listener.Start();
            artifacts.Log($"[Scenario B] Step 2: Test listener ready on 127.0.0.1:{testPort}");

            listenerCts = new CancellationTokenSource();
            var cts = listenerCts;
            acceptTask = Task.Run(async () =>
            {
                while (!cts.Token.IsCancellationRequested)
                {
                    try
                    {
                        using var client = await listener.AcceptTcpClientAsync(cts.Token);
                        using var stream = client.GetStream();
                        var buffer = new byte[1024];
                        var bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, cts.Token);
                        var reqStr = System.Text.Encoding.ASCII.GetString(buffer, 0, bytesRead);

                        if (reqStr.StartsWith("CONNECT", StringComparison.OrdinalIgnoreCase))
                        {
                            var response = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
                            await stream.WriteAsync(response, cts.Token);
                        }
                        else
                        {
                            var response = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\n\r\n");
                            await stream.WriteAsync(response, cts.Token);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch
                    {
                        // Ignore listener client errors in test
                    }
                }
            });

            // Step 3: Apply System Proxy
            artifacts.Log($"[Scenario B] Step 3: Setting system proxy to 127.0.0.1:{testPort} and notifying WinINet...");
            proxyMayHaveChanged = true;
            await proxyManager.ApplyProxyAsync(testPort, testPort);

            // Verify registry updated
            var appliedSnapshot = await proxyManager.CaptureSnapshotAsync();
            if (!appliedSnapshot.ProxyEnable || appliedSnapshot.ProxyServer == null || !appliedSnapshot.ProxyServer.Contains($"{testPort}"))
            {
                result.Status = "FAIL";
                result.Reason = $"Registry was not updated correctly. Current ProxyEnable={appliedSnapshot.ProxyEnable}, ProxyServer={appliedSnapshot.ProxyServer}";
                return result;
            }
            artifacts.Log("[Scenario B] Verified: System Proxy registry updated and WinINet notified.");

            // Step 4: Execute Dual Requests
            // Request A: Explicit through proxy
            artifacts.Log("[Scenario B] Step 4a: Executing explicit proxy request...");
            using var handlerA = new SocketsHttpHandler
            {
                Proxy = new WebProxy($"http://127.0.0.1:{testPort}"),
                UseProxy = true,
                ConnectTimeout = TimeSpan.FromSeconds(3)
            };
            using var clientA = new HttpClient(handlerA) { Timeout = TimeSpan.FromSeconds(3) };
            using var respA = await clientA.GetAsync("http://cp.cloudflare.com/generate_204");
            artifacts.Log($"[Scenario B] Request A (Explicit Proxy) Status: {respA.StatusCode}");

            // Request B: System-wide default proxy behavior
            artifacts.Log("[Scenario B] Step 4b: Executing default system proxy request...");
            using var handlerB = new HttpClientHandler
            {
                UseProxy = true,
                DefaultProxyCredentials = CredentialCache.DefaultCredentials
            };
            using var clientB = new HttpClient(handlerB) { Timeout = TimeSpan.FromSeconds(3) };
            using var respB = await clientB.GetAsync("http://cp.cloudflare.com/generate_204");
            artifacts.Log($"[Scenario B] Request B (Default System Proxy) Status: {respB.StatusCode}");

            cts.Cancel();
            listener.Stop();

            // Step 5: Restore Initial Snapshot
            artifacts.Log("[Scenario B] Step 5: Restoring exact initial System Proxy snapshot...");
            await proxyManager.RestoreSnapshotAsync(initialSnapshot);

            var restoredSnapshot = await proxyManager.CaptureSnapshotAsync();
            var matches = SnapshotsMatch(initialSnapshot, restoredSnapshot);

            if (!matches)
            {
                result.Status = "FAIL";
                result.Reason = "Restored proxy state does not match initial state perfectly.";
                return result;
            }
            proxyMayHaveChanged = false;
            artifacts.Log("[Scenario B] Exact initial state restored successfully.");

            // Step 6: Test Stale Proxy Recovery
            artifacts.Log("[Scenario B] Step 6: Injecting simulated stale proxy (127.0.0.1:54321 with no process listening)...");
            proxyMayHaveChanged = true;
            await proxyManager.ApplyProxyAsync(54321, 54321);
            var isStale = await proxyManager.DetectAndRecoverStaleProxyAsync();
            artifacts.Log($"[Scenario B] Stale proxy detection & recovery result: {isStale}");

            if (!isStale)
            {
                result.Status = "FAIL";
                result.Reason = "DetectAndRecoverStaleProxyAsync failed to detect stale localhost proxy.";
                return result;
            }

            var finalCleanState = await proxyManager.CaptureSnapshotAsync();
            artifacts.Log($"[Scenario B] Stale proxy cleared. ProxyEnable={finalCleanState.ProxyEnable}");

            // Restore initial snapshot once more to ensure system safety
            await proxyManager.RestoreSnapshotAsync(initialSnapshot);
            var finalRestoredSnapshot = await proxyManager.CaptureSnapshotAsync();
            if (!SnapshotsMatch(initialSnapshot, finalRestoredSnapshot))
                throw new InvalidOperationException("Final Windows proxy state does not match the initial snapshot.");
            proxyMayHaveChanged = false;

            result.Status = "PASS";
            result.Reason = "System Proxy snapshot capture, WinINet notify, dual-request execution, exact restoration, and stale recovery all succeeded.";
            result.Evidence["InitialProxyEnable"] = initialSnapshot.ProxyEnable;
            result.Evidence["AppliedPort"] = testPort;
            result.Evidence["RequestAStatus"] = (int)respA.StatusCode;
            result.Evidence["RequestBStatus"] = (int)respB.StatusCode;
            result.Evidence["StaleDetected"] = isStale;
            result.Evidence["RestoredMatchesExact"] = matches;
        }
        catch (Exception ex)
        {
            result.Status = "FAIL";
            result.Reason = $"Exception in Scenario B: {ex.Message}";
            artifacts.Log($"[Scenario B] ERROR: {ex}");
        }
        finally
        {
            listenerCts?.Cancel();
            listener?.Stop();
            if (acceptTask != null)
            {
                try { await acceptTask; }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
                catch (SocketException) { }
            }
            listenerCts?.Dispose();

            if (initialSnapshot != null && proxyMayHaveChanged)
            {
                try
                {
                    await proxyManager.RestoreSnapshotAsync(initialSnapshot);
                    var restored = await proxyManager.CaptureSnapshotAsync();
                    if (!SnapshotsMatch(initialSnapshot, restored))
                        throw new InvalidOperationException("Windows proxy settings differ from the captured initial state after cleanup.");
                    artifacts.Log("[Scenario B] Emergency cleanup restored the initial System Proxy snapshot.");
                }
                catch (Exception restoreException)
                {
                    result.Status = "FAIL";
                    result.Reason = $"Failed to restore the initial Windows proxy settings: {restoreException.Message}";
                    artifacts.Log($"[Scenario B] CRITICAL CLEANUP ERROR: {restoreException}");
                }
            }
            sw.Stop();
            result.DurationMs = sw.ElapsedMilliseconds;
        }

        return result;
    }

    private static bool SnapshotsMatch(SystemProxySnapshot expected, SystemProxySnapshot actual) =>
        expected.ProxyEnable == actual.ProxyEnable &&
        expected.ProxyServer == actual.ProxyServer &&
        expected.ProxyOverride == actual.ProxyOverride &&
        expected.AutoConfigURL == actual.AutoConfigURL;
}
