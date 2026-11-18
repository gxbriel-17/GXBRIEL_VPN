using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using GXBRIEL.VPN.Application.Contracts;

namespace GXBRIEL.VPN.Infrastructure.Health;

public sealed class SafePortAllocator : IPortAllocator
{
    private static readonly ConcurrentDictionary<int, byte> ActivePorts = new();
    private static readonly ConcurrentDictionary<(int SocksPort, int HttpPort), List<int>> AllocatedBlocks = new();
    private static readonly object AllocationLock = new();
    private static int _nextPort = 20000;
    private const int MinPort = 20000;
    private const int MaxPort = 60000;

    public Task<(int SocksPort, int HttpPort)> AllocatePortPairAsync(CancellationToken ct = default)
    {
        lock (AllocationLock)
        {
            ct.ThrowIfCancellationRequested();
            // Allocate 4 contiguous ports: [0]=Socks, [1]=Http, [2]=Spare, [3]=Api (Http + 2)
            var ports = AllocateContiguousPortsInternal(4);
            var pair = (ports[0], ports[1]);
            AllocatedBlocks[pair] = ports;
            return Task.FromResult(pair);
        }
    }

    public void ReleasePortPair(int socksPort, int httpPort)
    {
        var pair = (socksPort, httpPort);
        if (AllocatedBlocks.TryRemove(pair, out var block))
        {
            foreach (var port in block)
            {
                ActivePorts.TryRemove(port, out _);
            }
        }
        else
        {
            ActivePorts.TryRemove(socksPort, out _);
            ActivePorts.TryRemove(httpPort, out _);
            if (httpPort > 0)
            {
                ActivePorts.TryRemove(httpPort + 2, out _);
            }
        }
    }

    public Task<IReadOnlyList<int>> AllocatePortsAsync(int count, CancellationToken ct = default)
    {
        lock (AllocationLock)
        {
            ct.ThrowIfCancellationRequested();
            var ports = AllocatePortsInternal(count);
            return Task.FromResult<IReadOnlyList<int>>(ports);
        }
    }

    public void ReleasePorts(IEnumerable<int> ports)
    {
        foreach (var port in ports)
        {
            ActivePorts.TryRemove(port, out _);
        }
    }

    private static List<int> AllocateContiguousPortsInternal(int count)
    {
        var (usedEndpoints, usedConnections) = GetActiveNetworkPorts();
        for (var search = 0; search < (MaxPort - MinPort); search++)
        {
            _nextPort++;
            if (_nextPort + count >= MaxPort)
            {
                _nextPort = MinPort;
            }

            var startPort = _nextPort;
            var isClean = true;
            for (var offset = 0; offset < count; offset++)
            {
                var p = startPort + offset;
                if (ActivePorts.ContainsKey(p) || usedEndpoints.Contains(p) || usedConnections.Contains(p))
                {
                    isClean = false;
                    _nextPort = p;
                    break;
                }
            }

            if (isClean)
            {
                var block = new List<int>(count);
                for (var offset = 0; offset < count; offset++)
                {
                    var p = startPort + offset;
                    ActivePorts.TryAdd(p, 0);
                    block.Add(p);
                }
                _nextPort = startPort + count - 1;
                return block;
            }
        }

        throw new InvalidOperationException($"Unable to allocate {count} clean contiguous ports in range [{MinPort}..{MaxPort}].");
    }

    private static List<int> AllocatePortsInternal(int count)
    {
        var (usedEndpoints, usedConnections) = GetActiveNetworkPorts();
        var allocated = new List<int>(count);

        for (var i = 0; i < count; i++)
        {
            var found = false;
            for (var search = 0; search < (MaxPort - MinPort); search++)
            {
                _nextPort++;
                if (_nextPort >= MaxPort)
                {
                    _nextPort = MinPort;
                }

                var port = _nextPort;
                if (ActivePorts.ContainsKey(port)) continue;
                if (usedEndpoints.Contains(port)) continue;
                if (usedConnections.Contains(port)) continue;
                if (allocated.Contains(port)) continue;

                ActivePorts.TryAdd(port, 0);
                allocated.Add(port);
                found = true;
                break;
            }

            if (!found)
            {
                throw new InvalidOperationException($"Unable to allocate {count} clean ports in range [{MinPort}..{MaxPort}].");
            }
        }

        return allocated;
    }

    private static (HashSet<int> Endpoints, HashSet<int> Connections) GetActiveNetworkPorts()
    {
        var endpoints = new HashSet<int>();
        var connections = new HashSet<int>();

        try
        {
            var ipProperties = IPGlobalProperties.GetIPGlobalProperties();
            foreach (var ep in ipProperties.GetActiveTcpListeners())
            {
                endpoints.Add(ep.Port);
            }
            foreach (var ep in ipProperties.GetActiveUdpListeners())
            {
                endpoints.Add(ep.Port);
            }
            foreach (var conn in ipProperties.GetActiveTcpConnections())
            {
                connections.Add(conn.LocalEndPoint.Port);
            }
        }
        catch
        {
            // Ignore if OS does not allow query
        }

        return (endpoints, connections);
    }
}
