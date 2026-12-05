using System.Diagnostics;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Text.Json.Nodes;
using GXBRIEL.VPN.Application.Contracts;

namespace GXBRIEL.VPN.Application.Telemetry;

public sealed class TrafficTelemetryProvider : ITrafficTelemetryProvider, IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly HttpClient _clashClient;
    private readonly object _lock = new();

    private long _sessionDownloaded;
    private long _sessionUploaded;
    private DateTime _lastSampleTime = DateTime.UtcNow;

    private CancellationTokenSource? _singBoxStreamCts;
    private Task? _singBoxStreamTask;
    private int _singBoxClashPort = 9090;
    private double _singBoxDownSpeed;
    private double _singBoxUpSpeed;
    private DateTime _singBoxLastSeen = DateTime.MinValue;
    private DateTime _lastXrayFailureTime = DateTime.MinValue;
    private static string? _cachedXrayBinary;

    private long _lastTunBytesDown;
    private long _lastTunBytesUp;
    private DateTime _lastTunSample = DateTime.MinValue;

    public TrafficTelemetryProvider(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromMilliseconds(1500)
        })
        {
            Timeout = TimeSpan.FromMilliseconds(2000)
        };

        _clashClient = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(2)
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    private void EnsureSingBoxStreaming(int clashPort)
    {
        lock (_lock)
        {
            if (_singBoxStreamTask != null && !_singBoxStreamTask.IsCompleted && _singBoxClashPort == clashPort)
            {
                return;
            }

            _singBoxClashPort = clashPort;
            _singBoxStreamCts?.Cancel();
            _singBoxStreamCts?.Dispose();
            _singBoxStreamCts = new CancellationTokenSource();
            var ct = _singBoxStreamCts.Token;

            _singBoxStreamTask = Task.Run(() => RunSingBoxStreamLoopAsync(clashPort, ct), ct);
        }
    }

    private async Task RunSingBoxStreamLoopAsync(int clashPort, CancellationToken ct)
    {
        var url = $"http://127.0.0.1:{clashPort}/traffic";
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                using var resp = await _clashClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(stream);

                    while (!ct.IsCancellationRequested)
                    {
                        var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(line)) continue;

                        try
                        {
                            var json = JsonNode.Parse(line);
                            if (json != null)
                            {
                                var up = json["up"]?.GetValue<double>() ?? 0;
                                var down = json["down"]?.GetValue<double>() ?? 0;

                                lock (_lock)
                                {
                                    _singBoxDownSpeed = down;
                                    _singBoxUpSpeed = up;
                                    _sessionDownloaded += (long)down;
                                    _sessionUploaded += (long)up;
                                    _singBoxLastSeen = DateTime.UtcNow;
                                }
                            }
                        }
                        catch
                        {
                            // Ignore partial JSON framing glitches
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // sing-box Clash API not ready or disconnected
                lock (_lock)
                {
                    _singBoxDownSpeed = 0;
                    _singBoxUpSpeed = 0;
                }

                try
                {
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    public async Task<TrafficSnapshot> GetLiveTrafficSnapshotAsync(
        string? coreId,
        int localHttpPort,
        int localSocksPort,
        string? binaryPath = null,
        CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var dt = Math.Max(0.1, (now - _lastSampleTime).TotalSeconds);

        if (string.IsNullOrWhiteSpace(coreId) || (localHttpPort <= 0 && localSocksPort <= 0))
        {
            _lastSampleTime = now;
            return new TrafficSnapshot(
                _sessionDownloaded,
                _sessionUploaded,
                DownlinkBytesPerSec: 0,
                UplinkBytesPerSec: 0,
                IsSupported: false);
        }

        // 1. Try sing-box Clash API (dynamic port localHttpPort + 3, or 9090 fallback) if core is sing-box
        if (string.Equals(coreId, "sing-box", StringComparison.OrdinalIgnoreCase))
        {
            var clashPort = localHttpPort > 0 && localHttpPort != 17480 ? localHttpPort + 3 : 9090;
            EnsureSingBoxStreaming(clashPort);

            bool isAlive;
            double down, up;
            long sessDown, sessUp;
            lock (_lock)
            {
                isAlive = (DateTime.UtcNow - _singBoxLastSeen) < TimeSpan.FromSeconds(3.5);
                down = isAlive ? _singBoxDownSpeed : 0;
                up = isAlive ? _singBoxUpSpeed : 0;
                sessDown = _sessionDownloaded;
                sessUp = _sessionUploaded;
                if (isAlive) _lastSampleTime = now;
            }

            if (isAlive)
            {
                return new TrafficSnapshot(sessDown, sessUp, down, up, IsSupported: true);
            }
            // If Clash API isn't reachable yet, fall through to Wintun interface counter fallback
        }

        // 2. Try Xray Stats API (dokodemo-door on localHttpPort + 2) if core is Xray
        if (string.Equals(coreId, "xray", StringComparison.OrdinalIgnoreCase))
        {
            if (DateTime.UtcNow - _lastXrayFailureTime < TimeSpan.FromSeconds(5))
            {
                // Backoff when Xray stats API is not responding or errored recently
                _lastSampleTime = now;
                return new TrafficSnapshot(_sessionDownloaded, _sessionUploaded, 0, 0, IsSupported: true);
            }

            var exe = binaryPath;
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            {
                exe = GetOrFindXrayBinary();
            }

            if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
            {
                try
                {
                    var apiPort = localHttpPort + 2;
                    var psi = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = $"api statsquery --server=127.0.0.1:{apiPort} -reset -t 1",
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };

                    using var proc = new Process { StartInfo = psi };
                    proc.Start();

                    string? output = null;
                    try
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2500));
                        output = await proc.StandardOutput.ReadToEndAsync(cts.Token);
                        await proc.WaitForExitAsync(cts.Token);
                    }
                    finally
                    {
                        if (!proc.HasExited)
                        {
                            try { proc.Kill(entireProcessTree: true); } catch { }
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(output))
                    {
                        var json = JsonNode.Parse(output);
                        var statArray = json?["stat"]?.AsArray();
                        if (statArray != null)
                        {
                            long deltaDown = 0;
                            long deltaUp = 0;

                            foreach (var item in statArray)
                            {
                                var name = item?["name"]?.GetValue<string>() ?? string.Empty;
                                var val = item?["value"]?.GetValue<long>() ?? 0;
                                if (val <= 0) continue;

                                if (name.EndsWith("traffic>>>downlink", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (name.Contains("inbound>>>http-in") || name.Contains("inbound>>>socks-in"))
                                    {
                                        deltaDown += val;
                                    }
                                }
                                else if (name.EndsWith("traffic>>>uplink", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (name.Contains("inbound>>>http-in") || name.Contains("inbound>>>socks-in"))
                                    {
                                        deltaUp += val;
                                    }
                                }
                            }

                            // Fallback to non-api outbounds/inbounds if specific tag was bypassed
                            if (deltaDown == 0 && deltaUp == 0)
                            {
                                foreach (var item in statArray)
                                {
                                    var name = item?["name"]?.GetValue<string>() ?? string.Empty;
                                    var val = item?["value"]?.GetValue<long>() ?? 0;
                                    if (val <= 0 || name.Contains("api")) continue;

                                    if (name.EndsWith("downlink", StringComparison.OrdinalIgnoreCase))
                                        deltaDown += val;
                                    else if (name.EndsWith("uplink", StringComparison.OrdinalIgnoreCase))
                                        deltaUp += val;
                                }
                            }

                            lock (_lock)
                            {
                                var actualDt = Math.Max(0.1, (DateTime.UtcNow - _lastSampleTime).TotalSeconds);
                                var downSpeed = deltaDown / actualDt;
                                var upSpeed = deltaUp / actualDt;

                                _sessionDownloaded += deltaDown;
                                _sessionUploaded += deltaUp;
                                _lastSampleTime = DateTime.UtcNow;

                                return new TrafficSnapshot(
                                    _sessionDownloaded,
                                    _sessionUploaded,
                                    downSpeed,
                                    upSpeed,
                                    IsSupported: true);
                            }
                        }
                    }
                }
                catch
                {
                    _lastXrayFailureTime = DateTime.UtcNow;
                    // Fallthrough to non-blocking fallback
                }
            }
        }

        // 3. Fallback: Measure via Network Interface (TUN / Wintun adapter) if available, or return accumulated totals
        var (tunDown, tunUp) = TryGetNetworkInterfaceSpeed(now);
        _lastSampleTime = now;
        return new TrafficSnapshot(
            _sessionDownloaded,
            _sessionUploaded,
            DownlinkBytesPerSec: tunDown,
            UplinkBytesPerSec: tunUp,
            IsSupported: true);
    }

    private (double downSpeed, double upSpeed) TryGetNetworkInterfaceSpeed(DateTime now)
    {
        try
        {
            var interfaces = NetworkInterface.GetAllNetworkInterfaces();
            var tun = interfaces.FirstOrDefault(i =>
                i.OperationalStatus == OperationalStatus.Up &&
                (i.Name.Contains("wintun", StringComparison.OrdinalIgnoreCase) ||
                 i.Description.Contains("wintun", StringComparison.OrdinalIgnoreCase) ||
                 i.Description.Contains("sing-box", StringComparison.OrdinalIgnoreCase)));

            if (tun != null)
            {
                var stats = tun.GetIPStatistics();
                var down = stats.BytesReceived;
                var up = stats.BytesSent;

                lock (_lock)
                {
                    if (_lastTunSample != DateTime.MinValue)
                    {
                        var dt = Math.Max(0.1, (now - _lastTunSample).TotalSeconds);
                        var deltaDown = Math.Max(0, down - _lastTunBytesDown);
                        var deltaUp = Math.Max(0, up - _lastTunBytesUp);

                        _lastTunBytesDown = down;
                        _lastTunBytesUp = up;
                        _lastTunSample = now;

                        if (deltaDown > 0 || deltaUp > 0)
                        {
                            _sessionDownloaded += deltaDown;
                            _sessionUploaded += deltaUp;
                            return (deltaDown / dt, deltaUp / dt);
                        }
                    }
                    else
                    {
                        _lastTunBytesDown = down;
                        _lastTunBytesUp = up;
                        _lastTunSample = now;
                    }
                }
            }
        }
        catch { }
        return (0, 0);
    }

    public void ResetSession()
    {
        lock (_lock)
        {
            try { _singBoxStreamCts?.Cancel(); } catch { }
            _singBoxStreamCts?.Dispose();
            _singBoxStreamCts = null;
            _singBoxStreamTask = null;

            _sessionDownloaded = 0;
            _sessionUploaded = 0;
            _singBoxDownSpeed = 0;
            _singBoxUpSpeed = 0;
            _singBoxLastSeen = DateTime.MinValue;
            _lastSampleTime = DateTime.UtcNow;
            _lastTunSample = DateTime.MinValue;
            _lastTunBytesDown = 0;
            _lastTunBytesUp = 0;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            try { _singBoxStreamCts?.Cancel(); } catch { }
            _singBoxStreamCts = null;
        }
        _clashClient.Dispose();
        _httpClient.Dispose();
    }

    private static string? GetOrFindXrayBinary()
    {
        if (_cachedXrayBinary != null && File.Exists(_cachedXrayBinary))
        {
            return _cachedXrayBinary;
        }

        _cachedXrayBinary = FindXrayBinary();
        return _cachedXrayBinary;
    }

    private static string? FindXrayBinary()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "runtime", "cores", "xray"),
            Path.Combine(Directory.GetCurrentDirectory(), "runtime", "cores", "xray"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GXBRIEL_VPN", "cores", "xray")
        };

        foreach (var dir in candidates)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                var exe = Directory.GetFiles(dir, "xray.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (!string.IsNullOrEmpty(exe)) return exe;
            }
            catch { }
        }

        return null;
    }
}
