using System.Diagnostics;
using System.Net.NetworkInformation;
using GXBRIEL.VPN.Application.Contracts;

namespace GXBRIEL.VPN.Infrastructure.Health;

public sealed class BaselineNetworkChecker : IBaselineNetworkChecker
{
    private static readonly HttpClient DirectClient = new(new SocketsHttpHandler
    {
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(2.5)
    })
    {
        Timeout = TimeSpan.FromSeconds(3.0)
    };

    private static readonly string[] BaselineUrls =
    [
        "https://ya.ru",
        "https://yandex.ru/generate_204",
        "http://www.msftconnecttest.com/connecttest.txt",
        "https://www.gstatic.com/generate_204",
        "https://cp.cloudflare.com/generate_204"
    ];

    public Task<bool> IsNetworkAvailableAsync(CancellationToken ct = default)
    {
        return Task.FromResult(NetworkInterface.GetIsNetworkAvailable());
    }

    public async Task<(bool IsOk, int LatencyMs, string? Error)> ProbeBaselineAsync(CancellationToken ct = default)
    {
        if (!NetworkInterface.GetIsNetworkAvailable())
        {
            return (false, -1, "No active network interface is available on the local machine.");
        }

        foreach (var url in BaselineUrls)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                using var response = await DirectClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                sw.Stop();

                if ((int)response.StatusCode is 200 or 204)
                {
                    return (true, (int)sw.ElapsedMilliseconds, null);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Try next fallback baseline URL
                Debug.WriteLine($"Baseline probe failed for {url}: {ex.Message}");
            }
        }

        return (false, -1, "Baseline connectivity probe failed to reach all neutral test endpoints.");
    }
}
