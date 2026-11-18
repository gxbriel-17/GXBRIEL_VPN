using GXBRIEL.VPN.AcceptanceRunner.Scenarios;
using GXBRIEL.VPN.Infrastructure.Database;
using GXBRIEL.VPN.Windows.Proxy;
using GXBRIEL.VPN.Windows.Startup;

namespace GXBRIEL.VPN.AcceptanceRunner;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var options = RunnerOptions.Parse(args);
        var artifacts = new ArtifactWriter(options.OutputFolder);

        // Package validation needs neither a user database nor proxy/firewall startup recovery.
        if (options.Scenario == "core-downloads") return await ScenarioCoreDownloads.RunAsync(artifacts);
        if (options.Scenario == "routing-configs") return await ScenarioRoutingConfigs.RunAsync(artifacts);

        Console.ForegroundColor = ConsoleColor.Cyan;
        artifacts.Log("================================================================================");
        artifacts.Log("        GXBRIEL_VPN — REAL WINDOWS ACCEPTANCE RUNNER (STAGE 11.5)               ");
        artifacts.Log("================================================================================");
        Console.ResetColor();

        artifacts.Log($"Scenario:       {options.Scenario.ToUpperInvariant()}");
        artifacts.Log($"Output Path:    {artifacts.OutputDirectory}");
        artifacts.Log($"Node Env Var:   {options.NodeEnvVar}");
        if (!string.IsNullOrEmpty(options.SubscriptionUrl))
            artifacts.Log($"Subscription:   {options.SubscriptionUrl}");

        var report = new AcceptanceRunReport();

        // 1. Initialize SQLite Database
        var dbPath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "..", "data", "gxbriel_acceptance.db"));
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        var bootstrap = new DatabaseBootstrap(dbPath);
        await bootstrap.InitializeAsync();

        var subRepo = new SqliteSubscriptionRepository(bootstrap);
        var healthRepo = new SqliteHealthRepository(bootstrap);
        var desiredStateRepo = new SqliteDesiredStateRepository(bootstrap);
        var eventRepo = new SqliteActiveConnectionEventRepository(bootstrap);
        var proxyManager = new SystemProxyManager();
        var startupManager = new WindowsStartupManager();

        // 2. Collect Baseline
        artifacts.Log("\n--- 1. Machine Baseline Collection ---");
        var baselineBefore = await MachineBaselineCollector.CollectAsync(proxyManager, artifacts.Log);
        report.MachineBaseline = baselineBefore;
        await artifacts.WriteInitialBaselineAsync(baselineBefore);

        artifacts.Log($"OS:             {baselineBefore.OsVersion} ({baselineBefore.Architecture})");
        artifacts.Log($"Admin Status:   {(baselineBefore.IsAdmin ? "ELEVATED (Administrator)" : "STANDARD (Non-Admin)")}");
        artifacts.Log($"Interfaces:     {baselineBefore.NetworkInterfaces.Count} active");
        artifacts.Log($"Default Gateway:{baselineBefore.DefaultGateway ?? "None"}");
        artifacts.Log($"DNS Servers:    {string.Join(", ", baselineBefore.DnsServers.Take(3))}");
        artifacts.Log($"Direct Net:     {baselineBefore.DirectConnectivity} ({baselineBefore.DirectLatencyMs} ms)");

        if (baselineBefore.DirectConnectivity != "PASS")
        {
            artifacts.Log("\n[CRITICAL WARNING] Direct Internet connectivity is unavailable. Continuing in offline mode...");
        }

        // 3. Execute Selected Scenarios
        var scenariosToRun = options.Scenario.ToLowerInvariant();
        artifacts.Log($"\n--- 2. Executing Scenario(s): {scenariosToRun} ---");

        if (scenariosToRun is "trust-recovery" or "ab-test")
        {
            var res = await ScenarioTrustRecovery.RunAsync(artifacts);
            report.Scenarios.Add(res);
        }

        if (scenariosToRun is "ux-screenshots" or "screenshots")
        {
            var res = await ScenarioUxScreenshots.RunAsync(artifacts);
            report.Scenarios.Add(res);
        }

        if (scenariosToRun is "auto" or "all")
        {
            var res = await ScenarioAutoConnect.RunAsync(options, subRepo, healthRepo, eventRepo, artifacts);
            report.Scenarios.Add(res);
        }

        if (scenariosToRun is "system-proxy" or "all")
        {
            var res = await ScenarioSystemProxy.RunAsync(artifacts);
            report.Scenarios.Add(res);
        }

        if (scenariosToRun is "failover" or "all")
        {
            var res = await ScenarioFailover.RunAsync(subRepo, healthRepo, eventRepo, artifacts);
            report.Scenarios.Add(res);
        }

        if (scenariosToRun is "tun" or "all")
        {
            var res = await ScenarioTun.RunAsync(artifacts);
            report.Scenarios.Add(res);
        }

        if (scenariosToRun is "evidence" or "all")
        {
            var res = await ScenarioFinalEvidence.RunAsync(options.OutputFolder ?? "runtime/final-evidence", artifacts.Log);
            report.Scenarios.Add(res);
        }

        if (scenariosToRun is "private-route-poc")
        {
            var res = await ScenarioPrivateRoutePoc.RunAsync(artifacts);
            report.Scenarios.Add(res);
        }

        if (scenariosToRun is "startup-prepare")
        {
            var res = await ScenarioStartup.PrepareAsync(desiredStateRepo, startupManager, artifacts);
            report.Scenarios.Add(res);
        }

        if (scenariosToRun is "startup-verify")
        {
            var res = await ScenarioStartup.VerifyAsync(desiredStateRepo, startupManager, proxyManager, artifacts);
            report.Scenarios.Add(res);
        }

        // 4. Collect After Baseline
        artifacts.Log("\n--- 3. Post-Execution Machine State Verification ---");
        var baselineAfter = await MachineBaselineCollector.CollectAsync(proxyManager, artifacts.Log);
        await artifacts.WriteAfterBaselineAsync(baselineAfter);

        // 5. Calculate Overall Status
        var hasFailures = report.Scenarios.Any(s => s.Status == "FAIL");
        var hasNotVerified = report.Scenarios.Any(s => s.Status == "NOT VERIFIED");

        if (hasFailures)
            report.OverallStatus = "FAIL";
        else if (hasNotVerified)
            report.OverallStatus = "PARTIAL / NOT VERIFIED";
        else
            report.OverallStatus = "PASS";

        await artifacts.WriteFinalReportAsync(report);

        // 6. Print Acceptance Summary
        Console.ForegroundColor = ConsoleColor.Cyan;
        artifacts.Log("\n================================================================================");
        artifacts.Log("                     ACCEPTANCE EXECUTION SUMMARY                               ");
        artifacts.Log("================================================================================");
        Console.ResetColor();

        foreach (var sc in report.Scenarios)
        {
            var color = sc.Status switch
            {
                "PASS" => ConsoleColor.Green,
                "NOT VERIFIED" => ConsoleColor.Yellow,
                "NOT APPLICABLE" => ConsoleColor.Gray,
                _ => ConsoleColor.Red
            };

            Console.ForegroundColor = color;
            artifacts.Log($"[{sc.Status,-12}] {sc.ScenarioId,-32} ({sc.DurationMs} ms)");
            Console.ResetColor();
            artifacts.Log($"  Name:   {sc.Name}");
            artifacts.Log($"  Reason: {sc.Reason}");
            foreach (var kvp in sc.Evidence)
            {
                artifacts.Log($"    - {kvp.Key}: {kvp.Value}");
            }
        }

        artifacts.Log("--------------------------------------------------------------------------------");
        artifacts.Log($"OVERALL STATUS: {report.OverallStatus}");
        artifacts.Log($"Artifacts directory: {artifacts.OutputDirectory}");
        artifacts.Log("================================================================================\n");

        return hasFailures ? 1 : 0;
    }
}
