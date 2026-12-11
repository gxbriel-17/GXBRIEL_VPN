using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Application.Health;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Windows.JobObjects;
using Microsoft.Extensions.Logging;

using System.Runtime.Versioning;

namespace GXBRIEL.VPN.Infrastructure.Health;

[SupportedOSPlatform("windows")]
public sealed class NodeProbeExecutor : INodeProbeExecutor
{
    private static (IPAddress? Ip, string? InterfaceName) GetPrimaryPhysicalInterfaceInfo()
    {
        try
        {
            var activeInterfaces = NetworkInterface.GetAllNetworkInterfaces()
                .Where(i => i.OperationalStatus == OperationalStatus.Up &&
                            i.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                            i.NetworkInterfaceType != NetworkInterfaceType.Tunnel &&
                            !i.Name.Contains("wintun", StringComparison.OrdinalIgnoreCase) &&
                            !i.Name.Contains("vEthernet", StringComparison.OrdinalIgnoreCase) &&
                            !i.Description.Contains("wintun", StringComparison.OrdinalIgnoreCase) &&
                            !i.Description.Contains("wireguard", StringComparison.OrdinalIgnoreCase) &&
                            !i.Description.Contains("tap", StringComparison.OrdinalIgnoreCase) &&
                            !i.Description.Contains("virtual", StringComparison.OrdinalIgnoreCase) &&
                            !i.Description.Contains("hyper-v", StringComparison.OrdinalIgnoreCase) &&
                            !i.Description.Contains("tailscale", StringComparison.OrdinalIgnoreCase) &&
                            !i.Description.Contains("zerotier", StringComparison.OrdinalIgnoreCase) &&
                            !i.Description.Contains("wsl", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(i => i.Speed);

            foreach (var nic in activeInterfaces)
            {
                var props = nic.GetIPProperties();
                if (props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
                {
                    var ip = props.UnicastAddresses
                        .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork &&
                                             !IPAddress.IsLoopback(u.Address))?.Address;
                    if (ip != null) return (ip, nic.Name);
                }
            }
        }
        catch { }
        return (null, null);
    }

    private static IPAddress? GetPrimaryPhysicalInterfaceIp() => GetPrimaryPhysicalInterfaceInfo().Ip;

    private static bool CanBindIpv4ForHost(string host, IPAddress? physicalIp)
    {
        if (physicalIp == null) return false;
        if (IPAddress.TryParse(host, out var parsed) && parsed.AddressFamily != AddressFamily.InterNetwork)
            return false;
        return true;
    }

    private static string InjectDirectInterfaceBinding(string configJson, ICoreAdapter adapter)
    {
        try
        {
            var jsonNode = JsonNode.Parse(configJson);
            if (jsonNode == null) return configJson;

            // Probe cores run beside the active VPN core. They do not need Clash API,
            // and its fixed 9090 listener collides with the active sing-box instance.
            if (jsonNode["experimental"] is JsonObject experimental)
            {
                experimental.Remove("clash_api");
                if (experimental.Count == 0)
                {
                    jsonNode.AsObject().Remove("experimental");
                }
            }

            var (physicalIp, nicName) = GetPrimaryPhysicalInterfaceInfo();
            var outbounds = jsonNode["outbounds"]?.AsArray();
            var isXray = adapter.CoreId.Contains("xray", StringComparison.OrdinalIgnoreCase) ||
                         adapter.CoreId.Contains("v2ray", StringComparison.OrdinalIgnoreCase);
            var isSingBox = adapter.CoreId.Contains("sing-box", StringComparison.OrdinalIgnoreCase);

            if (physicalIp != null && outbounds != null)
            {
                foreach (var outbound in outbounds)
                {
                    if (outbound is not JsonObject obj) continue;
                    var tag = obj["tag"]?.GetValue<string>();
                    var isTargetOutbound = tag is "proxy" or "default" or "direct" || tag?.StartsWith("proxy") == true;
                    if (!isTargetOutbound) continue;

                    if (isXray)
                    {
                        obj["sendThrough"] = physicalIp.ToString();
                    }
                    else if (isSingBox)
                    {
                        obj["inet4_bind_address"] = physicalIp.ToString();
                        if (!string.IsNullOrWhiteSpace(nicName))
                        {
                            obj["bind_interface"] = nicName;
                        }
                    }
                }
            }

            if (isSingBox)
            {
                if (!string.IsNullOrWhiteSpace(nicName) && jsonNode["route"] is JsonObject routeObj)
                {
                    routeObj["default_interface"] = nicName;
                }

                // Avoid Windows local DNS hijack when TUN is active
                jsonNode["dns"] = new JsonObject
                {
                    ["servers"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["tag"] = "dns-direct",
                            ["type"] = "udp",
                            ["server"] = "77.88.8.8"
                        }
                    }
                };
                if (jsonNode["route"] is JsonObject route2)
                {
                    route2["default_domain_resolver"] = "dns-direct";
                }
            }
            else if (isXray && jsonNode["dns"] == null)
            {
                jsonNode["dns"] = new JsonObject
                {
                    ["servers"] = new JsonArray { "77.88.8.8", "1.1.1.1" }
                };
            }

            return jsonNode.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        }
        catch
        {
            // Preserve the adapter-generated config if optional probe customization fails.
            return configJson;
        }
    }

    private readonly ICoreRegistry _coreRegistry;
    private readonly IProtocolCoreCompatibilityService _compatibilityService;
    private readonly ICorePackageManager _packageManager;
    private readonly IPortAllocator _portAllocator;
    private readonly IHealthTargetProvider _targetProvider;
    private readonly ILogger<NodeProbeExecutor>? _logger;

    public NodeProbeExecutor(
        ICoreRegistry coreRegistry,
        IProtocolCoreCompatibilityService compatibilityService,
        ICorePackageManager packageManager,
        IPortAllocator portAllocator,
        IHealthTargetProvider targetProvider,
        ILogger<NodeProbeExecutor>? logger = null)
    {
        _coreRegistry = coreRegistry;
        _compatibilityService = compatibilityService;
        _packageManager = packageManager;
        _portAllocator = portAllocator;
        _targetProvider = targetProvider;
        _logger = logger;
    }

    public async Task<NodeProbeResult> ProbeNodeAsync(
        ProxyNode node,
        HealthTestOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(node.Address) || node.Port <= 0 || node.Port > 65535)
        {
            return new NodeProbeResult
            {
                NodeId = node.Id,
                Timestamp = DateTime.UtcNow,
                LevelReached = ProbeLevel.StaticValidation,
                IsSuccess = false,
                FailureType = ProbeFailureType.UnsupportedProtocol,
                ResultStatus = NodeHealthStatus.Unsupported,
                ErrorMessage = "Node has invalid host address or port."
            };
        }

        var compatibleDefs = _compatibilityService.GetCompatibleDefinitions(node);
        if (compatibleDefs.Count == 0)
        {
            return new NodeProbeResult
            {
                NodeId = node.Id,
                Timestamp = DateTime.UtcNow,
                LevelReached = ProbeLevel.StaticValidation,
                IsSuccess = false,
                FailureType = ProbeFailureType.UnsupportedProtocol,
                ResultStatus = NodeHealthStatus.Unsupported,
                ErrorMessage = $"Protocol {node.Protocol} with {node.Transport}/{node.Security} is not supported by any registered core."
            };
        }

        // A definition in the catalog is not sufficient: only adapters that can
        // generate this protocol and have an installed executable are runnable.
        var runnableCores = GetRunnableCoreCandidates(node, compatibleDefs);

        if (runnableCores.Count == 0)
        {
            return new NodeProbeResult
            {
                NodeId = node.Id,
                Timestamp = DateTime.UtcNow,
                LevelReached = ProbeLevel.StaticValidation,
                IsSuccess = false,
                FailureType = ProbeFailureType.NoCompatibleCore,
                ResultStatus = NodeHealthStatus.Unsupported,
                ErrorMessage = $"No installed core adapter can run {node.Protocol} ({node.Transport}/{node.Security})."
            };
        }

        NodeProbeResult? lastResult = null;
        foreach (var candidate in runnableCores)
        {
            ct.ThrowIfCancellationRequested();
            var attempt = await ProbeNodeWithCoreAsync(node, options, candidate.Definition.Id, ct);
            if (attempt.IsSuccess)
                return attempt;

            lastResult = attempt;
            _logger?.LogWarning("Core {CoreId} failed probe for node {NodeId} ({FailureType}); trying the next compatible installed core.",
                candidate.Definition.Id, node.Id, attempt.FailureType);
        }

        return lastResult!;
    }

    private async Task<NodeProbeResult> ProbeNodeWithCoreAsync(
        ProxyNode node,
        HealthTestOptions options,
        string selectedCoreId,
        CancellationToken ct)
    {
        var result = new NodeProbeResult
        {
            NodeId = node.Id,
            Timestamp = DateTime.UtcNow,
            ResultStatus = NodeHealthStatus.Testing
        };

        // в”Ђв”Ђ Level 1: Static Validation в”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђ
        result.LevelReached = ProbeLevel.StaticValidation;
        if (string.IsNullOrWhiteSpace(node.Address) || node.Port <= 0 || node.Port > 65535)
        {
            result.IsSuccess = false;
            result.FailureType = ProbeFailureType.UnsupportedProtocol;
            result.ResultStatus = NodeHealthStatus.Unsupported;
            result.ErrorMessage = "Node has invalid host address or port.";
            return result;
        }

        var compatibleDefs = _compatibilityService.GetCompatibleDefinitions(node);
        if (compatibleDefs.Count == 0)
        {
            result.IsSuccess = false;
            result.FailureType = ProbeFailureType.UnsupportedProtocol;
            result.ResultStatus = NodeHealthStatus.Unsupported;
            result.ErrorMessage = $"Protocol {node.Protocol} with {node.Transport}/{node.Security} is not supported.";
            return result;
        }

        var coreDef = compatibleDefs.FirstOrDefault(definition =>
            string.Equals(definition.Id, selectedCoreId, StringComparison.OrdinalIgnoreCase));
        if (coreDef == null)
        {
            result.IsSuccess = false;
            result.FailureType = ProbeFailureType.NoCompatibleCore;
            result.ResultStatus = NodeHealthStatus.Unsupported;
            result.ErrorMessage = $"Selected core '{selectedCoreId}' is not compatible with this node.";
            return result;
        }

        var adapter = _coreRegistry.GetAdapter(coreDef.Id);
        var binaryPath = _packageManager.GetCoreExecutablePath(coreDef.Id);

        if (adapter == null || string.IsNullOrEmpty(binaryPath) || !File.Exists(binaryPath))
        {
            result.IsSuccess = false;
            result.FailureType = ProbeFailureType.NoCompatibleCore;
            result.ResultStatus = NodeHealthStatus.Unsupported;
            result.ErrorMessage = $"Required core '{coreDef.Id}' is not installed.";
            return result;
        }

        result.CoreId = coreDef.Id;

        // в”Ђв”Ђ Level 2: DNS Resolution (Informational / Non-fatal) в”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђ
        result.LevelReached = ProbeLevel.DnsResolution;
        if (!IPAddress.TryParse(node.Address, out _))
        {
            try
            {
                using var dnsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                dnsCts.CancelAfter(TimeSpan.FromMilliseconds(1500));
                _ = await Dns.GetHostAddressesAsync(node.Address, dnsCts.Token);
            }
            catch
            {
                // Non-fatal: Local DNS might be censored or filtered, while core handles upstream resolution
            }
        }

        // в”Ђв”Ђ Level 3: TCP Precheck (Skipped for UDP/QUIC-based protocols) в”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђ
        result.LevelReached = ProbeLevel.TcpPrecheck;
        var isUdpQuicProtocol = node.Protocol is ProxyProtocol.Hysteria2 or ProxyProtocol.Tuic or ProxyProtocol.Hysteria or ProxyProtocol.Juicity or ProxyProtocol.ShadowQuic || node.Transport == TransportType.Quic;

        if (!isUdpQuicProtocol)
        {
            try
            {
                using var tcpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                tcpCts.CancelAfter(TimeSpan.FromMilliseconds(2000));

                var physicalIp = GetPrimaryPhysicalInterfaceIp();
                using var tcpClient = CanBindIpv4ForHost(node.Address, physicalIp)
                    ? new TcpClient(new IPEndPoint(physicalIp!, 0))
                    : new TcpClient();
                var swTcp = Stopwatch.StartNew();
                await tcpClient.ConnectAsync(node.Address, node.Port, tcpCts.Token);
                swTcp.Stop();

                result.EndpointLatencyMs = (int)swTcp.ElapsedMilliseconds;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // In censored or UDP/Reality setups, direct TCP may fail or be filtered,
                // but the node may still work through the core adapter.
                result.EndpointLatencyMs = 0;
                _logger?.LogDebug(ex, "Direct TCP precheck skipped for {Address}:{Port}", node.Address, node.Port);
            }
        }
        else
        {
            // UDP/QUIC protocol (Hysteria2, TUIC) bypasses TCP L4 connection precheck
            result.EndpointLatencyMs = 0;
        }

        // в”Ђв”Ђ Level 4: Ephemeral Core Launch & Local Inbound Readiness в”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђ
        result.LevelReached = ProbeLevel.CoreLaunchAndLocalInbound;
        var (socksPort, httpPort) = await _portAllocator.AllocatePortPairAsync(ct);
        var testSessionDir = Path.Combine(AppContext.BaseDirectory, "runtime", "temp", "health", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testSessionDir);

        WindowsJobObject? jobObject = null;
        Process? coreProc = null;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    jobObject = new WindowsJobObject();
                }
                catch
                {
                    // Fallback without JobObject
                }
            }

            var configJson = await adapter.GenerateClientConfigJsonAsync(node, socksPort, httpPort, ct);
            configJson = InjectDirectInterfaceBinding(configJson, adapter);
            var configPath = Path.Combine(testSessionDir, "config.json");
            await File.WriteAllTextAsync(configPath, configJson, new UTF8Encoding(false), ct);

            var startInfo = new ProcessStartInfo
            {
                FileName = binaryPath,
                Arguments = string.Format(coreDef.LaunchArgumentsTemplate ?? "run -c {0}", $"\"{configPath}\""),
                WorkingDirectory = testSessionDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            var resourcesDir = Path.Combine(AppContext.BaseDirectory, "runtime", "resources");
            var assetDir = Directory.Exists(resourcesDir) ? resourcesDir : Path.GetDirectoryName(binaryPath);
            if (!string.IsNullOrEmpty(assetDir))
            {
                startInfo.Environment["XRAY_LOCATION_ASSET"] = assetDir;
                startInfo.Environment["V2RAY_LOCATION_ASSET"] = assetDir;
            }

            var coreLogs = new StringBuilder();
            coreProc = new Process { StartInfo = startInfo };
            coreProc.OutputDataReceived += (_, e) => { if (e.Data != null) coreLogs.AppendLine(e.Data); };
            coreProc.ErrorDataReceived += (_, e) => { if (e.Data != null) coreLogs.AppendLine(e.Data); };
            coreProc.Start();
            coreProc.BeginOutputReadLine();
            coreProc.BeginErrorReadLine();

            if (OperatingSystem.IsWindows() && jobObject != null)
            {
                jobObject.AssignProcess(coreProc);
            }

            // Wait for local SOCKS or HTTP port readiness
            var isSocksReady = await WaitForLocalPortAsync("127.0.0.1", socksPort, TimeSpan.FromSeconds(6), ct, coreProc);
            if (!isSocksReady || coreProc.HasExited)
            {
                result.IsSuccess = false;
                result.FailureType = ProbeFailureType.LocalInboundFailure;
                result.ResultStatus = NodeHealthStatus.Unknown;
                var logSummary = coreLogs.ToString().Trim();
                result.ErrorMessage = !string.IsNullOrWhiteSpace(logSummary) 
                    ? $"Core failed to open inbound ({socksPort}/{httpPort}): {logSummary}" 
                    : $"Ephemeral core failed to open local inbound ports ({socksPort}/{httpPort}).";
                return result;
            }

            // v2rayN parity: Task.Delay(1000) после старта core — даём время на установку исходящего соединения.
            // Без этого HTTP-запрос уходит раньше чем core установил тоннель → таймаут → ложный "мёртвый".
            await Task.Delay(1000, ct);

            // ── Level 5: Real HTTP(S) Probe Through SOCKS5 Proxy ──────────────────

            result.LevelReached = ProbeLevel.HttpThroughProxy;
            var targets = options.CustomTargets != null && options.CustomTargets.Count > 0 
                ? options.CustomTargets 
                : _targetProvider.GetTargets().Take(2).ToList();

            // 1-to-1 parity with v2rayN: Always connect via SOCKS5 to ephemeral core
            var proxyUri = $"socks5://127.0.0.1:{socksPort}";
            var probeTimeoutSeconds = options.TimeoutSeconds > 0 ? Math.Min(options.TimeoutSeconds, 15) : 8;
            using var proxyHandler = new SocketsHttpHandler
            {
                Proxy = new WebProxy(proxyUri),
                UseProxy = true,
                AllowAutoRedirect = false,
                ConnectTimeout = TimeSpan.FromSeconds(probeTimeoutSeconds)
            };

            using var httpClient = new HttpClient(proxyHandler)
            {
                Timeout = TimeSpan.FromSeconds(probeTimeoutSeconds + 2)
            };
            httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36");

            var httpLatencies = new List<int>();
            string lastHttpError = string.Empty;
            var target = targets.Count > 0
                ? targets[0]
                : new HealthTarget { Id = "real_ping", Url = "https://www.google.com/generate_204", ExpectedStatusCode = 204 };

            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var attemptCts = new CancellationTokenSource(TimeSpan.FromSeconds(probeTimeoutSeconds));
                    using var linkedAttemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct, attemptCts.Token);
                    var swHttp = Stopwatch.StartNew();
                    using var response = await httpClient.GetAsync(target.Url, HttpCompletionOption.ResponseHeadersRead, linkedAttemptCts.Token);
                    swHttp.Stop();

                    // Reachability alone is not proof of the expected target response.
                    var elapsed = (int)swHttp.ElapsedMilliseconds;
                    if (MeasurementPresentation.IsExpectedProbeStatus((int)response.StatusCode, target.ExpectedStatusCode))
                    {
                        httpLatencies.Add(Math.Max(1, elapsed));
                        result.HealthTarget = target.Id;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastHttpError = ex.Message;
                }

                if (attempt == 0 && !ct.IsCancellationRequested)
                {
                    await Task.Delay(100, ct);
                }
            }

            // Fallback: If primary target fails and a secondary target exists (e.g. Cloudflare), try it
            if (httpLatencies.Count == 0 && targets.Count > 1)
            {
                var fallbackTarget = targets[1];
                try
                {
                    using var fbCts = new CancellationTokenSource(TimeSpan.FromSeconds(probeTimeoutSeconds));
                    using var linkedFb = CancellationTokenSource.CreateLinkedTokenSource(ct, fbCts.Token);
                    var swFb = Stopwatch.StartNew();
                    using var response = await httpClient.GetAsync(fallbackTarget.Url, HttpCompletionOption.ResponseHeadersRead, linkedFb.Token);
                    swFb.Stop();

                    var elapsed = (int)swFb.ElapsedMilliseconds;
                    if (MeasurementPresentation.IsExpectedProbeStatus((int)response.StatusCode, fallbackTarget.ExpectedStatusCode))
                    {
                        httpLatencies.Add(Math.Max(1, elapsed));
                        result.HealthTarget = fallbackTarget.Id;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { lastHttpError = ex.Message; }
            }

            if (httpLatencies.Count > 0)
            {
                var medianHttp = httpLatencies.Min();
                result.HttpLatencyMs = medianHttp;
                result.TotalLatencyMs = medianHttp;
                result.IsSuccess = true;
                result.ResultStatus = NodeHealthStatus.Healthy;
                result.LevelReached = ProbeLevel.HttpThroughProxy;
            }
            else
            {
                result.IsSuccess = false;
                result.FailureType = ProbeFailureType.HttpTimeout;
                result.ResultStatus = NodeHealthStatus.Dead;
                result.HttpLatencyMs = -1;
                result.TotalLatencyMs = -1;
                var logSummary = coreLogs.ToString().Trim();
                result.ErrorMessage = !string.IsNullOrEmpty(lastHttpError)
                    ? lastHttpError
                    : (!string.IsNullOrEmpty(logSummary) ? logSummary : "HTTP probe through proxy timed out or failed.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            result.IsSuccess = false;
            result.FailureType = ProbeFailureType.Cancelled;
            result.ResultStatus = NodeHealthStatus.Unknown;
            result.ErrorMessage = "Probe operation was cancelled by user.";
            throw;
        }
        catch (HttpRequestException ex) when (ex.InnerException is SocketException se && se.SocketErrorCode == SocketError.TimedOut)
        {
            result.IsSuccess = false;
            result.FailureType = ProbeFailureType.HttpTimeout;
            result.ResultStatus = NodeHealthStatus.Dead;
            result.ErrorMessage = $"HTTP request through proxy timed out: {ex.Message}";
        }
        catch (HttpRequestException ex) when (ex.Message.Contains("SSL") || ex.Message.Contains("TLS") || ex.Message.Contains("Reality", StringComparison.OrdinalIgnoreCase))
        {
            result.IsSuccess = false;
            result.FailureType = node.Security == SecurityType.Reality ? ProbeFailureType.RealityHandshakeFailure : ProbeFailureType.TlsFailure;
            result.ResultStatus = NodeHealthStatus.Dead;
            result.ErrorMessage = $"TLS/Reality handshake failed through proxy: {ex.Message}";
        }
        catch (Exception ex)
        {
            result.IsSuccess = false;
            result.FailureType = result.LevelReached == ProbeLevel.CoreLaunchAndLocalInbound
                ? ProbeFailureType.CoreLaunchFailure : ProbeFailureType.ProxyConnectTimeout;
            result.ResultStatus = result.LevelReached == ProbeLevel.CoreLaunchAndLocalInbound
                ? NodeHealthStatus.Unknown : NodeHealthStatus.Dead;
            result.ErrorMessage = $"HTTP probe through proxy failed: {ex.Message}";
        }
        finally
        {
            // в”Ђв”Ђ Cleanup: Zero Orphan Processes, Delete Temp Dir, Free Ports в”Ђв”Ђв”Ђв”Ђ
            StopEphemeralCoreProcess(coreProc);
            try { jobObject?.Dispose(); } catch { }

            _portAllocator.ReleasePortPair(socksPort, httpPort);

            try
            {
                if (Directory.Exists(testSessionDir))
                {
                    Directory.Delete(testSessionDir, recursive: true);
                }
            }
            catch
            {
                // Non-fatal temp cleanup
            }
        }

        return result;
    }

    public async Task<double> MeasureSpeedAsync(
        ProxyNode node,
        string speedTestUrl,
        int timeoutSeconds = 7,
        CancellationToken ct = default)
    {
        var details = await MeasureSpeedDetailedAsync(node, speedTestUrl, timeoutSeconds, ct);
        return details.CalculatedMbps;
    }

    public async Task<SpeedMeasurementDetails> MeasureSpeedDetailedAsync(
        ProxyNode node,
        string speedTestUrl,
        int timeoutSeconds = 7,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(node);

        var timestampUtc = DateTime.UtcNow;
        var emptyResult = new SpeedMeasurementDetails(0, 0, 0, 0, 0, timestampUtc, "UnsupportedProtocol");

        var compatibleDefs = _compatibilityService.GetCompatibleDefinitions(node);
        if (compatibleDefs.Count == 0) return emptyResult;

        var runnable = GetRunnableCoreCandidates(node, compatibleDefs);
        if (runnable.Count == 0) return emptyResult with { RawSource = "NoCompatibleCore" };

        // Bound alternate-core trials independently of the payload measurement window.
        SpeedMeasurementDetails? last = null;
        using var overall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        overall.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds * 3 + 12, 15, 75)));
        foreach (var candidate in runnable.Take(2))
        {
            try
            {
                last = await MeasureSpeedWithCoreAsync(node, speedTestUrl, timeoutSeconds,
                    candidate.Definition.Id, overall.Token);
                if (last.CalculatedMbps > 0) return last;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && overall.IsCancellationRequested)
            {
                return emptyResult with { RawSource = "Timeout" };
            }
        }
        ct.ThrowIfCancellationRequested();
        return last ?? emptyResult;
    }

    private async Task<SpeedMeasurementDetails> MeasureSpeedWithCoreAsync(
        ProxyNode node, string speedTestUrl, int timeoutSeconds, string coreId, CancellationToken ct)
    {
        var timestampUtc = DateTime.UtcNow;
        var emptyResult = new SpeedMeasurementDetails(0, 0, 0, 0, 0, timestampUtc, "UnsupportedProtocol");
        var selected = GetRunnableCoreCandidates(node, _compatibilityService.GetCompatibleDefinitions(node))
            .FirstOrDefault(candidate => string.Equals(candidate.Definition.Id, coreId, StringComparison.OrdinalIgnoreCase));
        if (selected.Definition == null || selected.Adapter == null || string.IsNullOrWhiteSpace(selected.BinaryPath))
            return emptyResult with { RawSource = "NoCompatibleCore" };

        var coreDef = selected.Definition;
        var adapter = selected.Adapter;
        var binaryPath = selected.BinaryPath;

        var (socksPort, httpPort) = await _portAllocator.AllocatePortPairAsync(ct);
        var testSessionDir = Path.Combine(AppContext.BaseDirectory, "runtime", "temp", "speed", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testSessionDir);

        WindowsJobObject? jobObject = null;
        Process? coreProc = null;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                try { jobObject = new WindowsJobObject(); } catch { }
            }

            var configJson = await adapter.GenerateClientConfigJsonAsync(node, socksPort, httpPort, ct);
            configJson = InjectDirectInterfaceBinding(configJson, adapter);
            var configPath = Path.Combine(testSessionDir, "config.json");
            await File.WriteAllTextAsync(configPath, configJson, new UTF8Encoding(false), ct);

            var startInfo = new ProcessStartInfo
            {
                FileName = binaryPath,
                Arguments = string.Format(coreDef.LaunchArgumentsTemplate ?? "run -c {0}", $"\"{configPath}\""),
                WorkingDirectory = testSessionDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            var resourcesDir = Path.Combine(AppContext.BaseDirectory, "runtime", "resources");
            var assetDir = Directory.Exists(resourcesDir) ? resourcesDir : Path.GetDirectoryName(binaryPath);
            if (!string.IsNullOrEmpty(assetDir))
            {
                startInfo.Environment["XRAY_LOCATION_ASSET"] = assetDir;
                startInfo.Environment["V2RAY_LOCATION_ASSET"] = assetDir;
            }

            coreProc = new Process { StartInfo = startInfo };
            // Drain both streams without retaining or exposing sensitive configuration logs.
            coreProc.OutputDataReceived += (_, _) => { };
            coreProc.ErrorDataReceived += (_, _) => { };
            coreProc.Start();
            coreProc.BeginOutputReadLine();
            coreProc.BeginErrorReadLine();

            if (OperatingSystem.IsWindows() && jobObject != null)
            {
                jobObject.AssignProcess(coreProc);
            }

            var isSocksReady = await WaitForLocalPortAsync("127.0.0.1", socksPort, TimeSpan.FromSeconds(6), ct, coreProc);
            if (!isSocksReady || coreProc.HasExited)
            {
                return new SpeedMeasurementDetails(0, 0, 0, 0, 0, timestampUtc, "CoreFailedToListen");
            }

            // Р”Р°С‘Рј core РІСЂРµРјСЏ РЅР° СѓСЃС‚Р°РЅРѕРІРєСѓ РёСЃС…РѕРґСЏС‰РµРіРѕ СЃРѕРµРґРёРЅРµРЅРёСЏ (v2rayN parity: Task.Delay(1000))
            await Task.Delay(1000, ct);

            var proxyUri = $"socks5://127.0.0.1:{socksPort}";
            using var proxyHandler = new SocketsHttpHandler
            {
                Proxy = new WebProxy(proxyUri),
                UseProxy = true,
                ConnectTimeout = TimeSpan.FromSeconds(Math.Min(timeoutSeconds, 8))
            };

            using var httpClient = new HttpClient(proxyHandler)
            {
                Timeout = TimeSpan.FromSeconds(timeoutSeconds + 5)
            };
            httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36");

                        HttpResponseMessage? response = null;
            var effectiveSpeedUrl = MeasurementPresentation.NormalizeSpeedUrl(speedTestUrl);
            try
            {
                using var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Min(timeoutSeconds, 8)));
                using var linkedConnectCts = CancellationTokenSource.CreateLinkedTokenSource(ct, connectCts.Token);
                response = await httpClient.GetAsync(effectiveSpeedUrl, HttpCompletionOption.ResponseHeadersRead, linkedConnectCts.Token);
                if (!response.IsSuccessStatusCode && !string.Equals(effectiveSpeedUrl, MeasurementPresentation.FallbackSpeedUrl, StringComparison.OrdinalIgnoreCase))
                {
                    response.Dispose();
                    response = null;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { response = null; }

            if (response == null)
            {
                using var fbConnectCts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Min(timeoutSeconds, 8)));
                using var linkedFbCts = CancellationTokenSource.CreateLinkedTokenSource(ct, fbConnectCts.Token);
                response = await httpClient.GetAsync(MeasurementPresentation.FallbackSpeedUrl, HttpCompletionOption.ResponseHeadersRead, linkedFbCts.Token);
            }

            using (response)
            {
                return await SpeedResponseReader.ReadAsync(response, TimeSpan.FromSeconds(timeoutSeconds), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SpeedMeasurementDetails(0, 0, 0, 0, 0, timestampUtc, $"Exception: {ex.GetType().Name} - {ex.Message}");
        }
        finally
        {
            StopEphemeralCoreProcess(coreProc);
            try { jobObject?.Dispose(); } catch { }
            _portAllocator.ReleasePortPair(socksPort, httpPort);

            try
            {
                if (Directory.Exists(testSessionDir))
                {
                    Directory.Delete(testSessionDir, recursive: true);
                }
            }
            catch { }
        }
    }

    private List<(CoreDefinition Definition, ICoreAdapter? Adapter, string? BinaryPath)> GetRunnableCoreCandidates(
        ProxyNode node,
        IReadOnlyList<CoreDefinition> compatibleDefinitions) =>
        compatibleDefinitions
            .Select(definition => (Definition: definition,
                Adapter: _coreRegistry.GetAdapter(definition.Id),
                BinaryPath: _packageManager.GetCoreExecutablePath(definition.Id)))
            .Where(candidate => candidate.Adapter != null &&
                                candidate.Adapter.Supports(node.Protocol, node.Transport, node.Security) &&
                                !string.IsNullOrWhiteSpace(candidate.BinaryPath) &&
                                File.Exists(candidate.BinaryPath))
            .ToList();

    private static async Task<bool> WaitForLocalPortAsync(string host, int port, TimeSpan timeout, CancellationToken ct, Process? coreProcess = null)
    {
        var sw = Stopwatch.StartNew();
        ReadOnlyMemory<byte> socks5Greeting = new byte[] { 0x05, 0x01, 0x00 };
        var buf = new byte[2];

        while (sw.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            if (coreProcess?.HasExited == true)
                return false;

            try
            {
                using var tcp = new TcpClient();
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(300);
                await tcp.ConnectAsync(host, port, cts.Token);
                var stream = tcp.GetStream();
                await stream.WriteAsync(socks5Greeting, cts.Token);
                await stream.ReadExactlyAsync(buf.AsMemory(0, 2), cts.Token);
                if (buf[0] == 0x05 && buf[1] == 0x00)
                    return true;
                await Task.Delay(50, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                await Task.Delay(50, ct);
            }
        }

        return false;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Mixed test (v2rayN Mixedtest parity): Р·Р°РїСѓСЃРєР°РµС‚ РћР”РРќ ephemeral core Рё РІС‹РїРѕР»РЅСЏРµС‚ С‡РµСЂРµР· РЅРµРіРѕ
    /// RealPing (HTTP 204) + SpeedTest Р·Р° РѕРґРёРЅ Р¶РёР·РЅРµРЅРЅС‹Р№ С†РёРєР» РїСЂРѕС†РµСЃСЃР°.
    /// Р­РєРѕРЅРѕРјРёСЏ: РІРјРµСЃС‚Рѕ РґРІСѓС… Р·Р°РїСѓСЃРєРѕРІ core (~3вЂ“6 СЃРµРє РєР°Р¶РґС‹Р№) вЂ” РѕРґРёРЅ (~3вЂ“6 СЃРµРє СЃСѓРјРјР°СЂРЅРѕ).
    /// </remarks>
    public async Task<(NodeProbeResult Probe, SpeedMeasurementDetails? Speed)> ProbeThenMeasureAsync(
        ProxyNode node,
        HealthTestOptions options,
        string speedTestUrl,
        int speedTimeoutSeconds = 12,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(node);

        var timestampUtc = DateTime.UtcNow;
        var probeResult = new NodeProbeResult
        {
            NodeId = node.Id,
            Timestamp = timestampUtc,
            ResultStatus = NodeHealthStatus.Testing,
            LevelReached = ProbeLevel.StaticValidation
        };

        // в”Ђв”Ђ Level 1: Static Validation в”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђ
        if (string.IsNullOrWhiteSpace(node.Address) || node.Port <= 0 || node.Port > 65535)
        {
            probeResult.IsSuccess = false;
            probeResult.FailureType = ProbeFailureType.UnsupportedProtocol;
            probeResult.ResultStatus = NodeHealthStatus.Unsupported;
            probeResult.ErrorMessage = "Node has invalid host address or port.";
            return (probeResult, null);
        }

        var compatibleDefs = _compatibilityService.GetCompatibleDefinitions(node);
        if (compatibleDefs.Count == 0)
        {
            probeResult.IsSuccess = false;
            probeResult.FailureType = ProbeFailureType.UnsupportedProtocol;
            probeResult.ResultStatus = NodeHealthStatus.Unsupported;
            probeResult.ErrorMessage = $"Protocol {node.Protocol}/{node.Transport}/{node.Security} is not supported.";
            return (probeResult, null);
        }

        var coreDef = compatibleDefs[0];
        var adapter = _coreRegistry.GetAdapter(coreDef.Id);
        var binaryPath = _packageManager.GetCoreExecutablePath(coreDef.Id);

        if (adapter == null || string.IsNullOrEmpty(binaryPath) || !File.Exists(binaryPath))
        {
            probeResult.IsSuccess = false;
            probeResult.FailureType = ProbeFailureType.NoCompatibleCore;
            probeResult.ResultStatus = NodeHealthStatus.Unsupported;
            probeResult.ErrorMessage = $"Required core '{coreDef.Id}' is not installed.";
            return (probeResult, null);
        }

        probeResult.CoreId = coreDef.Id;

        // в”Ђв”Ђ Level 2: DNS Resolution (Non-fatal) в”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђ
        probeResult.LevelReached = ProbeLevel.DnsResolution;
        if (!IPAddress.TryParse(node.Address, out _))
        {
            try
            {
                using var dnsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                dnsCts.CancelAfter(TimeSpan.FromMilliseconds(1500));
                _ = await Dns.GetHostAddressesAsync(node.Address, dnsCts.Token);
            }
            catch { /* Non-fatal */ }
        }

        // в”Ђв”Ђ Level 3: TCP Precheck (skipped for UDP/QUIC) в”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђ
        probeResult.LevelReached = ProbeLevel.TcpPrecheck;
        var isUdpQuic = node.Protocol is ProxyProtocol.Hysteria2 or ProxyProtocol.Tuic
            or ProxyProtocol.Hysteria or ProxyProtocol.Juicity or ProxyProtocol.ShadowQuic
            || node.Transport == TransportType.Quic;

        if (!isUdpQuic)
        {
            try
            {
                using var tcpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                tcpCts.CancelAfter(TimeSpan.FromMilliseconds(2000));
                var physicalIp = GetPrimaryPhysicalInterfaceIp();
                using var tcpClient = CanBindIpv4ForHost(node.Address, physicalIp)
                    ? new TcpClient(new IPEndPoint(physicalIp!, 0))
                    : new TcpClient();
                var swTcp = Stopwatch.StartNew();
                await tcpClient.ConnectAsync(node.Address, node.Port, tcpCts.Token);
                swTcp.Stop();
                probeResult.EndpointLatencyMs = (int)swTcp.ElapsedMilliseconds;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { probeResult.EndpointLatencyMs = 0; }
        }

        // в”Ђв”Ђ Level 4: Launch ONE ephemeral core в”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђ
        probeResult.LevelReached = ProbeLevel.CoreLaunchAndLocalInbound;
        var (socksPort, httpPort) = await _portAllocator.AllocatePortPairAsync(ct);
        var testSessionDir = Path.Combine(AppContext.BaseDirectory, "runtime", "temp", "mixed", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testSessionDir);

        WindowsJobObject? jobObject = null;
        Process? coreProc = null;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                try { jobObject = new WindowsJobObject(); } catch { }
            }

            var configJson = await adapter.GenerateClientConfigJsonAsync(node, socksPort, httpPort, ct);
            configJson = InjectDirectInterfaceBinding(configJson, adapter);
            var configPath = Path.Combine(testSessionDir, "config.json");
            await File.WriteAllTextAsync(configPath, configJson, new UTF8Encoding(false), ct);

            var startInfo = new ProcessStartInfo
            {
                FileName = binaryPath,
                Arguments = string.Format(coreDef.LaunchArgumentsTemplate ?? "run -c {0}", $"\"{configPath}\""),
                WorkingDirectory = testSessionDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            var resourcesDir = Path.Combine(AppContext.BaseDirectory, "runtime", "resources");
            var assetDir = Directory.Exists(resourcesDir) ? resourcesDir : Path.GetDirectoryName(binaryPath);
            if (!string.IsNullOrEmpty(assetDir))
            {
                startInfo.Environment["XRAY_LOCATION_ASSET"] = assetDir;
                startInfo.Environment["V2RAY_LOCATION_ASSET"] = assetDir;
            }

            var coreLogs = new StringBuilder();
            coreProc = new Process { StartInfo = startInfo };
            coreProc.OutputDataReceived += (_, e) => { if (e.Data != null) coreLogs.AppendLine(e.Data); };
            coreProc.ErrorDataReceived += (_, e) => { if (e.Data != null) coreLogs.AppendLine(e.Data); };
            coreProc.Start();
            coreProc.BeginOutputReadLine();
            coreProc.BeginErrorReadLine();

            if (OperatingSystem.IsWindows() && jobObject != null)
                jobObject.AssignProcess(coreProc);

            var isSocksReady = await WaitForLocalPortAsync("127.0.0.1", socksPort, TimeSpan.FromSeconds(6), ct, coreProc);
            if (!isSocksReady || coreProc.HasExited)
            {
                probeResult.IsSuccess = false;
                probeResult.FailureType = ProbeFailureType.LocalInboundFailure;
                probeResult.ResultStatus = NodeHealthStatus.Unknown;
                var logSummary = coreLogs.ToString().Trim();
                probeResult.ErrorMessage = !string.IsNullOrWhiteSpace(logSummary)
                    ? $"Core failed to open inbound ({socksPort}/{httpPort}): {logSummary}"
                    : $"Ephemeral core failed to open local inbound ports ({socksPort}/{httpPort}).";
                return (probeResult, null);
            }

            // v2rayN parity: Task.Delay(1000) вЂ” Р¶РґС‘Рј РїРѕРєР° core СѓСЃС‚Р°РЅРѕРІРёС‚ РёСЃС…РѕРґСЏС‰РёР№ С‚РѕРЅРЅРµР»СЊ
            await Task.Delay(1000, ct);

            var proxyUri = $"socks5://127.0.0.1:{socksPort}";

            // в”Ђв”Ђ Level 5: RealPing through this core в”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђ
            probeResult.LevelReached = ProbeLevel.HttpThroughProxy;
            var targets = options.CustomTargets != null && options.CustomTargets.Count > 0
                ? options.CustomTargets
                : _targetProvider.GetTargets().Take(2).ToList();

            var pingTimeout = options.TimeoutSeconds > 0 ? Math.Min(options.TimeoutSeconds, 15) : 8;
            using var pingHandler = new SocketsHttpHandler
            {
                Proxy = new WebProxy(proxyUri),
                UseProxy = true,
                AllowAutoRedirect = false,
                ConnectTimeout = TimeSpan.FromSeconds(pingTimeout)
            };
            using var pingClient = new HttpClient(pingHandler)
            {
                Timeout = TimeSpan.FromSeconds(pingTimeout + 2)
            };
            pingClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36");

            var httpLatencies = new List<int>();
            string lastError = string.Empty;

            var target = targets.Count > 0
                ? targets[0]
                : new HealthTarget { Id = "real_ping", Url = "https://www.google.com/generate_204", ExpectedStatusCode = 204 };

            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var attemptCts = new CancellationTokenSource(TimeSpan.FromSeconds(pingTimeout));
                    using var linkedAttemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct, attemptCts.Token);
                    var sw = Stopwatch.StartNew();
                    using var resp = await pingClient.GetAsync(target.Url, HttpCompletionOption.ResponseHeadersRead, linkedAttemptCts.Token);
                    sw.Stop();
                    var elapsed = (int)sw.ElapsedMilliseconds;
                    if (MeasurementPresentation.IsExpectedProbeStatus((int)resp.StatusCode, target.ExpectedStatusCode))
                    {
                        httpLatencies.Add(Math.Max(1, elapsed));
                        probeResult.HealthTarget = target.Id;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { lastError = ex.Message; }

                if (attempt == 0 && !ct.IsCancellationRequested)
                {
                    await Task.Delay(100, ct);
                }
            }

            if (httpLatencies.Count == 0 && targets.Count > 1)
            {
                var fallbackTarget = targets[1];
                try
                {
                    using var fbCts = new CancellationTokenSource(TimeSpan.FromSeconds(pingTimeout));
                    using var linkedFb = CancellationTokenSource.CreateLinkedTokenSource(ct, fbCts.Token);
                    var swFb = Stopwatch.StartNew();
                    using var resp = await pingClient.GetAsync(fallbackTarget.Url, HttpCompletionOption.ResponseHeadersRead, linkedFb.Token);
                    swFb.Stop();
                    var elapsed = (int)swFb.ElapsedMilliseconds;
                    if (MeasurementPresentation.IsExpectedProbeStatus((int)resp.StatusCode, fallbackTarget.ExpectedStatusCode))
                    {
                        httpLatencies.Add(Math.Max(1, elapsed));
                        probeResult.HealthTarget = fallbackTarget.Id;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { lastError = ex.Message; }
            }

            if (httpLatencies.Count > 0)
            {
                probeResult.HttpLatencyMs = httpLatencies.Min();
                probeResult.TotalLatencyMs = probeResult.HttpLatencyMs;
                probeResult.IsSuccess = true;
                probeResult.ResultStatus = NodeHealthStatus.Healthy;
            }
            else
            {
                probeResult.IsSuccess = false;
                probeResult.FailureType = ProbeFailureType.HttpTimeout;
                probeResult.ResultStatus = NodeHealthStatus.Dead;
                probeResult.HttpLatencyMs = -1;
                probeResult.TotalLatencyMs = -1;
                var logSummary = coreLogs.ToString().Trim();
                probeResult.ErrorMessage = !string.IsNullOrEmpty(lastError)
                    ? lastError
                    : (!string.IsNullOrEmpty(logSummary) ? logSummary : "HTTP probe timed out.");
                // РџРёРЅРі РїСЂРѕРІР°Р»РµРЅ вЂ” СЃРєРѕСЂРѕСЃС‚СЊ РќР• РёР·РјРµСЂСЏРµРј, core СѓР±РёРІР°РµРј РІ finally
                return (probeResult, null);
            }

            // в”Ђв”Ђ Level 6: SpeedTest С‡РµСЂРµР· РўРћРў Р–Р• Р¶РёРІРѕР№ core в”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђв”Ђ
            // v2rayN parity: РѕРґРёРЅ core вЂ” РїРёРЅРі + СЃРєРѕСЂРѕСЃС‚СЊ. РќРµС‚ РґРІРѕР№РЅРѕРіРѕ Р·Р°РїСѓСЃРєР° РїСЂРѕС†РµСЃСЃР°.
            SpeedMeasurementDetails? speedResult = null;
            try
            {
                using var speedHandler = new SocketsHttpHandler
                {
                    Proxy = new WebProxy(proxyUri),
                    UseProxy = true,
                    ConnectTimeout = TimeSpan.FromSeconds(Math.Min(speedTimeoutSeconds, 8))
                };
                using var speedClient = new HttpClient(speedHandler)
                {
                    Timeout = TimeSpan.FromSeconds(speedTimeoutSeconds + 5)
                };
                speedClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36");

                                HttpResponseMessage? speedResponse = null;
                var effectiveSpeedUrl = MeasurementPresentation.NormalizeSpeedUrl(speedTestUrl);
                try
                {
                    using var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Min(speedTimeoutSeconds, 8)));
                    using var linkedConnectCts = CancellationTokenSource.CreateLinkedTokenSource(ct, connectCts.Token);
                    speedResponse = await speedClient.GetAsync(effectiveSpeedUrl, HttpCompletionOption.ResponseHeadersRead, linkedConnectCts.Token);
                    if (!speedResponse.IsSuccessStatusCode && !string.Equals(effectiveSpeedUrl, MeasurementPresentation.FallbackSpeedUrl, StringComparison.OrdinalIgnoreCase))
                    {
                        speedResponse.Dispose();
                        speedResponse = null;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { speedResponse = null; }

                if (speedResponse == null)
                {
                    using var fbConnectCts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Min(speedTimeoutSeconds, 8)));
                    using var linkedFbCts = CancellationTokenSource.CreateLinkedTokenSource(ct, fbConnectCts.Token);
                    speedResponse = await speedClient.GetAsync(MeasurementPresentation.FallbackSpeedUrl, HttpCompletionOption.ResponseHeadersRead, linkedFbCts.Token);
                }

                using (speedResponse)
                {
                    speedResult = await SpeedResponseReader.ReadAsync(
                        speedResponse,
                        TimeSpan.FromSeconds(speedTimeoutSeconds),
                        ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "SpeedTest phase failed for {NodeId} in ProbeThenMeasure", node.Id);
                speedResult = new SpeedMeasurementDetails(0, 0, 0, 0, 0, timestampUtc, $"SpeedException: {ex.GetType().Name}");
            }

            return (probeResult, speedResult);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            probeResult.IsSuccess = false;
            probeResult.FailureType = ProbeFailureType.Cancelled;
            probeResult.ResultStatus = NodeHealthStatus.Unknown;
            probeResult.ErrorMessage = "Probe+Measure cancelled.";
            throw;
        }
        catch (Exception ex)
        {
            probeResult.IsSuccess = false;
            probeResult.FailureType = ProbeFailureType.CoreLaunchFailure;
            probeResult.ResultStatus = NodeHealthStatus.Unknown;
            probeResult.ErrorMessage = $"ProbeThenMeasure failed: {ex.Message}";
            return (probeResult, null);
        }
        finally
        {
            StopEphemeralCoreProcess(coreProc);
            try { jobObject?.Dispose(); } catch { }
            _portAllocator.ReleasePortPair(socksPort, httpPort);

            try
            {
                if (Directory.Exists(testSessionDir))
                    Directory.Delete(testSessionDir, recursive: true);
            }
            catch { }
        }
    }

    public async Task<IReadOnlyDictionary<string, NodeProbeResult>> ProbeNodesBatchAsync(
        IReadOnlyList<ProxyNode> nodes,
        HealthTestOptions options,
        Action<string, NodeProbeResult>? onNodeUpdated = null,
        CancellationToken ct = default)
    {
        var results = new System.Collections.Concurrent.ConcurrentDictionary<string, NodeProbeResult>();
        if (nodes == null || nodes.Count == 0)
            return results;

        var validNodes = new List<ProxyNode>();
        foreach (var node in nodes)
        {
            if (string.IsNullOrWhiteSpace(node.Address) || node.Port <= 0 || node.Port > 65535)
            {
                var r = new NodeProbeResult
                {
                    NodeId = node.Id,
                    Timestamp = DateTime.UtcNow,
                    LevelReached = ProbeLevel.StaticValidation,
                    IsSuccess = false,
                    FailureType = ProbeFailureType.UnsupportedProtocol,
                    ResultStatus = NodeHealthStatus.Unsupported,
                    ErrorMessage = "Node has invalid host address or port."
                };
                results[node.Id] = r;
                onNodeUpdated?.Invoke(node.Id, r);
                continue;
            }

            var compDefs = _compatibilityService.GetCompatibleDefinitions(node);
            if (compDefs.Count == 0)
            {
                var r = new NodeProbeResult
                {
                    NodeId = node.Id,
                    Timestamp = DateTime.UtcNow,
                    LevelReached = ProbeLevel.StaticValidation,
                    IsSuccess = false,
                    FailureType = ProbeFailureType.UnsupportedProtocol,
                    ResultStatus = NodeHealthStatus.Unsupported,
                    ErrorMessage = $"Protocol {node.Protocol} is not supported."
                };
                results[node.Id] = r;
                onNodeUpdated?.Invoke(node.Id, r);
                continue;
            }

            validNodes.Add(node);
        }

        if (validNodes.Count == 0)
            return results;

        // Group valid nodes by core ID (e.g. xray vs sing-box)
        var coreGroups = validNodes.GroupBy(n =>
            GetRunnableCoreCandidates(n, _compatibilityService.GetCompatibleDefinitions(n))
                .FirstOrDefault().Definition?.Id);

        foreach (var group in coreGroups)
        {
            ct.ThrowIfCancellationRequested();
            var coreId = group.Key;
            var groupNodes = group.ToList();
            if (string.IsNullOrEmpty(coreId))
            {
                foreach (var node in groupNodes)
                {
                    var result = await ProbeNodeAsync(node, options, ct);
                    results[node.Id] = result;
                    onNodeUpdated?.Invoke(node.Id, result);
                }
                continue;
            }

            var coreDef = _coreRegistry.GetDefinition(coreId);
            var adapter = _coreRegistry.GetAdapter(coreId);
            var binaryPath = _packageManager.GetCoreExecutablePath(coreId);

            if (coreDef == null || adapter == null || string.IsNullOrEmpty(binaryPath) || !File.Exists(binaryPath))
            {
                foreach (var n in groupNodes)
                {
                    var r = new NodeProbeResult
                    {
                        NodeId = n.Id,
                        Timestamp = DateTime.UtcNow,
                        LevelReached = ProbeLevel.StaticValidation,
                        IsSuccess = false,
                        FailureType = ProbeFailureType.NoCompatibleCore,
                        ResultStatus = NodeHealthStatus.Unsupported,
                        ErrorMessage = $"Required core '{coreId}' is not installed."
                    };
                    results[n.Id] = r;
                    onNodeUpdated?.Invoke(n.Id, r);
                }
                continue;
            }

            // Keep at most two waves in a core process. A fixed 1000-node page
            // repeatedly hit the batch deadline and restarted unresolved nodes.
            var concurrency = Math.Clamp(options.Concurrency > 0 ? options.Concurrency : 8, 1, 64);
            await RunRealPingBatchWithRetestAsync(groupNodes, coreDef, adapter, binaryPath, options, results, onNodeUpdated,
                pageSize: Math.Min(64, concurrency * 2), ct, retryDepth: 0);
        }

        return results;
    }

    private async Task RunRealPingBatchWithRetestAsync(
        List<ProxyNode> nodes,
        CoreDefinition coreDef,
        ICoreAdapter adapter,
        string binaryPath,
        HealthTestOptions options,
        System.Collections.Concurrent.ConcurrentDictionary<string, NodeProbeResult> results,
        Action<string, NodeProbeResult>? onNodeUpdated,
        int pageSize,
        CancellationToken ct,
        int retryDepth)
    {
        if (nodes.Count == 0) return;

        // Keep the UI alive and avoid long silent recursive batches: small unresolved sets are finalized per node.
        if (pageSize <= 1 || nodes.Count <= 1)
        {
            var singleOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Clamp(options.Concurrency > 0 ? options.Concurrency : 8, 1, 64),
                CancellationToken = ct
            };

            await Parallel.ForEachAsync(nodes, singleOptions, async (node, innerCt) =>
            {
                var r = await ProbeNodeAsync(node, options, innerCt);
                results[node.Id] = r;
                onNodeUpdated?.Invoke(node.Id, r);
            });
            return;
        }

        var effectivePageSize = Math.Min(nodes.Count, pageSize);
        var failedNodes = new List<ProxyNode>();

        for (var offset = 0; offset < nodes.Count; offset += effectivePageSize)
        {
            ct.ThrowIfCancellationRequested();
            var batch = nodes.Skip(offset).Take(effectivePageSize).ToList();

            var (coreSuccess, batchResults) = await ProbeSingleCoreBatchAsync(
                batch, coreDef, adapter, binaryPath, options, onNodeUpdated, ct);

            if (!coreSuccess)
            {
                // Core failed to launch or bind all ports for this large batch; retest with smaller chunks (v2rayN parity)
                failedNodes.AddRange(batch);
            }
            else
            {
                // All nodes that produced a probe result are complete and have already updated the UI in real-time
                foreach (var node in batch)
                {
                    if (batchResults.TryGetValue(node.Id, out var r))
                    {
                        results[node.Id] = r;
                    }
                    else
                    {
                        // Unresolved node due to premature batch timeout; retest with smaller chunk
                        failedNodes.Add(node);
                    }
                }
            }
        }

        // v2rayN parity: Retest the failed part with pageSize / 2
        if (failedNodes.Count > 0 && retryDepth < 1)
        {
            ct.ThrowIfCancellationRequested();
            var nextPageSize = effectivePageSize / 2;
            _logger?.LogInformation("Retesting {Count} nodes with smaller batch size {PageSize}", failedNodes.Count, nextPageSize);
            await RunRealPingBatchWithRetestAsync(failedNodes, coreDef, adapter, binaryPath, options, results, onNodeUpdated, nextPageSize, ct, retryDepth + 1);
        }
        else if (failedNodes.Count > 0)
        {
            var fallbackOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Clamp(options.Concurrency > 0 ? options.Concurrency : 8, 1, 4),
                CancellationToken = ct
            };
            await Parallel.ForEachAsync(failedNodes, fallbackOptions, async (node, token) =>
            {
                var result = await ProbeNodeAsync(node, options, token);
                results[node.Id] = result;
                onNodeUpdated?.Invoke(node.Id, result);
            });
        }
    }

    private async Task<(bool CoreSuccess, Dictionary<string, NodeProbeResult> BatchResults)> ProbeSingleCoreBatchAsync(
        List<ProxyNode> batch,
        CoreDefinition coreDef,
        ICoreAdapter adapter,
        string binaryPath,
        HealthTestOptions options,
        Action<string, NodeProbeResult>? onNodeUpdated,
        CancellationToken ct)
    {
        var batchResults = new Dictionary<string, NodeProbeResult>();
        var allocatedPorts = await _portAllocator.AllocatePortsAsync(batch.Count, ct);
        var nodePortPairs = batch.Zip(allocatedPorts, (n, p) => (Node: n, Port: p)).ToList();

        var testSessionDir = Path.Combine(AppContext.BaseDirectory, "runtime", "temp", "health", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testSessionDir);

        WindowsJobObject? jobObject = null;
        Process? coreProc = null;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                try { jobObject = new WindowsJobObject(); } catch { }
            }

            var configJson = await adapter.GenerateBatchClientConfigJsonAsync(nodePortPairs, ct);
            configJson = InjectDirectInterfaceBinding(configJson, adapter);
            var configPath = Path.Combine(testSessionDir, "config.json");
            await File.WriteAllTextAsync(configPath, configJson, new UTF8Encoding(false), ct);

            var startInfo = new ProcessStartInfo
            {
                FileName = binaryPath,
                Arguments = string.Format(coreDef.LaunchArgumentsTemplate ?? "run -c {0}", $"\"{configPath}\""),
                WorkingDirectory = testSessionDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            var resourcesDir = Path.Combine(AppContext.BaseDirectory, "runtime", "resources");
            var assetDir = Directory.Exists(resourcesDir) ? resourcesDir : Path.GetDirectoryName(binaryPath);
            if (!string.IsNullOrEmpty(assetDir))
            {
                startInfo.Environment["XRAY_LOCATION_ASSET"] = assetDir;
                startInfo.Environment["V2RAY_LOCATION_ASSET"] = assetDir;
            }

            var coreLogs = new StringBuilder();
            coreProc = new Process { StartInfo = startInfo };
            coreProc.OutputDataReceived += (_, e) => { if (e.Data != null) coreLogs.AppendLine(e.Data); };
            coreProc.ErrorDataReceived += (_, e) => { if (e.Data != null) coreLogs.AppendLine(e.Data); };
            coreProc.Start();
            coreProc.BeginOutputReadLine();
            coreProc.BeginErrorReadLine();

            if (OperatingSystem.IsWindows() && jobObject != null)
            {
                jobObject.AssignProcess(coreProc);
            }

            // Wait for first port readiness
            var isReady = await WaitForLocalPortAsync("127.0.0.1", allocatedPorts[0], TimeSpan.FromSeconds(6), ct, coreProc);
            if (!isReady || coreProc.HasExited)
            {
                _logger?.LogWarning("Batch core failed to launch for {Count} nodes. Retrying with smaller batch.", batch.Count);
                return (false, batchResults);
            }

            // v2rayN parity: 1000ms pause after core start
            await Task.Delay(1000, ct);

            var targets = options.CustomTargets != null && options.CustomTargets.Count > 0
                ? options.CustomTargets.ToList()
                : _targetProvider.GetTargets().Take(2).ToList();

            var probeTimeoutSeconds = options.TimeoutSeconds > 0 ? Math.Min(options.TimeoutSeconds, 15) : 8;

            using var batchTimeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(probeTimeoutSeconds * 2, 15, 24)));
            using var batchLinkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, batchTimeoutCts.Token);
            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Clamp(options.Concurrency > 0 ? options.Concurrency : 8, 1, 64),
                CancellationToken = batchLinkedCts.Token
            };

            // v2rayN parity: parallel HTTP probe across all ports (2 attempts, 5s timeout, no HTTP status filter)
            try
            {
                await Parallel.ForEachAsync(nodePortPairs, parallelOptions, async (pair, innerCt) =>
                {
                    var (node, port) = pair;
                    var res = await ExecuteHttpProbeAsync(node, port, targets, probeTimeoutSeconds, attemptsPerTarget: 2, innerCt);
                    lock (batchResults)
                    {
                        batchResults[node.Id] = res;
                    }
                    onNodeUpdated?.Invoke(node.Id, res);
                });
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && batchTimeoutCts.IsCancellationRequested)
            {
                _logger?.LogWarning("Batch probe timed out after {Seconds}s for {Count} nodes. Unresolved nodes are finalized as timed out.", Math.Clamp(probeTimeoutSeconds * 2, 15, 24), batch.Count);
                foreach (var (node, _) in nodePortPairs)
                {
                    lock (batchResults)
                    {
                        if (batchResults.ContainsKey(node.Id))
                            continue;

                        var timeout = new NodeProbeResult
                        {
                            NodeId = node.Id,
                            Timestamp = DateTime.UtcNow,
                            LevelReached = ProbeLevel.HttpThroughProxy,
                            IsSuccess = false,
                            FailureType = ProbeFailureType.HttpTimeout,
                            ResultStatus = NodeHealthStatus.Unhealthy,
                            ErrorMessage = "Проверка узла превысила лимит времени."
                        };
                        batchResults[node.Id] = timeout;
                        onNodeUpdated?.Invoke(node.Id, timeout);
                    }
                }
            }

            return (true, batchResults);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error in batch probe execution for {Count} nodes", batch.Count);
            return (false, batchResults);
        }
        finally
        {
            StopEphemeralCoreProcess(coreProc);
            try { jobObject?.Dispose(); } catch { }
            _portAllocator.ReleasePorts(allocatedPorts);

            try
            {
                if (Directory.Exists(testSessionDir))
                    Directory.Delete(testSessionDir, recursive: true);
            }
            catch { }
        }
    }

    private static async Task<NodeProbeResult> ExecuteHttpProbeAsync(
        ProxyNode node,
        int port,
        IReadOnlyList<HealthTarget> targets,
        int timeoutSeconds,
        int attemptsPerTarget,
        CancellationToken ct)
    {
        var result = new NodeProbeResult
        {
            NodeId = node.Id,
            Timestamp = DateTime.UtcNow,
            LevelReached = ProbeLevel.HttpThroughProxy,
            ResultStatus = NodeHealthStatus.Testing
        };

        var target = targets.Count > 0
            ? targets[0]
            : new HealthTarget { Id = "real_ping", Url = "https://www.google.com/generate_204", ExpectedStatusCode = 204 };

        var fetchTimeout = TimeSpan.FromSeconds(Math.Min(timeoutSeconds > 0 ? timeoutSeconds : 8, 15));

        var proxyUri = $"socks5://127.0.0.1:{port}";
        using var proxyHandler = new SocketsHttpHandler
        {
            Proxy = new WebProxy(proxyUri),
            UseProxy = true,
                AllowAutoRedirect = false,
            ConnectTimeout = fetchTimeout
        };

        using var httpClient = new HttpClient(proxyHandler)
        {
            Timeout = fetchTimeout + TimeSpan.FromSeconds(2)
        };
        httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36");

        var httpLatencies = new List<int>();

        for (var i = 0; i < Math.Max(1, attemptsPerTarget); i++)
        {
            try
            {
                using var attemptTimeoutCts = new CancellationTokenSource(fetchTimeout);
                using var linkedAttemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct, attemptTimeoutCts.Token);
                var swHttp = Stopwatch.StartNew();
                using var response = await httpClient.GetAsync(target.Url, HttpCompletionOption.ResponseHeadersRead, linkedAttemptCts.Token).ConfigureAwait(false);
                swHttp.Stop();

                // Require the same response contract as active connection monitoring.
                var ms = (int)swHttp.ElapsedMilliseconds;
                if (MeasurementPresentation.IsExpectedProbeStatus((int)response.StatusCode, target.ExpectedStatusCode))
                {
                    httpLatencies.Add(Math.Max(1, ms));
                    result.HealthTarget = target.Id;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                result.ErrorMessage = ex.Message;
            }

            if (i < attemptsPerTarget - 1 && !ct.IsCancellationRequested)
            {
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }

        // Fallback: If primary target fails and a secondary target exists, test fallback
        if (httpLatencies.Count == 0 && targets.Count > 1)
        {
            var fallback = targets[1];
            try
            {
                using var fbTimeoutCts = new CancellationTokenSource(fetchTimeout);
                using var linkedFb = CancellationTokenSource.CreateLinkedTokenSource(ct, fbTimeoutCts.Token);
                var swFb = Stopwatch.StartNew();
                using var response = await httpClient.GetAsync(fallback.Url, HttpCompletionOption.ResponseHeadersRead, linkedFb.Token).ConfigureAwait(false);
                swFb.Stop();

                var ms = (int)swFb.ElapsedMilliseconds;
                if (MeasurementPresentation.IsExpectedProbeStatus((int)response.StatusCode, fallback.ExpectedStatusCode))
                {
                    httpLatencies.Add(Math.Max(1, ms));
                    result.HealthTarget = fallback.Id;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { result.ErrorMessage = ex.Message; }
        }

        if (httpLatencies.Count > 0)
        {
            var latency = httpLatencies.Min();
            result.HttpLatencyMs = latency;
            result.TotalLatencyMs = latency;
            result.IsSuccess = true;
            result.ResultStatus = NodeHealthStatus.Healthy;
        }
        else
        {
            result.IsSuccess = false;
            result.FailureType = ProbeFailureType.HttpTimeout;
            result.ResultStatus = NodeHealthStatus.Dead;
            result.HttpLatencyMs = -1;
            result.TotalLatencyMs = -1;
            if (string.IsNullOrEmpty(result.ErrorMessage))
            {
                result.ErrorMessage = "HTTP 204 probe timed out or failed.";
            }
        }

        return result;
    }

    private static void StopEphemeralCoreProcess(Process? process)
    {
        if (process == null)
            return;

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                if (!process.WaitForExit(3000) && !process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(2000);
                }
            }
        }
        catch
        {
            // Best-effort cleanup; callers still release ports and temp directories.
        }
        finally
        {
            try { process.Dispose(); } catch { }
        }
    }

    private static NodeProbeResult CreateDeadProbeResult(ProxyNode node, ProbeFailureType failureType, string message)
    {
        return new NodeProbeResult
        {
            NodeId = node.Id,
            Timestamp = DateTime.UtcNow,
            LevelReached = ProbeLevel.HttpThroughProxy,
            IsSuccess = false,
            FailureType = failureType,
            ResultStatus = NodeHealthStatus.Dead,
            ErrorMessage = message
        };
    }
}
