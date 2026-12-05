using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Collections.Concurrent;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.CoreAdapters.PackageManager;

public sealed class CorePackageManager : ICorePackageManager
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _runtimeCoresDirectory;
    private readonly ICoreRegistry _registry;
    private readonly ICoreReleaseProvider _releaseProvider;
    private readonly ICoreAssetResolver _assetResolver;
    private readonly HttpClient _httpClient;
    private readonly ILogger<CorePackageManager>? _logger;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _installGates = new(StringComparer.Ordinal);

    public string RuntimeCoresDirectory => _runtimeCoresDirectory;

    public CorePackageManager(
        string runtimeCoresDirectory,
        ICoreRegistry registry,
        ICoreReleaseProvider releaseProvider,
        ICoreAssetResolver assetResolver,
        HttpClient httpClient,
        ILogger<CorePackageManager>? logger = null)
    {
        _runtimeCoresDirectory = runtimeCoresDirectory;
        _registry = registry;
        _releaseProvider = releaseProvider;
        _assetResolver = assetResolver;
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(_runtimeCoresDirectory);

        foreach (var def in _registry.GetAllDefinitions())
        {
            var coreDir = GetCoreDirectory(def.Id);
            Directory.CreateDirectory(coreDir);
            Directory.CreateDirectory(GetVersionsDirectory(def.Id));

            if (!File.Exists(GetMetadataFile(def.Id)))
            {
                try { await DiscoverAndBootstrapCoreAsync(def, coreDir, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                { _logger?.LogWarning(ex, "Cannot bootstrap core {CoreId}", def.Id); }
            }
        }
    }

    public async Task<IReadOnlyList<CorePackageMetadata>> GetAllPackageMetadataAsync(CancellationToken ct = default)
    {
        var list = new List<CorePackageMetadata>();
        foreach (var def in _registry.GetAllDefinitions())
        {
            var meta = await GetPackageMetadataAsync(def.Id, ct) ?? new CorePackageMetadata
            {
                CoreId = def.Id,
                DisplayName = def.DisplayName,
                ReleaseChannel = def.ReleaseChannel,
                State = CoreInstallState.NotInstalled
            };
            list.Add(meta);
        }

        return list;
    }

    public async Task<CorePackageMetadata?> GetPackageMetadataAsync(string coreId, CancellationToken ct = default)
    {
        var metadataFile = GetMetadataFile(coreId);
        if (!File.Exists(metadataFile))
            return null;

        try
        {
            var json = await File.ReadAllTextAsync(metadataFile, ct);
            return JsonSerializer.Deserialize<CorePackageMetadata>(json);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError(ex, "Failed to read metadata for core {CoreId}", coreId);
            return null;
        }
    }

    public async Task<CoreReleaseInfo?> CheckForUpdateAsync(string coreId, bool includePrereleases = false, CancellationToken ct = default)
    {
        var def = _registry.GetDefinition(coreId);
        if (def == null)
            return null;

        var release = await _releaseProvider.GetLatestReleaseAsync(def, includePrereleases, ct);
        var meta = await EnsureMetadataAsync(def, ct);
        meta.LastUpdateCheckAt = DateTime.UtcNow;
        if (release != null)
            AddEvent(meta, CorePackageEventType.CoreUpdateFound, release.Version, $"Latest release metadata found: {release.TagName}");
        await SaveMetadataAsync(coreId, meta, ct);
        return release;
    }

    public async Task<CorePackageMetadata?> DiscoverInstalledAsync(string coreId, CancellationToken ct = default)
    {
        var def = _registry.GetDefinition(coreId);
        if (def == null)
            return null;

        await DiscoverAndBootstrapCoreAsync(def, GetCoreDirectory(coreId), ct);
        return await GetPackageMetadataAsync(coreId, ct);
    }

    public async Task<CorePackageMetadata?> DownloadCandidateAsync(
        string coreId,
        CoreDownloadMode mode = CoreDownloadMode.Auto,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
        => await DownloadCandidateCoreAsync(coreId, mode, progress, null, false, ct);

    private async Task<CorePackageMetadata?> DownloadCandidateCoreAsync(string coreId, CoreDownloadMode mode,
        IProgress<double>? progress, string? targetVersion, bool repairPinned, CancellationToken ct)
    {
        var def = _registry.GetDefinition(coreId);
        if (def == null)
            return null;

        var meta = await EnsureMetadataAsync(def, ct);
        if ((meta.IsPinned || meta.ReleaseChannel == ReleaseChannel.Pinned) && !repairPinned)
        {
            meta.State = CoreInstallState.Pinned;
            AddEvent(meta, CorePackageEventType.CorePinned, meta.PinnedVersion ?? meta.CurrentVersion, "Pinned core skipped candidate download.");
            await SaveMetadataAsync(coreId, meta, ct);
            return meta;
        }

        var release = string.IsNullOrWhiteSpace(targetVersion)
            ? await _releaseProvider.GetLatestReleaseAsync(def, def.AllowPrerelease || meta.ReleaseChannel == ReleaseChannel.Prerelease, ct)
            : (await _releaseProvider.GetReleasesAsync(def, 100, ct)).FirstOrDefault(r =>
                r.Version.TrimStart('v', 'V').Equals(targetVersion.TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase));
        if (release == null)
        {
            await MarkCandidateInvalidAsync(coreId, meta, "Не удалось получить запрошенную версию ядра с GitHub. Проверьте доступ к GitHub и повторите попытку. Действующая версия сохранена.", ct);
            return meta;
        }

        var asset = _assetResolver.ResolveAsset(def, release, TargetOsPlatform.Windows, DetectArchitecture());
        if (asset == null)
        {
            await MarkCandidateInvalidAsync(coreId, meta, "В релизе нет подходящего пакета для Windows и архитектуры этого ПК; действующая версия сохранена.", ct);
            return meta;
        }

        var stagingRoot = GetStagingDirectory(coreId);
        var versionStaging = Path.Combine(stagingRoot, SanitizeVersion(release.Version) + "-" + Guid.NewGuid().ToString("N"));
        var archivePath = Path.Combine(versionStaging, Path.GetFileName(asset.Name));
        Directory.CreateDirectory(versionStaging);

        meta.State = CoreInstallState.Downloading;
        meta.CandidateVersion = null;
        meta.CandidateExecutablePath = null;
        meta.CandidateExecutableSha256 = null;
        AddEvent(meta, CorePackageEventType.CoreDownloadStarted, release.Version, $"Downloading {asset.Name} via {mode}.");
        await SaveMetadataAsync(coreId, meta, ct);

        try
        {
            var expectedHash = await ResolveArchiveHashAsync(release, asset, ct);
            if (expectedHash == null) throw new InvalidDataException("Release has no trusted SHA-256 for this asset; refusing to execute an unverified download.");
            await DownloadFileAsync(asset.DownloadUrl, archivePath, progress, ct);
            if (asset.Size > 0 && new FileInfo(archivePath).Length != asset.Size)
                throw new InvalidDataException("Downloaded archive size does not match release metadata.");
            if (!expectedHash.Equals(await ComputeHashAsync(archivePath, ct), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Downloaded archive SHA-256 does not match release metadata.");
            meta.State = CoreInstallState.Downloaded;
            AddEvent(meta, CorePackageEventType.CoreDownloadCompleted, release.Version, $"Downloaded {asset.Name}.");

            var payloadDirectory = Path.Combine(versionStaging, "payload");
            Directory.CreateDirectory(payloadDirectory);
            ExtractCandidate(def, archivePath, payloadDirectory, asset.Name);
            var executablePath = FindExecutable(payloadDirectory, def.ExecutableNames);
            if (executablePath == null)
            {
                meta.State = CoreInstallState.CandidateInvalid;
                AddEvent(meta, CorePackageEventType.CandidateInvalid, release.Version, "Expected executable was not found in candidate.");
                await SaveMetadataAsync(coreId, meta, ct);
                return meta;
            }

            meta.CandidateVersion = release.Version;
            meta.CandidateExecutablePath = executablePath;
            meta.CandidateExecutableSha256 = null;
            meta.State = CoreInstallState.Staged;
            meta.UpdatedAt = DateTime.UtcNow;
            await SaveMetadataAsync(coreId, meta, ct);
            return meta;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            meta.State = CoreInstallState.CandidateInvalid;
            AddEvent(meta, CorePackageEventType.CandidateInvalid, release.Version, ex.Message);
            await SaveMetadataAsync(coreId, meta, ct);
            _logger?.LogError(ex, "Failed to download candidate for core {CoreId}", coreId);
            return meta;
        }
        catch (OperationCanceledException)
        {
            await MarkCandidateInvalidAsync(coreId, meta, "Download cancelled; active version was not changed.", CancellationToken.None);
            throw;
        }
        finally
        {
            try { File.Delete(archivePath); } catch (IOException) { }
        }
    }

    public async Task<bool> ValidateCandidateAsync(string coreId, CancellationToken ct = default)
    {
        var def = _registry.GetDefinition(coreId);
        var meta = await GetPackageMetadataAsync(coreId, ct);
        if (def == null || meta == null || string.IsNullOrWhiteSpace(meta.CandidateExecutablePath))
            return false;

        meta.State = CoreInstallState.Validating;
        await SaveMetadataAsync(coreId, meta, ct);

        try
        {
            if (!File.Exists(meta.CandidateExecutablePath))
                return await MarkCandidateInvalidAsync(coreId, meta, "Candidate executable is missing.", ct);

            var output = await RunVersionCheckAsync(meta.CandidateExecutablePath, def.VersionCommand, ct);
            var detectedVersion = ParseVersion(output, def.VersionRegex);
            if (string.IsNullOrWhiteSpace(detectedVersion) || !VersionsCompatible(detectedVersion, meta.CandidateVersion))
                return await MarkCandidateInvalidAsync(coreId, meta, $"Candidate version mismatch. Expected {meta.CandidateVersion}, got {detectedVersion}.", ct);

            var adapter = _registry.GetAdapter(coreId);
            if (adapter == null)
                return await MarkCandidateInvalidAsync(coreId, meta, "No launch adapter is available for this core.", ct);
            var smokePath = Path.Combine(Path.GetDirectoryName(meta.CandidateExecutablePath)!, "gxbriel-smoke.json");
            try
            {
                var config = await adapter.GenerateClientConfigJsonAsync(new ProxyNode
                {
                    // Xray 26.11+ rejects VLESS without TLS when the address is not private.
                    // Use a private test address so the smoke test validates config syntax only.
                    Protocol = ProxyProtocol.Vless, Address = "10.0.0.1", Port = 443,
                    UserId = "b7449c23-7740-4286-905e-518f8e4e6f43",
                    Security = SecurityType.Tls, Sni = "example.com"
                }, 19080, 19081, ct);
                await File.WriteAllTextAsync(smokePath, config, ct);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(10));
                var check = await adapter.ValidateConfigAsync(meta.CandidateExecutablePath, smokePath, deadline.Token);
                if (!check.IsValid)
                {
                    var detail = string.IsNullOrWhiteSpace(check.Output)
                        ? "Candidate rejected the generated configuration."
                        : $"Candidate rejected the generated configuration: {check.Output}";
                    return await MarkCandidateInvalidAsync(coreId, meta, detail, ct);
                }
            }
            finally { File.Delete(smokePath); }
            meta.CandidateExecutableSha256 = await ComputeHashAsync(meta.CandidateExecutablePath, ct);

            meta.State = CoreInstallState.Candidate;
            meta.SmokeTestPassed = true;
            meta.LastVerifiedAt = DateTime.UtcNow;
            AddEvent(meta, CorePackageEventType.CandidateValidated, meta.CandidateVersion, "Candidate version command completed successfully.");
            await SaveMetadataAsync(coreId, meta, ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return await MarkCandidateInvalidAsync(coreId, meta, ex.Message, ct);
        }
    }

    public async Task<bool> PromoteCandidateAsync(string coreId, CancellationToken ct = default)
    {
        var meta = await GetPackageMetadataAsync(coreId, ct);
        if (meta == null ||
            meta.State != CoreInstallState.Candidate ||
            string.IsNullOrWhiteSpace(meta.CandidateVersion) ||
            string.IsNullOrWhiteSpace(meta.CandidateExecutablePath) ||
            !File.Exists(meta.CandidateExecutablePath))
            return false;

        if (string.IsNullOrWhiteSpace(meta.CandidateExecutableSha256) ||
            !meta.CandidateExecutableSha256.Equals(await ComputeHashAsync(meta.CandidateExecutablePath, ct), StringComparison.OrdinalIgnoreCase))
            return await MarkCandidateInvalidAsync(coreId, meta, "Candidate changed after validation; activation was cancelled.", ct);

        if (!string.IsNullOrWhiteSpace(meta.CurrentVersion) && !string.IsNullOrWhiteSpace(meta.CurrentExecutablePath) &&
            File.Exists(meta.CurrentExecutablePath) && !string.IsNullOrWhiteSpace(meta.CurrentExecutableSha256) &&
            meta.CurrentExecutableSha256.Equals(await ComputeHashAsync(meta.CurrentExecutablePath, ct), StringComparison.OrdinalIgnoreCase))
        {
            meta.KnownGoodVersion = meta.CurrentVersion;
            meta.KnownGoodExecutablePath = meta.CurrentExecutablePath;
            meta.KnownGoodExecutableSha256 = meta.CurrentExecutableSha256;
        }

        var def = _registry.GetDefinition(coreId);
        if (def == null)
            return false;

        var candidateDirectory = Path.GetDirectoryName(meta.CandidateExecutablePath)!;
        var versionDirectory = Path.Combine(GetVersionsDirectory(coreId), SanitizeVersion(meta.CandidateVersion));
        if (Directory.Exists(versionDirectory))
            versionDirectory += "-" + Guid.NewGuid().ToString("N");

        Directory.CreateDirectory(Path.GetDirectoryName(versionDirectory)!);
        Directory.Move(candidateDirectory, versionDirectory);

        var promotedExecutablePath = FindExecutable(versionDirectory, def.ExecutableNames);
        if (promotedExecutablePath == null || !File.Exists(promotedExecutablePath))
            return false;

        meta.CurrentVersion = meta.CandidateVersion;
        meta.CurrentExecutablePath = promotedExecutablePath;
        meta.CurrentExecutableSha256 = meta.CandidateExecutableSha256;
        meta.CandidateVersion = null;
        meta.CandidateExecutablePath = null;
        meta.CandidateExecutableSha256 = null;
        meta.State = meta.IsPinned ? CoreInstallState.Pinned : CoreInstallState.Current;
        meta.UpdatedAt = DateTime.UtcNow;
        if (!meta.InstalledVersions.Contains(meta.CurrentVersion))
            meta.InstalledVersions.Add(meta.CurrentVersion);

        AddEvent(meta, CorePackageEventType.CoreActivated, meta.CurrentVersion, "Candidate promoted by metadata pointer update.");
        await SaveMetadataAsync(coreId, meta, ct);
        return true;
    }

    public async Task<bool> InstallOrUpdateAsync(string coreId, string? targetVersion = null, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var gate = _installGates.GetOrAdd(coreId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try { return await InstallCoreAsync(coreId, targetVersion, progress, false, ct); }
        finally { gate.Release(); }
    }

    private async Task<bool> InstallCoreAsync(string coreId, string? version, IProgress<double>? progress, bool repairPinned, CancellationToken ct)
    {
        if (_registry.GetAdapter(coreId) == null) return false;
        var meta = await DownloadCandidateCoreAsync(coreId, CoreDownloadMode.Auto, progress, version, repairPinned, ct);
        return meta?.State == CoreInstallState.Staged && await ValidateCandidateAsync(coreId, ct) && await PromoteCandidateAsync(coreId, ct);
    }

    public async Task<bool> RollbackAsync(string coreId, CancellationToken ct = default)
    {
        var meta = await GetPackageMetadataAsync(coreId, ct);
        if (meta == null ||
            string.IsNullOrWhiteSpace(meta.KnownGoodVersion) ||
            string.IsNullOrWhiteSpace(meta.KnownGoodExecutablePath) ||
            !File.Exists(meta.KnownGoodExecutablePath))
            return false;

        var previousCurrent = meta.CurrentVersion;
        var previousCurrentPath = meta.CurrentExecutablePath;
        var previousHash = meta.CurrentExecutableSha256;

        meta.CurrentVersion = meta.KnownGoodVersion;
        meta.CurrentExecutablePath = meta.KnownGoodExecutablePath;
        meta.CurrentExecutableSha256 = meta.KnownGoodExecutableSha256;
        meta.CandidateVersion = previousCurrent;
        meta.CandidateExecutablePath = previousCurrentPath;
        meta.CandidateExecutableSha256 = previousHash;
        meta.State = CoreInstallState.Current;
        meta.UpdatedAt = DateTime.UtcNow;
        AddEvent(meta, CorePackageEventType.CoreRollback, meta.CurrentVersion, $"Rolled back from {previousCurrent}.");

        await SaveMetadataAsync(coreId, meta, ct);
        return true;
    }

    public async Task<bool> RepairAsync(string coreId, CancellationToken ct = default)
    {
        var gate = _installGates.GetOrAdd(coreId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try { return await RepairCoreAsync(coreId, ct); }
        finally { gate.Release(); }
    }

    private async Task<bool> RepairCoreAsync(string coreId, CancellationToken ct)
    {
        var meta = await GetPackageMetadataAsync(coreId, ct);
        var def = _registry.GetDefinition(coreId);
        if (def == null) return false;
        if (meta == null) return await InstallCoreAsync(coreId, null, null, false, ct);

        if (await VerifyInstallationAsync(coreId, ct)) return true;

        if (await VerifyExecutableAsync(meta.KnownGoodExecutablePath, meta.KnownGoodExecutableSha256, meta.KnownGoodVersion, def, ct))
        {
            meta.CurrentVersion = meta.KnownGoodVersion;
            meta.CurrentExecutablePath = meta.KnownGoodExecutablePath;
            meta.CurrentExecutableSha256 = meta.KnownGoodExecutableSha256;
            meta.State = meta.IsPinned ? CoreInstallState.Pinned : CoreInstallState.Current;
            AddEvent(meta, CorePackageEventType.CoreRepair, meta.CurrentVersion, "Current pointer repaired from known-good version.");
            await SaveMetadataAsync(coreId, meta, ct);
            return true;
        }

        meta.State = CoreInstallState.Broken;
        await SaveMetadataAsync(coreId, meta, ct);
        return await InstallCoreAsync(coreId, meta.IsPinned ? meta.PinnedVersion : meta.CurrentVersion, null, true, ct);
    }

    public async Task<bool> RemoveAsync(string coreId, bool force = false, CancellationToken ct = default)
    {
        var meta = await GetPackageMetadataAsync(coreId, ct);
        var def = _registry.GetDefinition(coreId);
        if (meta == null || def == null)
            return false;

        if (!force && (def.InstallMode == PackageInstallMode.Bundled || meta.State == CoreInstallState.Current))
            return false;

        meta.State = CoreInstallState.Removed;
        meta.CurrentVersion = null;
        meta.CurrentExecutablePath = null;
        AddEvent(meta, CorePackageEventType.CoreRemoved, null, "Core metadata marked removed.");
        await SaveMetadataAsync(coreId, meta, ct);
        return true;
    }

    public async Task<bool> PinVersionAsync(string coreId, string version, CancellationToken ct = default)
    {
        var def = _registry.GetDefinition(coreId);
        if (def == null)
            return false;

        var meta = await EnsureMetadataAsync(def, ct);
        if (!meta.InstalledVersions.Contains(version) && !string.Equals(meta.CurrentVersion, version, StringComparison.OrdinalIgnoreCase))
            return false;

        meta.IsPinned = true;
        meta.PinnedVersion = version;
        meta.ReleaseChannel = ReleaseChannel.Pinned;
        meta.State = CoreInstallState.Pinned;
        AddEvent(meta, CorePackageEventType.CorePinned, version, $"Pinned {coreId} to {version}.");
        await SaveMetadataAsync(coreId, meta, ct);
        return true;
    }

    public async Task<bool> VerifyInstallationAsync(string coreId, CancellationToken ct = default)
    {
        var meta = await GetPackageMetadataAsync(coreId, ct);
        var def = _registry.GetDefinition(coreId);
        if (meta == null || def == null || string.IsNullOrWhiteSpace(meta.CurrentExecutablePath) || !File.Exists(meta.CurrentExecutablePath))
            return false;

        return await VerifyExecutableAsync(meta.CurrentExecutablePath, meta.CurrentExecutableSha256, meta.CurrentVersion, def, ct);
    }

    public string? GetCoreExecutablePath(string coreId)
    {
        var metadataFile = GetMetadataFile(coreId);
        if (File.Exists(metadataFile))
        {
            try
            {
                var json = File.ReadAllText(metadataFile);
                var meta = JsonSerializer.Deserialize<CorePackageMetadata>(json);
                if (meta?.State == CoreInstallState.Broken) return null;
                if (meta?.CurrentExecutablePath != null && File.Exists(meta.CurrentExecutablePath))
                    return meta.CurrentExecutablePath;
            }
            catch
            {
                // Fall through to disk discovery
            }
        }

        // 1. Check runtime/cores/{coreId} under AppEnvironment root
        var coreDir = GetCoreDirectory(coreId);
        if (Directory.Exists(coreDir))
        {
            var exeName = $"{coreId}.exe";
            var directExe = Path.Combine(coreDir, exeName);
            if (File.Exists(directExe)) return directExe;

            var versions = GetVersionsDirectory(coreId);
            var match = Directory.Exists(versions)
                ? Directory.EnumerateFiles(versions, exeName, SearchOption.AllDirectories).FirstOrDefault() : null;
            if (match != null && File.Exists(match)) return match;
        }

        // 2. Multi-location fallback search (AppContext, parent directories, release, LocalAppData)
        var fallbackExe = FindFallbackCoreExecutable(coreId);
        if (!string.IsNullOrEmpty(fallbackExe) && File.Exists(fallbackExe))
        {
            return fallbackExe;
        }

        return null;
    }

    private string? FindFallbackCoreExecutable(string coreId)
    {
        var exeNames = new[] { $"{coreId}.exe", coreId, $"{coreId}-client.exe" };
        var candidateRoots = new List<string>();

        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        candidateRoots.Add(Path.Combine(baseDir, "runtime", "cores", coreId));
        candidateRoots.Add(Path.Combine(baseDir, "cores", coreId));
        candidateRoots.Add(Path.Combine(baseDir, "bin", coreId));

        // Walk up directory tree to search for solution / repository root
        var curr = new DirectoryInfo(baseDir);
        for (int i = 0; i < 5 && curr != null; i++)
        {
            candidateRoots.Add(Path.Combine(curr.FullName, "runtime", "cores", coreId));
            candidateRoots.Add(Path.Combine(curr.FullName, "release", "GXBRIEL_VPN", "runtime", "cores", coreId));
            candidateRoots.Add(Path.Combine(curr.FullName, "source and reference", "v2rayN-windows-64", "bin", coreId == "xray" ? "xray" : (coreId == "sing-box" ? "sing_box" : coreId)));
            curr = curr.Parent;
        }

        // LocalAppData
        var localAppData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        candidateRoots.Add(Path.Combine(localAppData, "GXBRIEL_VPN", "runtime", "cores", coreId));
        candidateRoots.Add(Path.Combine(localAppData, "Programs", "GXBRIEL_VPN", "runtime", "cores", coreId));

        foreach (var root in candidateRoots.Distinct())
        {
            if (Directory.Exists(root))
            {
                foreach (var name in exeNames)
                {
                    try
                    {
                        var direct = Path.Combine(root, name);
                        if (File.Exists(direct)) return direct;

                        var match = Directory.EnumerateFiles(root, name, SearchOption.AllDirectories)
                            .FirstOrDefault(p => !p.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                .Contains("staging", StringComparer.OrdinalIgnoreCase));
                        if (match != null && File.Exists(match)) return match;
                    }
                    catch { }
                }
            }
        }

        return null;
    }

    public bool IsCoreInstalled(string coreId)
    {
        var exe = GetCoreExecutablePath(coreId);
        return exe != null && File.Exists(exe);
    }

    public static void ExtractArchiveSafely(string archivePath, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);
        var destinationRoot = Path.GetFullPath(destinationDirectory);
        if (!destinationRoot.EndsWith(Path.DirectorySeparatorChar))
            destinationRoot += Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.FullName))
                continue;

            var fullPath = Path.GetFullPath(Path.Combine(destinationDirectory, entry.FullName));
            if (!fullPath.StartsWith(destinationRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Archive entry escapes staging directory: {entry.FullName}");

            if (entry.FullName.EndsWith("/", StringComparison.Ordinal) || entry.FullName.EndsWith("\\", StringComparison.Ordinal))
            {
                Directory.CreateDirectory(fullPath);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            entry.ExtractToFile(fullPath, overwrite: true);
        }
    }

    private async Task DiscoverAndBootstrapCoreAsync(CoreDefinition def, string coreDir, CancellationToken ct)
    {
        Directory.CreateDirectory(coreDir);
        var exe = FindExecutable(GetVersionsDirectory(def.Id), def.ExecutableNames) ?? FindFallbackCoreExecutable(def.Id);
        if (exe == null)
            return;

        var versionOutput = await RunVersionCheckAsync(exe, def.VersionCommand, ct);
        var version = ParseVersion(versionOutput, def.VersionRegex) ?? "bundled";
        var meta = new CorePackageMetadata
        {
            CoreId = def.Id,
            DisplayName = def.DisplayName,
            ReleaseChannel = def.ReleaseChannel,
            State = CoreInstallState.Current,
            CurrentVersion = version,
            CurrentExecutablePath = exe,
            CurrentExecutableSha256 = await ComputeHashAsync(exe, ct),
            KnownGoodVersion = version,
            KnownGoodExecutablePath = exe,
            KnownGoodExecutableSha256 = await ComputeHashAsync(exe, ct),
            InstalledVersions = [version],
            SmokeTestPassed = true,
            LastVerifiedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        AddEvent(meta, CorePackageEventType.CandidateValidated, version, "Existing core discovered and bootstrapped.");
        await SaveMetadataAsync(def.Id, meta, ct);
    }

    private async Task<CorePackageMetadata> EnsureMetadataAsync(CoreDefinition def, CancellationToken ct)
    {
        var meta = await GetPackageMetadataAsync(def.Id, ct);
        if (meta != null)
            return meta;

        meta = new CorePackageMetadata
        {
            CoreId = def.Id,
            DisplayName = def.DisplayName,
            ReleaseChannel = def.ReleaseChannel,
            State = CoreInstallState.NotInstalled,
            UpdatedAt = DateTime.UtcNow
        };
        await SaveMetadataAsync(def.Id, meta, ct);
        return meta;
    }

    private void ExtractCandidate(CoreDefinition def, string archivePath, string destinationDirectory, string assetName)
    {
        if (def.DefaultExtractionType == ExtractionType.DirectExecutable || assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(archivePath, Path.Combine(destinationDirectory, Path.GetFileName(assetName)), overwrite: true);
            return;
        }

        if (assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ExtractArchiveSafely(archivePath, destinationDirectory);
            return;
        }

        throw new NotSupportedException($"Unsupported extraction strategy for {assetName}.");
    }

    private async Task<bool> MarkCandidateInvalidAsync(string coreId, CorePackageMetadata meta, string message, CancellationToken ct)
    {
        meta.State = CoreInstallState.CandidateInvalid;
        AddEvent(meta, CorePackageEventType.CandidateInvalid, meta.CandidateVersion, message);
        await SaveMetadataAsync(coreId, meta, ct);
        return false;
    }

    private static string? FindExecutable(string searchDir, List<string> candidateNames)
    {
        if (!Directory.Exists(searchDir))
            return null;

        foreach (var name in candidateNames)
        {
            var match = Directory.EnumerateFiles(searchDir, name, SearchOption.AllDirectories).FirstOrDefault();
            if (match != null)
                return match;

            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                match = Directory.EnumerateFiles(searchDir, name + ".exe", SearchOption.AllDirectories).FirstOrDefault();
                if (match != null)
                    return match;
            }
        }

        return null;
    }

    private static async Task<string> RunVersionCheckAsync(string exePath, string versionArg, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = versionArg,
            WorkingDirectory = Path.GetDirectoryName(exePath)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        using var process = new Process { StartInfo = psi };
        process.Start();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(deadline.Token);
            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            if (process.ExitCode != 0) throw new InvalidDataException($"Core version check exited with {process.ExitCode}.");
            return string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
        }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None); }
            await Task.WhenAll(stdoutTask, stderrTask);
        }
    }

    private static string? ParseVersion(string output, string? regexPattern)
    {
        if (string.IsNullOrWhiteSpace(output))
            return null;

        if (!string.IsNullOrEmpty(regexPattern))
        {
            var match = Regex.Match(output, regexPattern, RegexOptions.IgnoreCase);
            if (match.Success && match.Groups.Count > 1)
                return match.Groups[1].Value;
        }

        var genericMatch = Regex.Match(output, @"\b(\d+\.\d+\.\d+)\b");
        return genericMatch.Success ? genericMatch.Groups[1].Value : null;
    }

    private static bool VersionsCompatible(string detected, string? expected)
    {
        if (string.IsNullOrWhiteSpace(expected))
            return true;

        var normalizedExpected = expected.TrimStart('v', 'V');
        return detected.Equals(normalizedExpected, StringComparison.OrdinalIgnoreCase) ||
               normalizedExpected.StartsWith(detected + "-", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> ComputeHashAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).ToLowerInvariant();
    }

    private async Task<bool> VerifyExecutableAsync(string? path, string? expectedHash, string? expectedVersion,
        CoreDefinition definition, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        try
        {
            if (expectedHash != null && !expectedHash.Equals(await ComputeHashAsync(path, ct), StringComparison.OrdinalIgnoreCase))
                return false;
            var output = await RunVersionCheckAsync(path, definition.VersionCommand, ct);
            var version = ParseVersion(output, definition.VersionRegex);
            return version != null && (expectedVersion == "bundled" || VersionsCompatible(version, expectedVersion));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger?.LogWarning(ex, "Core verification failed for {CoreId}", definition.Id);
            return false;
        }
    }

    private async Task<string?> ResolveArchiveHashAsync(CoreReleaseInfo release, CoreReleaseAsset asset, CancellationToken ct)
    {
        static bool Valid(string? hash) => hash != null && Regex.IsMatch(hash, "\\A[0-9a-fA-F]{64}\\z");
        if (Valid(asset.Sha256)) return asset.Sha256;
        if (release.Checksums.TryGetValue(asset.Name, out var hash) && Valid(hash)) return hash;
        var companion = release.Assets.FirstOrDefault(a =>
            a.Name.Equals(asset.Name + ".sha256", StringComparison.OrdinalIgnoreCase) ||
            a.Name.Equals(asset.Name + ".dgst", StringComparison.OrdinalIgnoreCase));
        var manifest = companion ?? release.Assets.FirstOrDefault(a => a.IsChecksumAsset &&
            (a.Name.Contains("sha256", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("checksum", StringComparison.OrdinalIgnoreCase)));
        if (manifest == null) return null;
        using var response = await _httpClient.GetAsync(manifest.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(1024 * 1024, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        foreach (var line in text.Split('\n'))
        {
            var plain = line.Trim();
            if (companion != null)
            {
                if (Valid(plain)) return plain;
                var dgst = Regex.Match(plain, @"^(?:SHA2?-?256|SHA256)\s*=\s*([a-fA-F0-9]{64})$", RegexOptions.IgnoreCase);
                if (dgst.Success) return dgst.Groups[1].Value;
            }
            var gnu = Regex.Match(plain, @"^([a-fA-F0-9]{64})\s+\*?(?:\./)?(.+)$");
            if (gnu.Success && gnu.Groups[2].Value.Equals(asset.Name, StringComparison.Ordinal)) return gnu.Groups[1].Value;
            var openssl = Regex.Match(plain, @"^SHA(?:2-)?256\s*\((.+)\)\s*=\s*([a-fA-F0-9]{64})$", RegexOptions.IgnoreCase);
            if (openssl.Success && openssl.Groups[1].Value.Equals(asset.Name, StringComparison.Ordinal)) return openssl.Groups[2].Value;
        }
        return null;
    }

    private async Task DownloadFileAsync(string url, string destinationPath, IProgress<double>? progress, CancellationToken ct)
    {
        using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? -1L;
        await using var contentStream = await response.Content.ReadAsStreamAsync(ct);
        await using var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

        var buffer = new byte[81920];
        long totalRead = 0;
        int read;
        while ((read = await contentStream.ReadAsync(buffer, ct)) > 0)
        {
            await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
            totalRead += read;
            if (totalBytes > 0)
                progress?.Report((double)totalRead / totalBytes);
        }
    }

    private async Task SaveMetadataAsync(string coreId, CorePackageMetadata metadata, CancellationToken ct)
    {
        var coreDir = GetCoreDirectory(coreId);
        Directory.CreateDirectory(coreDir);
        var metadataFile = GetMetadataFile(coreId);
        var tempFile = metadataFile + "." + Guid.NewGuid().ToString("N") + ".tmp";

        metadata.Events = metadata.Events.OrderByDescending(e => e.OccurredAt).Take(100).OrderBy(e => e.OccurredAt).ToList();
        var json = JsonSerializer.Serialize(metadata, JsonOptions);
        await File.WriteAllTextAsync(tempFile, json, ct);
        File.Move(tempFile, metadataFile, overwrite: true);
    }

    private static void AddEvent(CorePackageMetadata meta, CorePackageEventType eventType, string? version, string message)
    {
        meta.Events.Add(new CorePackageEvent
        {
            EventType = eventType,
            CoreId = meta.CoreId,
            Version = version,
            Message = message,
            OccurredAt = DateTime.UtcNow
        });
    }

    private static TargetCpuArchitecture DetectArchitecture()
    {
        return System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.Arm64 => TargetCpuArchitecture.Arm64,
            System.Runtime.InteropServices.Architecture.X86 => TargetCpuArchitecture.X86,
            _ => TargetCpuArchitecture.X64
        };
    }

    private static string SanitizeVersion(string version)
    {
        var cleaned = string.Join("_", version.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        return string.IsNullOrWhiteSpace(cleaned) ? "unknown" : cleaned.TrimStart('v', 'V');
    }

    private string GetCoreDirectory(string coreId) => Path.Combine(_runtimeCoresDirectory, coreId);
    private string GetVersionsDirectory(string coreId) => Path.Combine(GetCoreDirectory(coreId), "versions");
    private string GetStagingDirectory(string coreId) => Path.Combine(GetCoreDirectory(coreId), "staging");
    private string GetMetadataFile(string coreId) => Path.Combine(GetCoreDirectory(coreId), "current.json");
}
