using GXBRIEL.VPN.Application.Contracts;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.Application.Routing;

public class RoutingResourceProvider : IRoutingResourceProvider
{
    private readonly ILogger<RoutingResourceProvider> _logger;
    private readonly string _baseResourceDirectory;

    public RoutingResourceProvider(ILogger<RoutingResourceProvider> logger, string? baseResourceDir = null)
    {
        _logger = logger;
        _baseResourceDirectory = baseResourceDir ?? FindResourceRoot();
    }

    public string GetResourceDirectory() => _baseResourceDirectory;

    public bool IsGeoIpAvailable()
    {
        var paths = GetCandidatePaths("geoip.dat");
        return paths.Any(File.Exists);
    }

    public bool IsGeoSiteAvailable()
    {
        var paths = GetCandidatePaths("geosite.dat");
        return paths.Any(File.Exists);
    }

    public bool IsMmdbAvailable()
    {
        var paths = GetCandidatePaths("Country.mmdb");
        return paths.Any(File.Exists);
    }

    public bool IsSrsAvailable(string srsName)
    {
        if (string.IsNullOrWhiteSpace(srsName)) return false;
        var fileName = srsName.EndsWith(".srs", StringComparison.OrdinalIgnoreCase) ? srsName : $"{srsName}.srs";
        var srsDir = Path.Combine(_baseResourceDirectory, "assets", "srss");
        if (File.Exists(Path.Combine(srsDir, fileName))) return true;

        var altSrsDir = Path.Combine(_baseResourceDirectory, "srss");
        return File.Exists(Path.Combine(altSrsDir, fileName));
    }

    public IReadOnlyList<string> GetAvailableSrsFiles()
    {
        var srsDir = Path.Combine(_baseResourceDirectory, "assets", "srss");
        if (!Directory.Exists(srsDir))
        {
            srsDir = Path.Combine(_baseResourceDirectory, "srss");
        }

        if (!Directory.Exists(srsDir)) return Array.Empty<string>();

        return Directory.GetFiles(srsDir, "*.srs")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(f => !string.IsNullOrEmpty(f))
            .ToList()!;
    }

    private IEnumerable<string> GetCandidatePaths(string fileName)
    {
        yield return Path.Combine(_baseResourceDirectory, "resources", fileName);
        yield return Path.Combine(_baseResourceDirectory, "assets", fileName);
        yield return Path.Combine(_baseResourceDirectory, fileName);
        yield return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "runtime", "resources", fileName);
        yield return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "runtime", "assets", fileName);
        yield return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", fileName);
        yield return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, fileName);

        var xrayVersions = Path.Combine(_baseResourceDirectory, "cores", "xray", "versions");
        if (Directory.Exists(xrayVersions))
        {
            foreach (var dir in Directory.GetDirectories(xrayVersions))
            {
                yield return Path.Combine(dir, fileName);
            }
        }
    }

    private static string FindResourceRoot()
    {
        var current = AppDomain.CurrentDomain.BaseDirectory;
        while (!string.IsNullOrEmpty(current))
        {
            if (Directory.Exists(Path.Combine(current, "runtime")))
            {
                return Path.Combine(current, "runtime");
            }
            var parent = Directory.GetParent(current);
            if (parent == null) break;
            current = parent.FullName;
        }

        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "runtime");
    }
}
