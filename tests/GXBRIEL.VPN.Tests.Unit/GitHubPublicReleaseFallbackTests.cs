using System.Net;
using GXBRIEL.VPN.CoreAdapters.PackageManager;
using GXBRIEL.VPN.CoreAdapters.Registry;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class GitHubPublicReleaseFallbackTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task RateLimitOrInvalidJsonUsesOfficialSameTagAssetsAndChecksum(int failure)
    {
        var provider = new GitHubReleaseProvider(new HttpClient(new Handler(failure)));
        var release = await provider.GetLatestReleaseAsync(new CoreRegistry().GetDefinition("v2fly")!);
        Assert.NotNull(release);
        Assert.Equal("1.2.3", release.Version);
        Assert.Equal(2, release.Assets.Count);
        Assert.Contains(release.Assets, a => a.Name.EndsWith(".dgst") && a.IsChecksumAsset);
        Assert.Equal(new string('a', 64), Assert.Single(release.Assets, a => a.Name == "v2ray-windows-64.zip").Sha256);
        Assert.All(release.Assets, a => Assert.StartsWith("https://github.com/v2fly/v2ray-core/releases/download/v1.2.3/", a.DownloadUrl));
    }

    private sealed class Handler(int failure) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.Host == "api.github.com")
            {
                if (failure == 5) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        [{"tag_name":"v1.2.3","name":"v1.2.3","prerelease":false,"draft":false,"assets":[
                          {"name":"v2ray-windows-64.zip","browser_download_url":"https://github.com/v2fly/v2ray-core/releases/download/v1.2.3/v2ray-windows-64.zip"},
                          {"name":"v2ray-windows-64.zip.dgst","browser_download_url":"https://github.com/v2fly/v2ray-core/releases/download/v1.2.3/v2ray-windows-64.zip.dgst"}
                        ]}]
                        """)
                });
                if (failure == 3) throw new HttpRequestException("API connection unavailable");
                if (failure == 4) throw new TaskCanceledException("API request timed out");
                return Task.FromResult(failure == 1
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>Temporary upstream error</html>") }
                    : new HttpResponseMessage(failure == 2 ? HttpStatusCode.BadGateway : HttpStatusCode.Forbidden));
            }
            if (request.RequestUri.AbsolutePath.EndsWith("/latest")) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { RequestMessage = new(HttpMethod.Get, "https://github.com/v2fly/v2ray-core/releases/tag/v1.2.3") });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"""
                    <li><a href="/v2fly/v2ray-core/releases/download/v1.2.3/v2ray-windows-64.zip">zip</a><span>sha256:{new string('a', 64)}</span></li>
                    <li><a href="/v2fly/v2ray-core/releases/download/v1.2.3/v2ray-windows-64.zip.dgst">digest</a></li>
                    <a href="/v2fly/v2ray-core/releases/download/v9/other.exe">other tag</a>
                    <a href="https://example.invalid/other.exe">external</a>
                    """)
            });
        }
    }
}
