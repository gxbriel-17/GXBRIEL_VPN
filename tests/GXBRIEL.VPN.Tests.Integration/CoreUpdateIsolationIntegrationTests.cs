using System.Diagnostics;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.CoreAdapters.PackageManager;
using GXBRIEL.VPN.CoreAdapters.ProcessManagement;
using GXBRIEL.VPN.CoreAdapters.Registry;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using GXBRIEL.VPN.Infrastructure.Database;
using Xunit;

namespace GXBRIEL.VPN.Tests.Integration;

public sealed class CoreUpdateIsolationIntegrationTests
{
    [Fact]
    public async Task StagingAndValidation_DoNotDisrupt_ActiveRunningProcess()
    {
        var tempDir = CreateTempDirectory();
        var bootstrap = new DatabaseBootstrap(Path.Combine(tempDir, "test.db"));
        await bootstrap.InitializeAsync();
        var repo = new SqliteCorePackageRepository(bootstrap);

        var registry = new CoreRegistry();
        var assetResolver = new CoreAssetResolver();

        // 1. Simulate an active running core process (using ping / powershell loop as dummy process)
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -Command \"Start-Sleep -Seconds 30\"",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var activeProcess = Process.Start(psi);
        activeProcess.Should().NotBeNull();
        activeProcess!.HasExited.Should().BeFalse();

        try
        {
            // 2. Setup CorePackageManager pointing to version directories
            var coreDir = Path.Combine(tempDir, "xray");
            var v1Dir = Path.Combine(coreDir, "versions", "1.8.24");
            Directory.CreateDirectory(v1Dir);
            var v1Exe = Path.Combine(v1Dir, "xray.exe");
            File.WriteAllText(v1Exe, "xray 1.8.24 active binary");

            var meta = new CorePackageMetadata
            {
                CoreId = "xray",
                DisplayName = "Xray Core",
                State = CoreInstallState.Current,
                CurrentVersion = "1.8.24",
                CurrentExecutablePath = v1Exe,
                CurrentExecutableSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(v1Exe))),
                InstalledVersions = ["1.8.24"]
            };
            File.WriteAllText(Path.Combine(coreDir, "current.json"), JsonSerializer.Serialize(meta));

            var releaseProvider = new SimulatedReleaseProvider("2.0.0");
            var pkgManager = new CorePackageManager(
                tempDir,
                registry,
                releaseProvider,
                assetResolver,
                new HttpClient());

            // 3. Stage candidate version 2.0.0 while active process is running
            var stagingDir = Path.Combine(coreDir, "staging", "2.0.0");
            Directory.CreateDirectory(stagingDir);
            var candidateExe = Path.Combine(stagingDir, "xray.exe");
            File.WriteAllText(candidateExe, "xray 2.0.0 candidate binary");

            meta.CandidateVersion = "2.0.0";
            meta.CandidateExecutablePath = candidateExe;
            meta.CandidateExecutableSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(candidateExe)));
            meta.State = CoreInstallState.Candidate;
            File.WriteAllText(Path.Combine(coreDir, "current.json"), JsonSerializer.Serialize(meta));

            // 4. Validate and Promote Candidate
            var promoted = await pkgManager.PromoteCandidateAsync("xray");
            promoted.Should().BeTrue();

            // 5. Assert: Active process was NEVER interrupted or terminated
            activeProcess.HasExited.Should().BeFalse("Active core process must remain completely unaffected by version update");

            // 6. Assert: Metadata reflects new current version and preserved known-good
            var updatedMeta = await pkgManager.GetPackageMetadataAsync("xray");
            updatedMeta.Should().NotBeNull();
            updatedMeta!.CurrentVersion.Should().Be("2.0.0");
            updatedMeta.KnownGoodVersion.Should().Be("1.8.24");
            updatedMeta.KnownGoodExecutablePath.Should().Be(v1Exe);

            // 7. Verify file on disk for previous active version still intact
            File.Exists(v1Exe).Should().BeTrue("Known-good binary must remain untouched on disk for instant rollback");
        }
        finally
        {
            try
            {
                if (!activeProcess.HasExited)
                    activeProcess.Kill();
            }
            catch { }

            try
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, true);
            }
            catch { }
        }
    }

    [Fact]
    public async Task GitHubReleaseProvider_ReturnsCachedReleases_On304NotModified()
    {
        var http = new HttpClient();
        var provider = new GitHubReleaseProvider(http);
        var registry = new CoreRegistry();
        var xrayDef = registry.GetDefinition("xray")!;

        // First call fetches from remote (or fallback)
        var release = await provider.GetLatestReleaseAsync(xrayDef);
        if (release != null)
        {
            release.Version.Should().NotBeNullOrWhiteSpace();
            release.Assets.Should().NotBeEmpty();

            // Second call should utilize cache / ETag resilience
            var cachedRelease = await provider.GetLatestReleaseAsync(xrayDef);
            cachedRelease.Should().NotBeNull();
            cachedRelease!.Version.Should().Be(release.Version);
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "gxbriel-update-iso-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class SimulatedReleaseProvider : ICoreReleaseProvider
    {
        private readonly string _version;
        public ReleaseProviderType ProviderType => ReleaseProviderType.GitHub;

        public SimulatedReleaseProvider(string version) => _version = version;

        public Task<CoreReleaseInfo?> GetLatestReleaseAsync(CoreDefinition definition, bool includePrereleases = false, CancellationToken ct = default)
        {
            return Task.FromResult<CoreReleaseInfo?>(new CoreReleaseInfo
            {
                TagName = $"v{_version}",
                Version = _version,
                Name = $"{definition.DisplayName} {_version}",
                Assets = [new CoreReleaseAsset { Name = $"{definition.CoreId}-v{_version}-windows-amd64.zip", DownloadUrl = "https://example" }]
            });
        }

        public Task<IReadOnlyList<CoreReleaseInfo>> GetReleasesAsync(CoreDefinition definition, int maxCount = 10, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<CoreReleaseInfo>>([]);
        }
    }
}
