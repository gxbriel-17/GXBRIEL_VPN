using System.Text.Json;
using System.Text.Json.Serialization;
using GXBRIEL.VPN.Domain.Security;

namespace GXBRIEL.VPN.AcceptanceRunner;

public sealed class ScenarioResult
{
    public string ScenarioId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Status { get; set; } = "NOT VERIFIED"; // PASS, FAIL, NOT VERIFIED, NOT APPLICABLE
    public string Reason { get; set; } = string.Empty;
    public long DurationMs { get; set; }
    public Dictionary<string, object> Evidence { get; set; } = new();
    public List<string> Logs { get; set; } = new();
}

public sealed class AcceptanceRunReport
{
    public string RunId { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public MachineBaseline MachineBaseline { get; set; } = new();
    public List<ScenarioResult> Scenarios { get; set; } = new();
    public string OverallStatus { get; set; } = "NOT VERIFIED";
}

public sealed class ArtifactWriter
{
    private readonly string _outputDirectory;
    private readonly List<string> _consoleLogs = new();
    private readonly List<string> _coreEvents = new();
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public string OutputDirectory => _outputDirectory;

    public ArtifactWriter(string? customOutputFolder = null)
    {
        var timestamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
        _outputDirectory = customOutputFolder ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "..", "runtime", "acceptance", timestamp);
        _outputDirectory = Path.GetFullPath(_outputDirectory);
        Directory.CreateDirectory(_outputDirectory);
    }

    public void Log(string message)
    {
        var line = $"[{DateTime.UtcNow:HH:mm:ss.fff}] {MaskSecrets(message)}";
        _consoleLogs.Add(line);
        Console.WriteLine(line);
    }

    public void LogCoreEvent(string message)
    {
        var line = $"[{DateTime.UtcNow:HH:mm:ss.fff}] {MaskSecrets(message)}";
        _coreEvents.Add(line);
    }

    public async Task WriteInitialBaselineAsync(MachineBaseline baseline)
    {
        var netBeforePath = Path.Combine(_outputDirectory, "network-before.json");
        await File.WriteAllTextAsync(netBeforePath, JsonSerializer.Serialize(baseline.NetworkInterfaces, JsonOpts));

        var proxyBeforePath = Path.Combine(_outputDirectory, "proxy-state-before.json");
        await File.WriteAllTextAsync(proxyBeforePath, JsonSerializer.Serialize(baseline.SystemProxy, JsonOpts));

        var procPath = Path.Combine(_outputDirectory, "processes.json");
        await File.WriteAllTextAsync(procPath, JsonSerializer.Serialize(baseline.RunningGxCores, JsonOpts));
    }

    public async Task WriteAfterBaselineAsync(MachineBaseline after)
    {
        var netAfterPath = Path.Combine(_outputDirectory, "network-after.json");
        await File.WriteAllTextAsync(netAfterPath, JsonSerializer.Serialize(after.NetworkInterfaces, JsonOpts));

        var proxyAfterPath = Path.Combine(_outputDirectory, "proxy-state-after.json");
        await File.WriteAllTextAsync(proxyAfterPath, JsonSerializer.Serialize(after.SystemProxy, JsonOpts));
    }

    public async Task WriteTextFileAsync(string fileName, string content)
    {
        var path = Path.Combine(_outputDirectory, fileName);
        await File.WriteAllTextAsync(path, MaskSecrets(content));
    }

    public async Task WriteFinalReportAsync(AcceptanceRunReport report)
    {
        // Write acceptance.log
        var logPath = Path.Combine(_outputDirectory, "acceptance.log");
        await File.WriteAllLinesAsync(logPath, _consoleLogs);

        // Write core-events.log
        var coreLogPath = Path.Combine(_outputDirectory, "core-events.log");
        await File.WriteAllLinesAsync(coreLogPath, _coreEvents);

        // Write acceptance.json
        var jsonPath = Path.Combine(_outputDirectory, "acceptance.json");
        await File.WriteAllTextAsync(jsonPath, JsonSerializer.Serialize(report, JsonOpts));
    }

    private static string MaskSecrets(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;

        // Mask UUIDs
        text = System.Text.RegularExpressions.Regex.Replace(
            text,
            @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",
            "[REDACTED_UUID]");

        // Mask Reality keys (43-44 base64 chars)
        text = System.Text.RegularExpressions.Regex.Replace(
            text,
            @"([a-zA-Z0-9_-]{43,44})",
            "[REDACTED_KEY]");

        return text;
    }
}
