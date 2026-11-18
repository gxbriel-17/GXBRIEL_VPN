namespace GXBRIEL.VPN.Application.Contracts;

public sealed record TrafficSnapshot(
    long SessionBytesDownloaded,
    long SessionBytesUploaded,
    double DownlinkBytesPerSec,
    double UplinkBytesPerSec,
    bool IsSupported);

public interface ITrafficTelemetryProvider
{
    Task<TrafficSnapshot> GetLiveTrafficSnapshotAsync(string? coreId, int localHttpPort, int localSocksPort, string? binaryPath = null, CancellationToken ct = default);
    void ResetSession();
}
