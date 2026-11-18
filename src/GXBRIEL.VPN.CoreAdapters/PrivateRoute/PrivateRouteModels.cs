namespace GXBRIEL.VPN.CoreAdapters.PrivateRoute;

public sealed record PrivateRouteTorRuntime(
    string ExecutablePath,
    string DataDirectory,
    string? GeoIpPath = null,
    string? GeoIpv6Path = null);

public sealed record PrivateRouteConfigOptions(
    int MixedListenPort,
    PrivateRouteTorRuntime TorRuntime,
    bool BlockUdp = true,
    bool AllowLan = true,
    string RemoteDns = "https://1.1.1.1/dns-query",
    string? TunInterfaceName = null,
    string? TunInet4Address = "172.19.0.1/30");
