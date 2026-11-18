using System.IO.Compression;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.CoreAdapters.PackageManager;
using GXBRIEL.VPN.CoreAdapters.Registry;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Infrastructure.Database;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class CorePackageManagerLifecycleTests
{
    private readonly CoreRegistry _registry;
    private readonly CoreAssetResolver _assetResolver;

    public CorePackageManagerLifecycleTests()
    {
        _registry = new CoreRegistry();
        _assetResolver = new CoreAssetResolver();
    }

    [Fact]
    public void CoreAssetResolver_Resolves_All13Cores_For_WindowsX64()
    {
        var definitions = _registry.GetAllDefinitions();
        definitions.Should().HaveCount(13);

        foreach (var def in definitions)
        {
            var release = CreateSyntheticRelease(def, "1.0.0");
            var asset = _assetResolver.ResolveAsset(def, release, TargetOsPlatform.Windows, TargetCpuArchitecture.X64);
            asset.Should().NotBeNull($"Asset resolution should succeed for core {def.CoreId} on Windows x64");
            asset!.Name.Should().NotContain("sha256").And.NotContain("Source code");
        }
    }

    [Fact]
    public void CoreAssetResolver_Resolves_SupportedCores_For_WindowsArm64()
    {
        var definitions = _registry.GetAllDefinitions();
        foreach (var def in definitions)
        {
            var release = CreateSyntheticRelease(def, "1.0.0");
            var asset = _assetResolver.ResolveAsset(def, release, TargetOsPlatform.Windows, TargetCpuArchitecture.Arm64);
            if (asset != null)
            {
                asset.Name.ToLowerInvariant().Should().Match(n => n.Contains("arm64") || n.Contains("aarch64"));
            }
        }
    }

    [Fact]
    public async Task CandidatePromotion_SwapsCurrentToKnownGood_AndSetsNewCurrent()
    {
        var tempDir = CreateTempDirectory();
        var bootstrap = new DatabaseBootstrap(Path.Combine(tempDir, "test.db"));
        await bootstrap.InitializeAsync();
        var repo = new SqliteCorePackageRepository(bootstrap);

        var releaseProvider = new MockReleaseProvider();
        var pkgManager = new CorePackageManager(
            tempDir,
            _registry,
            releaseProvider,
            _assetResolver,
            new HttpClient());

        await pkgManager.InitializeAsync();

        // 1. Setup existing v1.0.0 as current
        var xrayDef = _registry.GetDefinition("xray")!;
        var coreDir = Path.Combine(tempDir, "xray");
        var v1Dir = Path.Combine(coreDir, "versions", "1.0.0");
        Directory.CreateDirectory(v1Dir);
        var v1Exe = Path.Combine(v1Dir, "xray.exe");
        File.WriteAllText(v1Exe, "xray v1.0.0");

        var meta = new CorePackageMetadata
        {
            CoreId = "xray",
            DisplayName = "Xray Core",
            State = CoreInstallState.Current,
            CurrentVersion = "1.0.0",
            CurrentExecutablePath = v1Exe,
            CurrentExecutableSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(v1Exe))),
            InstalledVersions = ["1.0.0"]
        };
        File.WriteAllText(Path.Combine(coreDir, "current.json"), JsonSerializer.Serialize(meta));

        // 2. Prepare candidate v1.1.0 in staging
        var stagingDir = Path.Combine(coreDir, "staging", "1.1.0");
        Directory.CreateDirectory(stagingDir);
        var v2Exe = Path.Combine(stagingDir, "xray.exe");
        File.WriteAllText(v2Exe, "xray v1.1.0");

        meta.CandidateVersion = "1.1.0";
        meta.CandidateExecutablePath = v2Exe;
        meta.CandidateExecutableSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(v2Exe)));
        meta.State = CoreInstallState.Candidate;
        File.WriteAllText(Path.Combine(coreDir, "current.json"), JsonSerializer.Serialize(meta));

        // 3. Promote candidate
        var promoted = await pkgManager.PromoteCandidateAsync("xray");
        promoted.Should().BeTrue();

        var updated = await pkgManager.GetPackageMetadataAsync("xray");
        updated.Should().NotBeNull();
        updated!.CurrentVersion.Should().Be("1.1.0");
        updated.KnownGoodVersion.Should().Be("1.0.0");
        updated.KnownGoodExecutablePath.Should().Be(v1Exe);
        updated.CandidateVersion.Should().BeNull();
        updated.CandidateExecutablePath.Should().BeNull();
        updated.State.Should().Be(CoreInstallState.Current);
        updated.CurrentExecutablePath.Should().Contain(Path.Combine("xray", "versions", "1.1.0"));
        updated.CurrentExecutablePath.Should().NotContain(Path.Combine("xray", "staging", "1.1.0"));
        File.Exists(v2Exe).Should().BeFalse("promotion must move the candidate out of staging");
    }

    [Fact]
    public async Task Rollback_RestoresKnownGoodVersion_WhenCurrentFails()
    {
        var tempDir = CreateTempDirectory();
        var releaseProvider = new MockReleaseProvider();
        var pkgManager = new CorePackageManager(
            tempDir,
            _registry,
            releaseProvider,
            _assetResolver,
            new HttpClient());

        var coreDir = Path.Combine(tempDir, "xray");
        var v1Dir = Path.Combine(coreDir, "versions", "1.0.0");
        var v2Dir = Path.Combine(coreDir, "versions", "2.0.0");
        Directory.CreateDirectory(v1Dir);
        Directory.CreateDirectory(v2Dir);

        var v1Exe = Path.Combine(v1Dir, "xray.exe");
        var v2Exe = Path.Combine(v2Dir, "xray.exe");
        File.WriteAllText(v1Exe, "xray 1.0.0");
        File.WriteAllText(v2Exe, "xray 2.0.0 broken");

        var meta = new CorePackageMetadata
        {
            CoreId = "xray",
            DisplayName = "Xray Core",
            State = CoreInstallState.Current,
            CurrentVersion = "2.0.0",
            CurrentExecutablePath = v2Exe,
            KnownGoodVersion = "1.0.0",
            KnownGoodExecutablePath = v1Exe,
            InstalledVersions = ["1.0.0", "2.0.0"]
        };
        Directory.CreateDirectory(coreDir);
        File.WriteAllText(Path.Combine(coreDir, "current.json"), JsonSerializer.Serialize(meta));

        // Trigger rollback
        var rolledBack = await pkgManager.RollbackAsync("xray");
        rolledBack.Should().BeTrue();

        var updated = await pkgManager.GetPackageMetadataAsync("xray");
        updated!.CurrentVersion.Should().Be("1.0.0");
        updated.CurrentExecutablePath.Should().Be(v1Exe);
        updated.State.Should().Be(CoreInstallState.Current);
    }

    [Fact]
    public async Task PinVersion_PreventsCandidateDownload()
    {
        var tempDir = CreateTempDirectory();
        var releaseProvider = new MockReleaseProvider();
        var pkgManager = new CorePackageManager(
            tempDir,
            _registry,
            releaseProvider,
            _assetResolver,
            new HttpClient());

        var coreDir = Path.Combine(tempDir, "sing-box");
        Directory.CreateDirectory(coreDir);

        var meta = new CorePackageMetadata
        {
            CoreId = "sing-box",
            DisplayName = "sing-box",
            State = CoreInstallState.Current,
            CurrentVersion = "1.9.0",
            InstalledVersions = ["1.9.0"]
        };
        File.WriteAllText(Path.Combine(coreDir, "current.json"), JsonSerializer.Serialize(meta));

        // Pin to 1.9.0
        var pinned = await pkgManager.PinVersionAsync("sing-box", "1.9.0");
        pinned.Should().BeTrue();

        // Attempt download
        var result = await pkgManager.DownloadCandidateAsync("sing-box");
        result.Should().NotBeNull();
        result!.State.Should().Be(CoreInstallState.Pinned);
        result.IsPinned.Should().BeTrue();
    }

    [Fact]
    public async Task ResourcePackageManager_Stages_Validates_Activates_And_RollsBack()
    {
        var tempDir = CreateTempDirectory();
        var bootstrap = new DatabaseBootstrap(Path.Combine(tempDir, "test.db"));
        await bootstrap.InitializeAsync();
        var repo = new SqliteCorePackageRepository(bootstrap);

        var resManager = new ResourcePackageManager(tempDir, repo);
        await File.WriteAllBytesAsync(Path.Combine(tempDir, "geoip.dat"), Enumerable.Range(0, 2048).Select(i => (byte)(i % 255)).ToArray());

        // 1. Initial listing
        var packages = await resManager.GetPackagesAsync();
        packages.Should().NotBeEmpty();

        // 2. Stage candidate
        var staged = await resManager.StageCandidateAsync("geoip.dat");
        staged.Should().NotBeNull();
        staged!.State.Should().Be(CoreInstallState.Downloaded);

        // 3. Validate candidate
        var isValid = await resManager.ValidateCandidateAsync("geoip.dat");
        isValid.Should().BeTrue();

        // 4. Activate candidate
        var activated = await resManager.ActivateAsync("geoip.dat");
        activated.Should().BeTrue();

        File.Exists(Path.Combine(tempDir, "geoip.dat")).Should().BeTrue();

        // 5. Rollback
        var rollback = await resManager.RollbackAsync("geoip.dat");
        var packagesAfter = await resManager.GetPackagesAsync();
        packagesAfter.First(p => p.Id == "geoip.dat").State.Should().Be(CoreInstallState.Current);
    }

    [Fact]
    public async Task ResourcePackageManager_DoesNotInventPlaceholderCandidate()
    {
        var tempDir = CreateTempDirectory();
        var resManager = new ResourcePackageManager(tempDir);

        var staged = await resManager.StageCandidateAsync("geoip.dat");

        staged.Should().BeNull();
        File.Exists(Path.Combine(tempDir, "staging", "geoip.dat")).Should().BeFalse();
    }

    private static CoreReleaseInfo CreateSyntheticRelease(CoreDefinition def, string version)
    {
        return new CoreReleaseInfo
        {
            TagName = $"v{version}",
            Version = version,
            Name = $"{def.DisplayName} {version}",
            Assets =
            [
                new() { Name = $"{def.CoreId}-v{version}-windows-amd64.zip", DownloadUrl = "https://example/x64" },
                new() { Name = $"{def.CoreId}-v{version}-windows-arm64.zip", DownloadUrl = "https://example/arm64" },
                new() { Name = $"{def.CoreId}-v{version}-windows-x86_64.zip", DownloadUrl = "https://example/x86_64" },
                new() { Name = $"{def.CoreId}_{version}_windows_x86_64.zip", DownloadUrl = "https://example/alt" },
                new() { Name = $"{def.CoreId}-v{version}.zip.sha256", DownloadUrl = "https://example/sha" },
                new() { Name = "Source code.zip", DownloadUrl = "https://example/src" }
            ]
        };
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "gxbriel-pkg-lifecycle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class MockReleaseProvider : ICoreReleaseProvider
    {
        public ReleaseProviderType ProviderType => ReleaseProviderType.GitHub;

        public Task<CoreReleaseInfo?> GetLatestReleaseAsync(CoreDefinition definition, bool includePrereleases = false, CancellationToken ct = default)
        {
            return Task.FromResult<CoreReleaseInfo?>(CreateSyntheticRelease(definition, "2.0.0"));
        }

        public Task<IReadOnlyList<CoreReleaseInfo>> GetReleasesAsync(CoreDefinition definition, int maxCount = 10, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<CoreReleaseInfo>>([CreateSyntheticRelease(definition, "2.0.0")]);
        }
    }
}
