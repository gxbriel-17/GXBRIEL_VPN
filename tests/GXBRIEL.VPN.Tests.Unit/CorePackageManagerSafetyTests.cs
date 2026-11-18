using System.IO.Compression;
using FluentAssertions;
using GXBRIEL.VPN.CoreAdapters.PackageManager;
using GXBRIEL.VPN.CoreAdapters.Registry;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class CorePackageManagerSafetyTests
{
    [Fact]
    public void ExtractArchiveSafely_Rejects_ZipSlipTraversal()
    {
        var root = CreateTempDirectory();
        var archive = Path.Combine(root, "evil.zip");
        var destination = Path.Combine(root, "staging");

        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("../evil.exe");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("bad");
        }

        var act = () => CorePackageManager.ExtractArchiveSafely(archive, destination);

        act.Should().Throw<InvalidDataException>();
        File.Exists(Path.Combine(root, "evil.exe")).Should().BeFalse();
    }

    [Fact]
    public void ExtractArchiveSafely_Allows_NormalNestedEntry()
    {
        var root = CreateTempDirectory();
        var archive = Path.Combine(root, "core.zip");
        var destination = Path.Combine(root, "staging");

        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("xray/xray.exe");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("ok");
        }

        CorePackageManager.ExtractArchiveSafely(archive, destination);

        File.Exists(Path.Combine(destination, "xray", "xray.exe")).Should().BeTrue();
    }

    [Fact]
    public void CoreAssetResolver_Rejects_ChecksumAndSourceArtifacts()
    {
        var registry = new CoreRegistry();
        var resolver = new CoreAssetResolver();
        var release = new CoreReleaseInfo
        {
            Version = "1.13.19",
            Assets =
            [
                new() { Name = "sing-box-1.13.19-windows-amd64.zip.sha256", DownloadUrl = "https://example/checksum" },
                new() { Name = "Source code.zip", DownloadUrl = "https://example/source" },
                new() { Name = "sing-box-1.13.19-windows-amd64.zip", DownloadUrl = "https://example/core" }
            ]
        };

        var asset = resolver.ResolveAsset(registry.GetDefinition("sing-box")!, release, TargetOsPlatform.Windows, TargetCpuArchitecture.X64);

        asset.Should().NotBeNull();
        asset!.Name.Should().Be("sing-box-1.13.19-windows-amd64.zip");
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "gxbriel-corepkg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
