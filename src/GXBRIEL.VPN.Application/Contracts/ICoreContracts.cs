using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Contracts;

public interface ICoreAdapter
{
    string CoreId { get; }
    string DisplayName { get; }
    CoreCapabilities Capabilities { get; }
    CoreDefinition Definition { get; }

    bool Supports(ProxyProtocol protocol, TransportType transport, SecurityType security);
    bool Supports(ProxyNode node) =>
        Supports(node.Protocol, node.Transport, node.Security) &&
        (!node.Insecure || Capabilities.HasFlag(CoreCapabilities.InsecureTls));
    Task<string> GetVersionAsync(string binaryPath, CancellationToken ct = default);
    Task<(bool IsValid, string Output)> ValidateConfigAsync(string binaryPath, string configPath, CancellationToken ct = default);
    Task<string> GenerateClientConfigJsonAsync(ProxyNode node, int localSocksPort, int localHttpPort, CancellationToken ct = default);
    Task<string> GenerateClientConfigJsonAsync(ProxyNode node, int localSocksPort, int localHttpPort, RoutingProfile? profile, CancellationToken ct = default);
    Task<string> GenerateBatchClientConfigJsonAsync(IReadOnlyList<(ProxyNode Node, int Port)> nodePorts, CancellationToken ct = default);
    Task<string> GenerateTunConfigJsonAsync(ProxyNode node, TunOptions tunOptions, RoutingProfile? profile = null, CancellationToken ct = default);
    Task<string> GenerateTunConfigJsonAsync(ProxyNode node, TunOptions tunOptions, RoutingProfile? profile, int localSocksPort, int localHttpPort, int clashApiPort = 0, CancellationToken ct = default)
        => GenerateTunConfigJsonAsync(node, tunOptions, profile, ct);
}

public interface ICoreProcessManager : IAsyncDisposable, IDisposable
{
    bool IsRunning { get; }
    int? ProcessId { get; }
    string? CurrentCoreId { get; }
    string? CurrentConfigPath { get; }

    event EventHandler<int>? ProcessExited;
    event Action<string>? LogReceived;

    Task<bool> StartAsync(string coreId, string binaryPath, string runArguments, string workingDirectory, CancellationToken ct = default);
    Task StopAsync(int timeoutMs = 3000, CancellationToken ct = default);
}

public interface ICoreRegistry
{
    void RegisterDefinition(CoreDefinition definition);
    void RegisterAdapter(ICoreAdapter adapter);
    CoreDefinition? GetDefinition(string coreId);
    IReadOnlyList<CoreDefinition> GetAllDefinitions();
    ICoreAdapter? GetAdapter(string coreId);
    IReadOnlyList<ICoreAdapter> GetAllAdapters();
    IReadOnlyList<CoreDefinition> GetUniversalCores();
    IReadOnlyList<CoreDefinition> GetDedicatedCores();
}

public interface IProtocolCoreCompatibilityService
{
    IReadOnlyList<CoreDefinition> GetCompatibleDefinitions(ProxyNode node);
    IReadOnlyList<CoreDefinition> GetCompatibleDefinitions(ProxyProtocol protocol, TransportType transport, SecurityType security);
    bool IsCompatible(string coreId, ProxyNode node);
    bool IsCompatible(string coreId, ProxyProtocol protocol, TransportType transport, SecurityType security);
}

public sealed class CoreSelectionResult
{
    public CoreDefinition? PreferredCore { get; set; }
    public ICoreAdapter? PreferredAdapter { get; set; }
    public List<CoreDefinition> FallbackCores { get; set; } = [];
    public List<CoreDefinition> CompatibleCores { get; set; } = [];
    public bool IsSupported => PreferredCore != null;
    public string? Reason { get; set; }
}

public interface ICoreSelectionEngine
{
    CoreSelectionResult SelectCore(ProxyNode node, ConnectionMode mode, CorePreferences? preferences = null);
}

public interface ICoreAssetResolver
{
    CoreReleaseAsset? ResolveAsset(CoreDefinition definition, CoreReleaseInfo release, TargetOsPlatform platform, TargetCpuArchitecture architecture);
}

public interface ICoreReleaseProvider
{
    ReleaseProviderType ProviderType { get; }
    Task<CoreReleaseInfo?> GetLatestReleaseAsync(CoreDefinition definition, bool includePrereleases = false, CancellationToken ct = default);
    Task<IReadOnlyList<CoreReleaseInfo>> GetReleasesAsync(CoreDefinition definition, int maxCount = 10, CancellationToken ct = default);
}

public interface ICorePackageManager
{
    string RuntimeCoresDirectory { get; }
    Task InitializeAsync(CancellationToken ct = default);
    Task<IReadOnlyList<CorePackageMetadata>> GetAllPackageMetadataAsync(CancellationToken ct = default);
    Task<CorePackageMetadata?> GetPackageMetadataAsync(string coreId, CancellationToken ct = default);
    Task<CoreReleaseInfo?> CheckForUpdateAsync(string coreId, bool includePrereleases = false, CancellationToken ct = default);
    Task<CorePackageMetadata?> DiscoverInstalledAsync(string coreId, CancellationToken ct = default);
    Task<CorePackageMetadata?> DownloadCandidateAsync(string coreId, CoreDownloadMode mode = CoreDownloadMode.Auto, IProgress<double>? progress = null, CancellationToken ct = default);
    Task<bool> ValidateCandidateAsync(string coreId, CancellationToken ct = default);
    Task<bool> PromoteCandidateAsync(string coreId, CancellationToken ct = default);
    Task<bool> InstallOrUpdateAsync(string coreId, string? targetVersion = null, IProgress<double>? progress = null, CancellationToken ct = default);
    Task<bool> RollbackAsync(string coreId, CancellationToken ct = default);
    Task<bool> RepairAsync(string coreId, CancellationToken ct = default);
    Task<bool> RemoveAsync(string coreId, bool force = false, CancellationToken ct = default);
    Task<bool> PinVersionAsync(string coreId, string version, CancellationToken ct = default);
    Task<bool> VerifyInstallationAsync(string coreId, CancellationToken ct = default);
    string? GetCoreExecutablePath(string coreId);
    bool IsCoreInstalled(string coreId);
}

public interface IResourcePackageManager
{
    Task<IReadOnlyList<ResourcePackage>> GetPackagesAsync(CancellationToken ct = default);
    Task<ResourcePackage?> StageCandidateAsync(string resourceId, CancellationToken ct = default);
    Task<bool> ValidateCandidateAsync(string resourceId, CancellationToken ct = default);
    Task<bool> ActivateAsync(string resourceId, CancellationToken ct = default);
    Task<bool> RollbackAsync(string resourceId, CancellationToken ct = default);
}

public interface ICorePackageRepository
{
    Task SavePackageAsync(CorePackageMetadata m, CancellationToken ct = default);
    Task<CorePackageMetadata?> GetPackageAsync(string coreId, CancellationToken ct = default);
    Task<IReadOnlyList<CorePackageMetadata>> GetAllPackagesAsync(CancellationToken ct = default);
    Task SaveInstalledVersionAsync(string coreId, string version, string executablePath, bool selfTestPassed, string? selfTestOutput, bool isKnownGood, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetInstalledVersionsAsync(string coreId, CancellationToken ct = default);
    Task SaveEventAsync(CorePackageEvent evt, CancellationToken ct = default);
    Task<IReadOnlyList<CorePackageEvent>> GetEventsAsync(string? coreId = null, int limit = 50, CancellationToken ct = default);
    Task SaveResourcePackageAsync(ResourcePackage pkg, CancellationToken ct = default);
    Task<IReadOnlyList<ResourcePackage>> GetResourcePackagesAsync(CancellationToken ct = default);
}
