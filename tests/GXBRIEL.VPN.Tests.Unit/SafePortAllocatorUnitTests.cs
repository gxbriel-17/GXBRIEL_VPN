using GXBRIEL.VPN.Infrastructure.Health;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class SafePortAllocatorUnitTests
{
    private readonly SafePortAllocator _allocator = new();

    [Fact]
    public async Task AllocatePortPairAsync_AllocatesDistinctNonZeroPorts()
    {
        var (socksPort, httpPort) = await _allocator.AllocatePortPairAsync();

        Assert.True(socksPort > 1024, $"Socks port {socksPort} should be > 1024");
        Assert.True(httpPort > 1024, $"Http port {httpPort} should be > 1024");
        Assert.NotEqual(socksPort, httpPort);

        _allocator.ReleasePortPair(socksPort, httpPort);
    }

    [Fact]
    public async Task AllocatePortPairAsync_ConcurrentAllocations_NeverCollides()
    {
        var tasks = Enumerable.Range(0, 20).Select(_ => _allocator.AllocatePortPairAsync()).ToList();
        var results = await Task.WhenAll(tasks);

        var allPorts = new HashSet<int>();
        foreach (var (socksPort, httpPort) in results)
        {
            Assert.True(allPorts.Add(socksPort), $"Port collision detected: {socksPort}");
            Assert.True(allPorts.Add(httpPort), $"Port collision detected: {httpPort}");
        }

        foreach (var (socksPort, httpPort) in results)
        {
            _allocator.ReleasePortPair(socksPort, httpPort);
        }
    }
}
