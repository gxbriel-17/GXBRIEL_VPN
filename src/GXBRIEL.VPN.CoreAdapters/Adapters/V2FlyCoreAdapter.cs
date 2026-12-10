using System.Text.Json.Nodes;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.CoreAdapters.Registry;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;

namespace GXBRIEL.VPN.CoreAdapters.Adapters;

/// <summary>V2Fly's v4 JSON schema shares the basic transports and routing schema with Xray.</summary>
public sealed class V2FlyCoreAdapter : ICoreAdapter
{
    private readonly XrayCoreAdapter _shared;
    public CoreDefinition Definition { get; }
    public string CoreId => Definition.Id;
    public string DisplayName => Definition.DisplayName;
    public CoreCapabilities Capabilities => Definition.Capabilities;

    public V2FlyCoreAdapter()
    {
        Definition = new CoreRegistry().GetDefinition("v2fly")!;
        _shared = new XrayCoreAdapter(Definition);
    }

    public bool Supports(ProxyProtocol protocol, TransportType transport, SecurityType security) =>
        Definition.Supports(protocol, transport, security);

    public bool Supports(ProxyNode node) => Supports(node.Protocol, node.Transport, node.Security);

    public Task<string> GetVersionAsync(string binaryPath, CancellationToken ct = default) => _shared.GetVersionAsync(binaryPath, ct);
    public Task<(bool IsValid, string Output)> ValidateConfigAsync(string binaryPath, string configPath, CancellationToken ct = default) =>
        _shared.ValidateConfigAsync(binaryPath, configPath, ct);

    public Task<string> GenerateClientConfigJsonAsync(ProxyNode node, int localSocksPort, int localHttpPort, CancellationToken ct = default) =>
        GenerateClientConfigJsonAsync(node, localSocksPort, localHttpPort, null, ct);

    public async Task<string> GenerateClientConfigJsonAsync(ProxyNode node, int localSocksPort, int localHttpPort, RoutingProfile? profile, CancellationToken ct = default)
    {
        EnsureSupported(node);
        return Normalize(await _shared.GenerateClientConfigJsonAsync(node, localSocksPort, localHttpPort, profile, ct));
    }

    public async Task<string> GenerateBatchClientConfigJsonAsync(IReadOnlyList<(ProxyNode Node, int Port)> nodePorts, CancellationToken ct = default)
    {
        foreach (var pair in nodePorts) EnsureSupported(pair.Node);
        return Normalize(await _shared.GenerateBatchClientConfigJsonAsync(nodePorts, ct));
    }

    public Task<string> GenerateTunConfigJsonAsync(ProxyNode node, TunOptions tunOptions, RoutingProfile? profile = null, CancellationToken ct = default) =>
        throw new NotSupportedException("V2Ray/V2Fly does not provide a TUN adapter in GXBRIEL_VPN. Use sing-box for TUN.");

    private void EnsureSupported(ProxyNode node)
    {
        if (!Supports(node.Protocol, node.Transport, node.Security) || !string.IsNullOrWhiteSpace(node.Flow))
            throw new NotSupportedException("This V2Fly adapter does not support REALITY, XTLS flow or this transport. Use Xray or sing-box for this node.");
    }

    private static string Normalize(string json)
    {
        var root = JsonNode.Parse(json)!.AsObject();
        foreach (var inbound in root["inbounds"]!.AsArray())
            if (inbound?["protocol"]?.GetValue<string>() == "mixed") inbound["protocol"] = "socks";
        foreach (var outbound in root["outbounds"]!.AsArray())
        {
            // Xray's uTLS fingerprint option is not part of V2Fly's legacy TLS schema.
            if (outbound?["streamSettings"]?["tlsSettings"] is JsonObject tls) tls.Remove("fingerprint");
            if (outbound?["streamSettings"]?["wsSettings"] is JsonObject ws) ws.Remove("host");
        }
        return root.ToJsonString();
    }
}
