using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.Application.Contracts;

public interface IRoutingProfileRepository
{
    Task<IReadOnlyList<RoutingProfile>> GetAllProfilesAsync(CancellationToken ct = default);
    Task<RoutingProfile?> GetProfileByIdAsync(string id, CancellationToken ct = default);
    Task<RoutingProfile> GetDefaultProfileAsync(CancellationToken ct = default);
    Task SaveProfileAsync(RoutingProfile profile, CancellationToken ct = default);
    Task DeleteProfileAsync(string profileId, CancellationToken ct = default);
    Task SetDefaultProfileAsync(string profileId, CancellationToken ct = default);
    Task<IReadOnlyList<RoutingRule>> GetRulesByProfileIdAsync(string profileId, CancellationToken ct = default);
    Task SaveRuleAsync(RoutingRule rule, CancellationToken ct = default);
    Task DeleteRuleAsync(string ruleId, CancellationToken ct = default);
    Task SaveApplicationAsync(RoutingApplication app, CancellationToken ct = default);
    Task DeleteApplicationAsync(string appId, CancellationToken ct = default);
}

public interface IRoutingDecisionEngine
{
    RoutingDecision Evaluate(RoutingInput input, RoutingProfile profile);
    RoutingExplainResult ExplainRoute(string query, string? processName, RoutingProfile profile);
}

public interface IRoutingConfigCompiler
{
    Task<RoutingCompilationResult> CompileXrayRoutingAsync(RoutingProfile profile, ConnectionMode mode, CancellationToken ct = default);
    Task<RoutingCompilationResult> CompileSingBoxRoutingAsync(RoutingProfile profile, ConnectionMode mode, CancellationToken ct = default);
}

public interface IRoutingResourceProvider
{
    bool IsGeoIpAvailable();
    bool IsGeoSiteAvailable();
    bool IsMmdbAvailable();
    bool IsSrsAvailable(string srsName);
    string GetResourceDirectory();
    IReadOnlyList<string> GetAvailableSrsFiles();
}

public interface IApplicationDiscoveryService
{
    Task<IReadOnlyList<DiscoveredApplication>> GetRunningApplicationsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<DiscoveredApplication>> GetInstalledApplicationsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<DiscoveredApplication>> GetWellKnownApplicationsAsync(CancellationToken ct = default);
}

public interface ICuratedServiceStore
{
    IReadOnlyList<CuratedServiceGroup> GetAllServiceGroups();
    CuratedServiceGroup? GetServiceGroup(string groupId);
}
