using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.CoreAdapters.PackageManager;

public sealed class CoreAssetResolver : ICoreAssetResolver
{
    public CoreReleaseAsset? ResolveAsset(
        CoreDefinition definition,
        CoreReleaseInfo release,
        TargetOsPlatform platform,
        TargetCpuArchitecture architecture)
    {
        if (release.Assets.Count == 0)
            return null;

        var installableAssets = release.Assets
            .Where(a => IsInstallableAsset(a.Name))
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (installableAssets.Count == 0)
            return null;

        // 1. Try pattern-based matching if defined in CoreDefinition.
        if (platform == TargetOsPlatform.Windows)
        {
            var pattern = architecture == TargetCpuArchitecture.Arm64
                ? definition.AssetPatternWindowsArm64
                : definition.AssetPatternWindowsX64;

            if (!string.IsNullOrEmpty(pattern))
            {
                var match = installableAssets.FirstOrDefault(a => a.Name.Contains(pattern, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                    return match;
            }
        }

        // 2. Generic heuristics based on OS and architecture
        var osKeywords = platform switch
        {
            TargetOsPlatform.Windows => new[] { "windows", "win", "win64", "win32", "pc-windows" },
            TargetOsPlatform.Linux   => new[] { "linux" },
            TargetOsPlatform.MacOS   => new[] { "darwin", "macos", "osx", "apple" },
            _                        => new[] { "windows" }
        };

        var archKeywords = architecture switch
        {
            TargetCpuArchitecture.X64   => new[] { "amd64", "x86_64", "x64", "64-bit", "64" },
            TargetCpuArchitecture.Arm64 => new[] { "arm64", "aarch64", "arm64-v8a" },
            TargetCpuArchitecture.X86   => new[] { "386", "i386", "x86", "32" },
            _                           => new[] { "amd64", "x86_64", "64" }
        };

        // Score candidates based on keyword matches
        var scoredAssets = installableAssets
            .Select(asset =>
            {
                var name = asset.Name.ToLowerInvariant();
                var score = 0;

                // Must match OS keyword
                if (osKeywords.Any(k => name.Contains(k, StringComparison.OrdinalIgnoreCase)))
                    score += 50;
                else
                    return (Asset: asset, Score: 0);

                // Must match Arch keyword
                if (archKeywords.Any(k => name.Contains(k, StringComparison.OrdinalIgnoreCase)))
                    score += 40;
                else
                    return (Asset: asset, Score: 0);

                // Prefer zip on Windows
                if (platform == TargetOsPlatform.Windows && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    score += 10;

                return (Asset: asset, Score: score);
            })
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ToList();

        return scoredAssets.FirstOrDefault().Asset;
    }

    private static bool IsInstallableAsset(string name)
    {
        var lower = name.ToLowerInvariant();
        if (lower.Contains("source") || lower.Contains("checksums") || lower.Contains("checksum") ||
            lower.Contains("sha256") || lower.Contains("sha512") || lower.Contains(".sig") ||
            lower.Contains(".asc") || lower.Contains("dgst") || lower.EndsWith(".txt") ||
            lower.EndsWith(".deb") || lower.EndsWith(".rpm") || lower.EndsWith(".apk"))
            return false;

        return lower.EndsWith(".zip") || lower.EndsWith(".exe") || lower.EndsWith(".tar.gz") || lower.EndsWith(".tgz") || !lower.Contains('.');
    }
}
