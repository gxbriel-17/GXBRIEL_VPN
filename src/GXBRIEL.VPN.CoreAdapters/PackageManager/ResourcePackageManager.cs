using System.Security.Cryptography;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.CoreAdapters.PackageManager;

public sealed class ResourcePackageManager : IResourcePackageManager
{
    private readonly string _resourceDirectory;
    private readonly string _stagingDirectory;
    private readonly string _backupDirectory;
    private readonly ICorePackageRepository? _repository;
    private readonly ILogger<ResourcePackageManager>? _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);

    private static readonly string[] StandardResources = ["geoip.dat", "geosite.dat", "Country.mmdb", "russia-inside.srs", "russia-outside.srs"];

    public ResourcePackageManager(
        string? resourceDirectory = null,
        ICorePackageRepository? repository = null,
        ILogger<ResourcePackageManager>? logger = null)
    {
        _resourceDirectory = string.IsNullOrWhiteSpace(resourceDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "runtime", "resources")
            : resourceDirectory;

        _stagingDirectory = Path.Combine(_resourceDirectory, "staging");
        _backupDirectory = Path.Combine(_resourceDirectory, "backup");
        _repository = repository;
        _logger = logger;

        Directory.CreateDirectory(_resourceDirectory);
        Directory.CreateDirectory(_stagingDirectory);
        Directory.CreateDirectory(_backupDirectory);
    }

    public async Task<IReadOnlyList<ResourcePackage>> GetPackagesAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var packages = new List<ResourcePackage>();

            foreach (var resName in StandardResources)
            {
                var filePath = Path.Combine(_resourceDirectory, resName);
                var exists = File.Exists(filePath);
                string? hash = null;
                DateTime updatedAt = DateTime.UtcNow;

                if (exists)
                {
                    var fileInfo = new FileInfo(filePath);
                    updatedAt = fileInfo.LastWriteTimeUtc;
                    hash = await ComputeSha256Async(filePath, ct);
                }

                var pkg = new ResourcePackage
                {
                    Id = resName,
                    Version = exists ? updatedAt.ToString("yyyyMMdd.HHmm") : "None",
                    Provenance = "Loyalsoldier / v2fly / sing-box rule-sets",
                    Source = filePath,
                    Hash = hash,
                    UpdatedAt = updatedAt,
                    State = exists ? CoreInstallState.Current : CoreInstallState.NotInstalled
                };

                packages.Add(pkg);

                if (_repository != null)
                {
                    await _repository.SaveResourcePackageAsync(pkg, ct);
                }
            }

            return packages;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<ResourcePackage?> StageCandidateAsync(string resourceId, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var stagingFile = Path.Combine(_stagingDirectory, resourceId);

            if (!File.Exists(stagingFile))
            {
                var existing = Path.Combine(_resourceDirectory, resourceId);
                if (File.Exists(existing))
                {
                    File.Copy(existing, stagingFile, true);
                }
                else
                {
                    _logger?.LogWarning("Cannot stage resource package {ResourceId}: no existing resource or downloaded candidate found.", resourceId);
                    return null;
                }
            }

            var hash = await ComputeSha256Async(stagingFile, ct);
            return new ResourcePackage
            {
                Id = resourceId,
                Version = DateTime.UtcNow.ToString("yyyyMMdd.HHmm"),
                Provenance = "Upstream Release",
                Source = stagingFile,
                Hash = hash,
                UpdatedAt = DateTime.UtcNow,
                State = CoreInstallState.Downloaded
            };
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> ValidateCandidateAsync(string resourceId, CancellationToken ct = default)
    {
        var stagingFile = Path.Combine(_stagingDirectory, resourceId);
        if (!File.Exists(stagingFile)) return false;

        var fileInfo = new FileInfo(stagingFile);
        if (fileInfo.Length == 0) return false;
        if (!LooksLikeSupportedResource(resourceId, fileInfo)) return false;

        var hash = await ComputeSha256Async(stagingFile, ct);
        return !string.IsNullOrEmpty(hash);
    }

    public async Task<bool> ActivateAsync(string resourceId, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var stagingFile = Path.Combine(_stagingDirectory, resourceId);
            var targetFile = Path.Combine(_resourceDirectory, resourceId);
            var backupFile = Path.Combine(_backupDirectory, resourceId);

            if (!File.Exists(stagingFile)) return false;

            // Backup existing
            if (File.Exists(targetFile))
            {
                File.Copy(targetFile, backupFile, true);
            }

            // Move candidate to active
            File.Copy(stagingFile, targetFile, true);
            try { File.Delete(stagingFile); } catch { }

            var hash = await ComputeSha256Async(targetFile, ct);
            var pkg = new ResourcePackage
            {
                Id = resourceId,
                Version = DateTime.UtcNow.ToString("yyyyMMdd.HHmm"),
                Provenance = "Active Production Resource",
                Source = targetFile,
                Hash = hash,
                UpdatedAt = DateTime.UtcNow,
                State = CoreInstallState.Current
            };

            if (_repository != null)
            {
                await _repository.SaveResourcePackageAsync(pkg, ct);
            }

            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> RollbackAsync(string resourceId, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var targetFile = Path.Combine(_resourceDirectory, resourceId);
            var backupFile = Path.Combine(_backupDirectory, resourceId);

            if (!File.Exists(backupFile)) return false;

            File.Copy(backupFile, targetFile, true);

            var hash = await ComputeSha256Async(targetFile, ct);
            var pkg = new ResourcePackage
            {
                Id = resourceId,
                Version = DateTime.UtcNow.ToString("yyyyMMdd.HHmm"),
                Provenance = "Restored from Backup",
                Source = targetFile,
                Hash = hash,
                UpdatedAt = DateTime.UtcNow,
                State = CoreInstallState.Current
            };

            if (_repository != null)
            {
                await _repository.SaveResourcePackageAsync(pkg, ct);
            }

            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct)
    {
        await using var stream = File.OpenRead(filePath);
        using var sha256 = SHA256.Create();
        var hashBytes = await sha256.ComputeHashAsync(stream, ct);
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    private static bool LooksLikeSupportedResource(string resourceId, FileInfo fileInfo)
    {
        var name = resourceId.ToLowerInvariant();
        if (name.EndsWith(".srs", StringComparison.Ordinal))
            return fileInfo.Length > 16;

        if (name.EndsWith(".dat", StringComparison.Ordinal))
            return fileInfo.Length > 1024;

        if (name.EndsWith(".mmdb", StringComparison.Ordinal))
            return fileInfo.Length > 1024;

        return false;
    }
}
