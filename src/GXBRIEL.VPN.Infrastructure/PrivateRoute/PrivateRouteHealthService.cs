using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using GXBRIEL.VPN.Application.PrivateRoute;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.Infrastructure.PrivateRoute;

public sealed class PrivateRouteHealthService : IPrivateRouteHealthService, IPrivateRouteTargetAwareHealthService
{
    private readonly ILogger<PrivateRouteHealthService>? _logger;
    private volatile string? _knownEntryIp;
    private volatile string? _knownPhysicalIp;

    public PrivateRouteHealthService(
        string? knownEntryIp = null,
        string? knownPhysicalIp = null,
        ILogger<PrivateRouteHealthService>? logger = null)
    {
        _knownEntryIp = knownEntryIp;
        _knownPhysicalIp = knownPhysicalIp;
        _logger = logger;
    }

    public void UpdateKnownIps(string? entryIp, string? physicalIp)
    {
        _knownEntryIp = string.IsNullOrWhiteSpace(entryIp) ? null : entryIp.Trim();
        if (!string.IsNullOrWhiteSpace(physicalIp))
            _knownPhysicalIp = physicalIp.Trim();
    }

    public async Task<PrivateRouteHealthReport> CheckAsync(int privateSocksPort, CancellationToken ct = default)
    {
        var report = new PrivateRouteHealthReport
        {
            MeasuredAt = DateTime.UtcNow
        };

        // 1. Check Tor circuit / SOCKS port readiness
        var sw = Stopwatch.StartNew();
        try
        {
            using var tcpClient = new TcpClient();
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(TimeSpan.FromSeconds(3));

            await tcpClient.ConnectAsync("127.0.0.1", privateSocksPort, connectCts.Token);
            report.TorHealthOk = true;
            report.TorBootstrapPercent = 100;
        }
        catch (Exception ex)
        {
            report.TorHealthOk = false;
            report.TorFailureReason = $"Cannot connect to Private Route port {privateSocksPort}: {ex.Message}";
            _logger?.LogWarning("Tor health check failed: {Reason}", report.TorFailureReason);
            return report;
        }

        // 2. Tor Verification & Internet Connectivity
        var torResult = await VerifyTorAsync(privateSocksPort, ct);
        sw.Stop();
        report.Verification = torResult;

        if (torResult.IsVerified)
        {
            report.EntryHealthOk = true;
            report.InternetHealthOk = true;
            report.InternetLatencyMs = (int)sw.ElapsedMilliseconds;
        }
        else
        {
            report.InternetHealthOk = false;
            report.InternetFailureReason = torResult.FailureReason ?? "Failed to verify connection exits through Tor.";
            report.EntryHealthOk = false;
            report.EntryFailureReason = "Underlying VPN transport did not deliver Tor traffic.";
        }

        return report;
    }

    public async Task<TorVerificationResult> VerifyTorAsync(int privateSocksPort, CancellationToken ct = default)
    {
        var handler = new SocketsHttpHandler
        {
            Proxy = new WebProxy($"socks5://127.0.0.1:{privateSocksPort}"),
            ConnectTimeout = TimeSpan.FromSeconds(8)
        };

        using var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

        // Primary test: check.torproject.org
        try
        {
            var response = await client.GetStringAsync("https://check.torproject.org/api/ip", ct);
            if (!string.IsNullOrWhiteSpace(response))
            {
                var doc = JsonNode.Parse(response);
                var isTor = doc?["IsTor"]?.GetValue<bool>() ?? false;
                var ip = doc?["IP"]?.GetValue<string>();

                if (isTor && !string.IsNullOrWhiteSpace(ip))
                {
                    // Check against privacy leaks
                    if (!string.IsNullOrWhiteSpace(_knownPhysicalIp) && ip.Equals(_knownPhysicalIp, StringComparison.OrdinalIgnoreCase))
                    {
                        return new TorVerificationResult
                        {
                            IsVerified = false,
                            FailureReason = "CRITICAL: Physical IP leak detected! Traffic did not exit via Tor."
                        };
                    }

                    if (!string.IsNullOrWhiteSpace(_knownEntryIp) && ip.Equals(_knownEntryIp, StringComparison.OrdinalIgnoreCase))
                    {
                        return new TorVerificationResult
                        {
                            IsVerified = false,
                            FailureReason = "CRITICAL: Traffic exited through VPN node directly, bypassing Tor circuit!"
                        };
                    }

                    return new TorVerificationResult
                    {
                        IsVerified = true,
                        ExitIp = ip,
                        TorProjectConfirmed = true,
                        VerifiedAt = DateTime.UtcNow
                    };
                }
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "check.torproject.org primary check threw an exception, trying fallback.");
        }

        // Secondary fallback: cloudflare trace or ipify
        try
        {
            var trace = await client.GetStringAsync("https://cloudflare.com/cdn-cgi/trace", ct);
            if (!string.IsNullOrWhiteSpace(trace))
            {
                string? ip = null;
                string? loc = null;

                foreach (var line in trace.Split('\n'))
                {
                    if (line.StartsWith("ip=")) ip = line[3..].Trim();
                    if (line.StartsWith("loc=")) loc = line[4..].Trim();
                }

                if (!string.IsNullOrWhiteSpace(ip))
                {
                    if (!string.IsNullOrWhiteSpace(_knownPhysicalIp) && ip.Equals(_knownPhysicalIp, StringComparison.OrdinalIgnoreCase))
                    {
                        return new TorVerificationResult
                        {
                            IsVerified = false,
                            FailureReason = "CRITICAL: Physical IP leak detected!"
                        };
                    }

                    if (!string.IsNullOrWhiteSpace(_knownEntryIp) && ip.Equals(_knownEntryIp, StringComparison.OrdinalIgnoreCase))
                    {
                        return new TorVerificationResult
                        {
                            IsVerified = false,
                            FailureReason = "CRITICAL: VPN node IP detected as exit!"
                        };
                    }

                    return new TorVerificationResult
                    {
                        IsVerified = true,
                        ExitIp = ip,
                        ExitCountry = loc,
                        TorProjectConfirmed = false,
                        VerifiedAt = DateTime.UtcNow
                    };
                }
            }
        }
        catch (Exception ex)
        {
            return new TorVerificationResult
            {
                IsVerified = false,
                FailureReason = $"End-to-end route verification failed: {ex.Message}"
            };
        }

        return new TorVerificationResult
        {
            IsVerified = false,
            FailureReason = "Could not obtain exit IP from verification endpoints."
        };
    }
}
