using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.CoreAdapters.Routing;

public sealed class RoutingConfigCompiler : IRoutingConfigCompiler
{
    public Task<RoutingCompilationResult> CompileXrayRoutingAsync(RoutingProfile profile, ConnectionMode mode, CancellationToken ct = default)
    {
        var result = XrayRoutingCompiler.Compile(profile, mode);
        return Task.FromResult(result);
    }

    public Task<RoutingCompilationResult> CompileSingBoxRoutingAsync(RoutingProfile profile, ConnectionMode mode, CancellationToken ct = default)
    {
        var result = SingBoxRoutingCompiler.Compile(profile, mode);
        return Task.FromResult(result);
    }
}
