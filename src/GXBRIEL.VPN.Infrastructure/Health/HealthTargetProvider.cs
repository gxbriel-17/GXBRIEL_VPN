using GXBRIEL.VPN.Application.Contracts;

namespace GXBRIEL.VPN.Infrastructure.Health;

public sealed class HealthTargetProvider : IHealthTargetProvider
{
    private static readonly List<HealthTarget> DefaultTargets =
    [
        new HealthTarget
        {
            Id = "google_204",
            Name = "Google 204",
            Url = "https://www.google.com/generate_204",
            ExpectedStatusCode = 204,
            TimeoutMs = 8000
        },
        new HealthTarget
        {
            Id = "cloudflare_204",
            Name = "Cloudflare 204",
            Url = "http://cp.cloudflare.com/generate_204",
            ExpectedStatusCode = 204,
            TimeoutMs = 8000
        },
        new HealthTarget
        {
            Id = "google_http_204",
            Name = "Google HTTP 204",
            Url = "http://www.google.com/generate_204",
            ExpectedStatusCode = 204,
            TimeoutMs = 8000
        },
        new HealthTarget
        {
            Id = "msft_connect",
            Name = "Microsoft Connect",
            Url = "http://www.msftconnecttest.com/connecttest.txt",
            ExpectedStatusCode = 200,
            TimeoutMs = 8000
        },
        new HealthTarget
        {
            Id = "cloudflare_204",
            Name = "Cloudflare 204",
            Url = "https://cp.cloudflare.com/generate_204",
            ExpectedStatusCode = 204,
            TimeoutMs = 8000
        }
    ];

    public IReadOnlyList<HealthTarget> GetTargets() => DefaultTargets;

    public HealthTarget GetPrimaryTarget() => DefaultTargets[0];
}
