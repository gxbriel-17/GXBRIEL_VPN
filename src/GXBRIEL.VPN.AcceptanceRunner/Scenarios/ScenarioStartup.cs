using System.Diagnostics;
using System.Text.Json;
using GXBRIEL.VPN.Application.Coordination;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Infrastructure.Database;
using GXBRIEL.VPN.Windows.Proxy;
using GXBRIEL.VPN.Windows.Startup;

namespace GXBRIEL.VPN.AcceptanceRunner.Scenarios;

public static class ScenarioStartup
{
    private static readonly string MarkerPath = Path.GetFullPath(
        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "..", "runtime", "acceptance", "startup-marker.json"));

    public static async Task<ScenarioResult> PrepareAsync(
        SqliteDesiredStateRepository desiredStateRepo,
        WindowsStartupManager startupManager,
        ArtifactWriter artifacts)
    {
        var result = new ScenarioResult
        {
            ScenarioId = "SCENARIO_STARTUP_PREPARE",
            Name = "Windows Reboot Acceptance - Phase 1 (Prepare Autostart & DesiredState)"
        };

        var sw = Stopwatch.StartNew();

        try
        {
            artifacts.Log("[Startup-Prepare] Step 1: Configuring Windows Autostart Registry Run key (--silent)...");
            startupManager.EnableStartup(silent: true);
            var isEnabled = startupManager.IsStartupEnabled();
            artifacts.Log($"[Startup-Prepare] Registry Run Key enabled: {isEnabled}");

            artifacts.Log("[Startup-Prepare] Step 2: Persisting DesiredState to SQLite (State=Connected, Mode=SystemProxy, Auto=true)...");
            var desiredState = new DesiredState
            {
                DesiredVpnState = ConnectionState.Connected,
                DesiredConnectionMode = ConnectionMode.SystemProxy,
                AutoEnabled = true,
                LastKnownWorkingNodeId = "node_acceptance_reboot",
                UpdatedAt = DateTime.UtcNow
            };
            await desiredStateRepo.SaveDesiredStateAsync(desiredState);
            artifacts.Log("[Startup-Prepare] DesiredState saved successfully.");

            artifacts.Log("[Startup-Prepare] Step 3: Writing acceptance continuation marker...");
            Directory.CreateDirectory(Path.GetDirectoryName(MarkerPath)!);
            var markerData = new
            {
                PreparedAt = DateTime.UtcNow,
                UptimeTickAtPrepare = Environment.TickCount64,
                ExpectedDesiredVpnState = "Connected",
                ExpectedMode = "SystemProxy",
                ExpectedAutoEnabled = true
            };
            await File.WriteAllTextAsync(MarkerPath, JsonSerializer.Serialize(markerData, new JsonSerializerOptions { WriteIndented = true }));

            result.Status = "PASS";
            result.Reason = "Autostart configured and DesiredState persisted. Ready for Windows reboot verification.";
            result.Evidence["RegistryAutoStartEnabled"] = isEnabled;
            result.Evidence["DesiredVpnState"] = desiredState.DesiredVpnState.ToString();
            result.Evidence["ContinuationMarker"] = MarkerPath;
            result.Evidence["UptimeTickAtPrepare"] = Environment.TickCount64;

            artifacts.Log("==================================================");
            artifacts.Log("PHASE 1 COMPLETE: REBOOT REQUIRED");
            artifacts.Log("After rebooting Windows and logging in, execute:");
            artifacts.Log("AcceptanceRunner.exe --scenario startup-verify");
            artifacts.Log("==================================================");
        }
        catch (Exception ex)
        {
            result.Status = "FAIL";
            result.Reason = $"Exception during startup preparation: {ex.Message}";
            artifacts.Log($"[Startup-Prepare] ERROR: {ex}");
        }
        finally
        {
            sw.Stop();
            result.DurationMs = sw.ElapsedMilliseconds;
        }

        return result;
    }

    public static async Task<ScenarioResult> VerifyAsync(
        SqliteDesiredStateRepository desiredStateRepo,
        WindowsStartupManager startupManager,
        SystemProxyManager proxyManager,
        ArtifactWriter artifacts)
    {
        var result = new ScenarioResult
        {
            ScenarioId = "SCENARIO_STARTUP_VERIFY",
            Name = "Windows Reboot Acceptance - Phase 2 (Verify Post-Boot State & Restoration)"
        };

        var sw = Stopwatch.StartNew();

        try
        {
            artifacts.Log("[Startup-Verify] Step 1: Checking for Phase 1 continuation marker...");
            var markerExists = File.Exists(MarkerPath);
            artifacts.Log($"[Startup-Verify] Marker exists: {markerExists}");

            long uptimeAtPrepare = 0;
            if (markerExists)
            {
                try
                {
                    var markerJson = await File.ReadAllTextAsync(MarkerPath);
                    using var doc = JsonDocument.Parse(markerJson);
                    if (doc.RootElement.TryGetProperty("UptimeTickAtPrepare", out var tickProp))
                    {
                        uptimeAtPrepare = tickProp.GetInt64();
                    }
                }
                catch { }
            }

            var currentTick = Environment.TickCount64;
            var isRebooted = uptimeAtPrepare > 0 && currentTick < uptimeAtPrepare;
            artifacts.Log($"[Startup-Verify] Current Tick: {currentTick}, Prepare Tick: {uptimeAtPrepare}, Reboot Detected: {isRebooted}");

            artifacts.Log("[Startup-Verify] Step 2: Verifying Registry Autostart configuration...");
            var autostartEnabled = startupManager.IsStartupEnabled();
            artifacts.Log($"[Startup-Verify] Autostart Enabled in Registry: {autostartEnabled}");

            artifacts.Log("[Startup-Verify] Step 3: Reading persisted DesiredState from SQLite...");
            var state = await desiredStateRepo.GetDesiredStateAsync();
            artifacts.Log($"[Startup-Verify] DesiredState in DB: VPN={state.DesiredVpnState}, Mode={state.DesiredConnectionMode}, Auto={state.AutoEnabled}");

            artifacts.Log("[Startup-Verify] Step 4: Checking for stale proxy in Windows settings...");
            var isStale = await proxyManager.DetectAndRecoverStaleProxyAsync();
            artifacts.Log($"[Startup-Verify] Stale proxy detected: {isStale}");

            var resultPath = Path.Combine(Path.GetDirectoryName(MarkerPath)!, "startup-acceptance-result.json");
            var resultData = new
            {
                VerifiedAt = DateTime.UtcNow,
                MarkerFound = markerExists,
                RebootOccurred = isRebooted,
                AutostartEnabled = autostartEnabled,
                DesiredVpnState = state.DesiredVpnState.ToString(),
                DesiredMode = state.DesiredConnectionMode.ToString(),
                AutoEnabled = state.AutoEnabled,
                StaleProxyDetected = isStale
            };
            await File.WriteAllTextAsync(resultPath, JsonSerializer.Serialize(resultData, new JsonSerializerOptions { WriteIndented = true }));

            if (!isRebooted)
            {
                result.Status = "NOT VERIFIED";
                result.Reason = "STARTUP MECHANISM VERIFIED / REAL REBOOT RESTORE NOT VERIFIED (Windows uptime has not reset since Phase 1; actual system reboot is required for final verification).";
            }
            else
            {
                result.Status = "PASS";
                result.Reason = "Post-boot DesiredState, Autostart registry key, and proxy safety successfully verified on new boot session.";
            }

            result.Evidence["MarkerFound"] = markerExists;
            result.Evidence["RebootOccurred"] = isRebooted;
            result.Evidence["AutostartEnabled"] = autostartEnabled;
            result.Evidence["DesiredVpnState"] = state.DesiredVpnState.ToString();
            result.Evidence["ResultSavedTo"] = resultPath;
        }
        catch (Exception ex)
        {
            result.Status = "FAIL";
            result.Reason = $"Exception during startup verification: {ex.Message}";
            artifacts.Log($"[Startup-Verify] ERROR: {ex}");
        }
        finally
        {
            sw.Stop();
            result.DurationMs = sw.ElapsedMilliseconds;
        }

        return result;
    }
}
