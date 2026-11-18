using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.CoreAdapters.Adapters;
using GXBRIEL.VPN.CoreAdapters.PackageManager;
using GXBRIEL.VPN.CoreAdapters.Registry;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class CorePackageRecoveryTests : IDisposable
{
    private static string SourceLocation([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "gxbriel-core-recovery-" + Guid.NewGuid().ToString("N"));
    private readonly CoreRegistry _registry = new();
    private readonly Provider _provider = new();
    private readonly Handler _handler = new();
    private readonly CorePackageManager _manager;

    public CorePackageRecoveryTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "xray"));
        _registry.RegisterAdapter(new XrayCoreAdapter());
        _manager = new CorePackageManager(_root, _registry, _provider, new Resolver(), new HttpClient(_handler));
    }

    [Fact]
    public async Task BadArchiveHashCannotReplaceExistingCore()
    {
        var old = await SeedCurrent("current", "old executable");
        Configure(Zip(Encoding.UTF8.GetBytes("not executable")));
        _provider.Release.Assets[0].Sha256 = new string('0', 64);
        var candidate = await _manager.DownloadCandidateAsync("xray");
        Assert.Equal(CoreInstallState.CandidateInvalid, candidate!.State);
        Assert.Equal(old.CurrentExecutablePath, candidate.CurrentExecutablePath);
        Assert.Null(candidate.CandidateExecutablePath);
        Assert.Contains(candidate.Events, e => e.Message.Contains("SHA-256"));
    }

    [Fact]
    public async Task MissingDigestFailsBeforeDownloadingExecutable()
    {
        Configure(Zip([1, 2, 3]));
        _provider.Release.Assets[0].Sha256 = null;
        Assert.Equal(CoreInstallState.CandidateInvalid, (await _manager.DownloadCandidateAsync("xray"))!.State);
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task ValidArchiveHashStagesButDoesNotActivate()
    {
        Configure(Zip([1, 2, 3]));
        var meta = await _manager.DownloadCandidateAsync("xray");
        Assert.Equal(CoreInstallState.Staged, meta!.State);
        Assert.True(File.Exists(meta.CandidateExecutablePath));
        Assert.Null(meta.CurrentExecutablePath);
        Assert.False(await _manager.PromoteCandidateAsync("xray"));
    }

    [Theory]
    [InlineData("gnu")]
    [InlineData("openssl")]
    [InlineData("dgst")]
    public async Task RecognizesPublisherChecksumFormats(string format)
    {
        var payload = Zip([1, 2, 3]);
        Configure(payload);
        var asset = _provider.Release.Assets[0];
        var hash = asset.Sha256!;
        asset.Sha256 = null;
        _provider.Release.Assets.Add(new() { Name = format == "dgst" ? asset.Name + ".dgst" : "SHA256SUMS", DownloadUrl = "https://example.invalid/sums", IsChecksumAsset = true });
        _handler.Data["https://example.invalid/sums"] = Encoding.ASCII.GetBytes(format switch
        {
            "gnu" => hash + "  " + asset.Name,
            "openssl" => "SHA256 (" + asset.Name + ") = " + hash,
            _ => "SHA2-256= " + hash
        });
        Assert.Equal(CoreInstallState.Staged, (await _manager.DownloadCandidateAsync("xray"))!.State);
    }

    [Fact]
    public async Task ChecksumForDifferentFileCannotAuthenticateDownload()
    {
        Configure(Zip([1, 2, 3]));
        var hash = _provider.Release.Assets[0].Sha256;
        _provider.Release.Assets[0].Sha256 = null;
        _provider.Release.Assets.Add(new() { Name = "SHA256SUMS", DownloadUrl = "https://example.invalid/sums", IsChecksumAsset = true });
        _handler.Data["https://example.invalid/sums"] = Encoding.ASCII.GetBytes(hash + "  different.zip");
        Assert.Equal(CoreInstallState.CandidateInvalid, (await _manager.DownloadCandidateAsync("xray"))!.State);
        Assert.DoesNotContain("https://example.invalid/core", _handler.Requests);
    }

    [Fact]
    public async Task RequestedUnavailableVersionNeverFallsBackToLatest()
    {
        Configure(Zip([1, 2, 3]));
        Assert.False(await _manager.InstallOrUpdateAsync("xray", "99.99.99"));
        Assert.Empty(_handler.Requests);
        Assert.Equal(0, _provider.LatestCalls);
    }

    [Fact]
    public async Task MissingPinnedCoreIsDownloadedAndValidatedWithoutUnpinning()
    {
        Configure(Zip(await File.ReadAllBytesAsync(Xray())));
        await Save(new() { CoreId = "xray", IsPinned = true, PinnedVersion = "26.7.28", CurrentVersion = "26.7.28", State = CoreInstallState.Pinned });
        Assert.True(await _manager.RepairAsync("xray"));
        var repaired = await _manager.GetPackageMetadataAsync("xray");
        Assert.True(repaired!.IsPinned);
        Assert.Equal(CoreInstallState.Pinned, repaired.State);
        Assert.NotNull(repaired.CurrentExecutableSha256);
        Assert.True(await _manager.VerifyInstallationAsync("xray"));
        Assert.Equal(0, _provider.LatestCalls);
    }

    [Fact]
    public async Task RepairOfCorruptSameVersionKeepsOldDirectoryAndValidatesNewCopy()
    {
        var meta = await SeedCurrent("26.7.28", "damaged");
        meta.CurrentExecutableSha256 = Hash(await File.ReadAllBytesAsync(Xray()));
        await Save(meta);
        Configure(Zip(await File.ReadAllBytesAsync(Xray())));
        Assert.True(await _manager.RepairAsync("xray"));
        var repaired = await _manager.GetPackageMetadataAsync("xray");
        Assert.NotEqual(meta.CurrentExecutablePath, repaired!.CurrentExecutablePath);
        Assert.Equal("damaged", await File.ReadAllTextAsync(meta.CurrentExecutablePath!));
        Assert.True(await _manager.VerifyInstallationAsync("xray"));
    }

    [Fact]
    public async Task ModifiedCandidateCannotBeActivatedAfterValidation()
    {
        Configure(Zip(await File.ReadAllBytesAsync(Xray())));
        await _manager.DownloadCandidateAsync("xray");
        Assert.True(await _manager.ValidateCandidateAsync("xray"));
        var meta = await _manager.GetPackageMetadataAsync("xray");
        await File.WriteAllTextAsync(meta!.CandidateExecutablePath!, "tampered after verification");
        Assert.False(await _manager.PromoteCandidateAsync("xray"));
        Assert.Null((await _manager.GetPackageMetadataAsync("xray"))!.CurrentExecutablePath);
    }

    [Fact]
    public async Task ExplicitVersionUsesReleaseListNotLatest()
    {
        Configure(Zip(await File.ReadAllBytesAsync(Xray())));
        Assert.True(await _manager.InstallOrUpdateAsync("xray", "v26.7.28"));
        Assert.Equal(0, _provider.LatestCalls);
    }

    [Fact]
    public async Task StableChannelDoesNotSilentlySelectPrereleaseAndDigestIsPreserved()
    {
        _handler.Data["https://example.invalid/releases"] = Encoding.UTF8.GetBytes("""
            [{"tag_name":"v1.0.0-alpha.1","prerelease":true,"assets":[{"name":"core.zip","browser_download_url":"https://example.invalid/core","digest":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}]}]
            """);
        var releases = new GitHubReleaseProvider(new HttpClient(_handler));
        var def = new CoreDefinition { Id = "test", RepositoryOwner = "test", RepositoryName = "core", ReleaseApiUrl = "https://example.invalid/releases" };
        Assert.Null(await releases.GetLatestReleaseAsync(def));
        Assert.NotNull(await releases.GetLatestReleaseAsync(def, true));
        Assert.Equal(new string('a', 64), (await releases.GetReleasesAsync(def))[0].Assets[0].Sha256);
    }

    private void Configure(byte[] zip)
    {
        _provider.Release.Assets = [new() { Name = "xray-windows-64.zip", DownloadUrl = "https://example.invalid/core", Size = zip.Length, Sha256 = Hash(zip) }];
        _handler.Data["https://example.invalid/core"] = zip;
    }

    private async Task<CorePackageMetadata> SeedCurrent(string version, string content)
    {
        var path = Path.Combine(_root, "xray", "versions", version, "xray.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content);
        var meta = new CorePackageMetadata { CoreId = "xray", State = CoreInstallState.Current, CurrentVersion = version, CurrentExecutablePath = path };
        await Save(meta);
        return meta;
    }

    private Task Save(CorePackageMetadata meta) => File.WriteAllTextAsync(Path.Combine(_root, "xray", "current.json"), JsonSerializer.Serialize(meta));
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string Xray()
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(SourceLocation())!);
        while (dir != null)
        {
            var path = Path.Combine(dir.FullName, "runtime", "cores", "xray", "versions", "26.7.28", "xray.exe");
            if (File.Exists(path)) return path;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Bundled Xray fixture not found");
    }
    private static byte[] Zip(byte[] bytes)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        { using var file = zip.CreateEntry("xray.exe", CompressionLevel.NoCompression).Open(); file.Write(bytes); }
        return stream.ToArray();
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    private sealed class Handler : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Data { get; } = new();
        public List<string> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            return Task.FromResult(Data.TryGetValue(url, out var bytes)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
    private sealed class Provider : ICoreReleaseProvider
    {
        public CoreReleaseInfo Release { get; } = new() { Version = "26.7.28", TagName = "v26.7.28" };
        public int LatestCalls { get; private set; }
        public ReleaseProviderType ProviderType => ReleaseProviderType.GitHub;
        public Task<CoreReleaseInfo?> GetLatestReleaseAsync(CoreDefinition definition, bool includePrereleases = false, CancellationToken ct = default)
        { LatestCalls++; return Task.FromResult<CoreReleaseInfo?>(Release); }
        public Task<IReadOnlyList<CoreReleaseInfo>> GetReleasesAsync(CoreDefinition definition, int maxCount = 10, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CoreReleaseInfo>>([Release]);
    }
    private sealed class Resolver : ICoreAssetResolver
    {
        public CoreReleaseAsset? ResolveAsset(CoreDefinition definition, CoreReleaseInfo release, TargetOsPlatform platform, TargetCpuArchitecture architecture) => release.Assets.FirstOrDefault(a => !a.IsChecksumAsset);
    }
}
