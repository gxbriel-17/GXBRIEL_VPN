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

    public async Task<bool> IsNetworkAvailableAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var (isOk, _, _) = await ProbeBaselineAsync(ct).ConfigureAwait(false);
        return isOk;
    }

    public async Task<(bool IsOk, int LatencyMs, string? Error)> ProbeBaselineAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!NetworkInterface.GetIsNetworkAvailable())
        {
            return (false, -1, "No active network interface is available on the local machine.");
        }

        using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = BaselineUrls.Select(ProbeAsync).ToList();
        while (pending.Count > 0)
        {
            var completed = await Task.WhenAny(pending).ConfigureAwait(false);
            pending.Remove(completed);
            var result = await completed.ConfigureAwait(false);
            if (result.IsOk)
            {
                probeCts.Cancel();
                return result;
            }
        }

        return (false, -1, "Baseline connectivity probe failed to reach all neutral test endpoints.");

        async Task<(bool IsOk, int LatencyMs, string? Error)> ProbeAsync(string url)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                using var response = await DirectClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, probeCts.Token).ConfigureAwait(false);
                sw.Stop();
                return ((int)response.StatusCode is >= 200 and < 300, (int)sw.ElapsedMilliseconds,
                    response.IsSuccessStatusCode ? null : $"Baseline endpoint returned HTTP {(int)response.StatusCode}.");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Debug.WriteLine($"Baseline probe failed for {url}: {ex.Message}");
                return (false, -1, "Baseline connectivity probe failed.");
            }
        }
    }
}
