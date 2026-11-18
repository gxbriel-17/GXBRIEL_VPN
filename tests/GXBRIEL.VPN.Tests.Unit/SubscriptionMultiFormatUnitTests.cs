using System.Diagnostics;
using System.Text;
using GXBRIEL.VPN.Application.Subscriptions;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public sealed class SubscriptionMultiFormatUnitTests
{
    private readonly SubscriptionParser _parser = new();

    [Fact]
    public void V2RayUriList_PlainAndBase64_ParsesAllProtocols()
    {
        var rawUris = string.Join("\n", new[]
        {
            "vless://11111111-1111-1111-1111-111111111111@vless.example.com:443?security=reality&sni=sni.example.com&pbk=pbk12345&sid=sid12345&type=tcp&flow=xtls-rprx-vision#VLESS-Node",
            "trojan://password123@trojan.example.com:443?sni=trojan.example.com#Trojan-Node",
            "hy2://hy2password@hy2.example.com:8443?sni=hy2.example.com&insecure=1&obfs=salamander&obfs-password=obfspwd#Hy2-Node",
            "tuic://tuic-uuid-1234:tuicpwd@tuic.example.com:8443?sni=tuic.example.com&congestion_control=bbr&udp_relay_mode=native&alpn=h3#TUIC-Node",
            "ss://YWVzLTEyOC1nY206cGFzc3dvcmQxMjM@ss.example.com:8388#SS-Node"
        });

        // Plain
        var plainResult = _parser.Parse(rawUris);
        Assert.Equal(SubscriptionFormat.V2RayUriList, plainResult.Format);
        Assert.Equal(5, plainResult.Nodes.Count);
        Assert.Equal(5, plainResult.TotalEntries);
        Assert.Contains(plainResult.Nodes, n => n.Protocol == ProxyProtocol.Vless);
        Assert.Contains(plainResult.Nodes, n => n.Protocol == ProxyProtocol.Trojan);
        Assert.Contains(plainResult.Nodes, n => n.Protocol == ProxyProtocol.Hysteria2);
        Assert.Contains(plainResult.Nodes, n => n.Protocol == ProxyProtocol.Tuic);
        Assert.Contains(plainResult.Nodes, n => n.Protocol == ProxyProtocol.Shadowsocks);

        // Base64
        var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(rawUris));
        var base64Result = _parser.Parse(base64);
        Assert.Equal(SubscriptionFormat.V2RayBase64, base64Result.Format);
        Assert.Equal(5, base64Result.Nodes.Count);
    }

    [Fact]
    public void ClashYaml_StandardAndProvider_ParsesCorrectly()
    {
        var clashYaml = @"
proxies:
  - name: 'Clash-VLESS'
    type: vless
    server: vless.example.com
    port: 443
    uuid: 11111111-1111-1111-1111-111111111111
    flow: xtls-rprx-vision
    tls: true
    servername: sni.example.com
    reality-opts:
      public-key: pbk12345
      short-id: sid12345
    client-fingerprint: chrome

  - name: 'Clash-Hysteria2'
    type: hysteria2
    server: hy2.example.com
    port: 8443
    password: hy2password
    sni: hy2.example.com
    skip-cert-verify: true
    obfs: salamander
    obfs-password: obfspwd
    up: 100
    down: 200

  - name: 'Clash-TUIC'
    type: tuic
    server: tuic.example.com
    port: 8443
    uuid: tuic-uuid-1234
    password: tuicpwd
    sni: tuic.example.com
    alpn: [h3]
    congestion-controller: bbr
    udp-relay-mode: native
";

        var result = _parser.Parse(clashYaml);
        Assert.Equal(SubscriptionFormat.ClashYaml, result.Format);
        Assert.Equal(3, result.Nodes.Count);

        var vless = result.Nodes.First(n => n.Protocol == ProxyProtocol.Vless);
        Assert.Equal("vless.example.com", vless.Address);
        Assert.Equal(443, vless.Port);
        Assert.Equal(SecurityType.Reality, vless.Security);
        Assert.Equal("pbk12345", vless.PublicKey);
        Assert.Equal("sid12345", vless.ShortId);

        var hy2 = result.Nodes.First(n => n.Protocol == ProxyProtocol.Hysteria2);
        Assert.Equal("hy2.example.com", hy2.Address);
        Assert.Equal(8443, hy2.Port);
        Assert.Equal("hy2password", hy2.Password);
        Assert.True(hy2.Insecure);
        Assert.Equal("salamander", hy2.ObfsType);
        Assert.Equal("obfspwd", hy2.ObfsPassword);

        var tuic = result.Nodes.First(n => n.Protocol == ProxyProtocol.Tuic);
        Assert.Equal("tuic.example.com", tuic.Address);
        Assert.Equal("tuic-uuid-1234", tuic.UserId);
        Assert.Equal("tuicpwd", tuic.Password);
        Assert.Equal("bbr", tuic.CongestionControl);
        Assert.Equal("native", tuic.UdpRelayMode);
    }

    [Fact]
    public void SingBoxJson_ParsesOnlyProxyOutbounds_FiltersNonProxies()
    {
        var singBoxJson = @"{
  ""outbounds"": [
    {
      ""type"": ""direct"",
      ""tag"": ""direct-out""
    },
    {
      ""type"": ""block"",
      ""tag"": ""block-out""
    },
    {
      ""type"": ""dns"",
      ""tag"": ""dns-out""
    },
    {
      ""type"": ""selector"",
      ""tag"": ""select-out"",
      ""outbounds"": [""proxy-1"", ""proxy-2""]
    },
    {
      ""type"": ""urltest"",
      ""tag"": ""auto-out"",
      ""outbounds"": [""proxy-1"", ""proxy-2""]
    },
    {
      ""type"": ""vless"",
      ""tag"": ""SingBox-VLESS"",
      ""server"": ""vless.example.com"",
      ""server_port"": 443,
      ""uuid"": ""11111111-1111-1111-1111-111111111111"",
      ""flow"": ""xtls-rprx-vision"",
      ""tls"": {
        ""enabled"": true,
        ""server_name"": ""sni.example.com"",
        ""reality"": {
          ""enabled"": true,
          ""public_key"": ""pbk12345"",
          ""short_id"": ""sid12345""
        },
        ""utls"": {
          ""enabled"": true,
          ""fingerprint"": ""chrome""
        }
      }
    },
    {
      ""type"": ""hysteria2"",
      ""tag"": ""SingBox-Hysteria2"",
      ""server"": ""hy2.example.com"",
      ""server_port"": 8443,
      ""password"": ""hy2password"",
      ""tls"": {
        ""enabled"": true,
        ""server_name"": ""hy2.example.com"",
        ""insecure"": true
      },
      ""obfs"": {
        ""type"": ""salamander"",
        ""password"": ""obfspwd""
      },
      ""up_mbps"": 100,
      ""down_mbps"": 200
    },
    {
      ""type"": ""tuic"",
      ""tag"": ""SingBox-TUIC"",
      ""server"": ""tuic.example.com"",
      ""server_port"": 8443,
      ""uuid"": ""tuic-uuid-1234"",
      ""password"": ""tuicpwd"",
      ""congestion_control"": ""bbr"",
      ""udp_relay_mode"": ""native"",
      ""tls"": {
        ""enabled"": true,
        ""server_name"": ""tuic.example.com"",
        ""alpn"": [""h3""]
      }
    }
  ]
}";

        var result = _parser.Parse(singBoxJson);
        Assert.Equal(SubscriptionFormat.SingBoxJson, result.Format);
        Assert.Equal(3, result.Nodes.Count);
        Assert.Contains(result.Nodes, n => n.Protocol == ProxyProtocol.Vless && n.Remark == "SingBox-VLESS");
        Assert.Contains(result.Nodes, n => n.Protocol == ProxyProtocol.Hysteria2 && n.Remark == "SingBox-Hysteria2");
        Assert.Contains(result.Nodes, n => n.Protocol == ProxyProtocol.Tuic && n.Remark == "SingBox-TUIC");
    }

    [Fact]
    public void GxbrielJson_ParsesPortableExportWithRuntimeFields()
    {
        var gxbrielJson = @"{
  ""format"": ""gxbriel-vpn-nodes-v1"",
  ""nodes"": [
    {
      ""protocol"": ""Vless"",
      ""displayName"": ""GX-VLESS-Reality"",
      ""address"": ""vless.example.com"",
      ""port"": 443,
      ""userId"": ""11111111-1111-1111-1111-111111111111"",
      ""security"": ""Reality"",
      ""flow"": ""xtls-rprx-vision"",
      ""transport"": ""Xhttp"",
      ""sni"": ""sni.example.com"",
      ""fingerprintTls"": ""chrome"",
      ""publicKey"": ""pbk12345"",
      ""shortId"": ""sid12345"",
      ""spiderX"": ""/spider"",
      ""path"": ""/xhttp"",
      ""host"": ""cdn.example.com"",
      ""headerType"": ""packet-up"",
      ""insecure"": true,
      ""countryCode"": ""NL""
    }
  ]
}";

        var result = _parser.Parse(gxbrielJson);

        Assert.Equal(SubscriptionFormat.SingBoxJson, result.Format);
        var node = Assert.Single(result.Nodes);
        Assert.Equal(ProxyProtocol.Vless, node.Protocol);
        Assert.Equal("vless.example.com", node.Address);
        Assert.Equal(TransportType.Xhttp, node.Transport);
        Assert.Equal(SecurityType.Reality, node.Security);
        Assert.Equal("chrome", node.FingerprintTls);
        Assert.Equal("pbk12345", node.PublicKey);
        Assert.Equal("sid12345", node.ShortId);
        Assert.Equal("/spider", node.SpiderX);
        Assert.Equal("packet-up", node.HeaderType);
        Assert.True(node.Insecure);
        Assert.Equal("NL", node.CountryCode);
        Assert.False(string.IsNullOrWhiteSpace(node.Fingerprint));
    }

    [Fact]
    public void CrossFormatEquivalence_VlessReality_ProducesIdenticalFingerprint()
    {
        var vlessUri = "vless://11111111-1111-1111-1111-111111111111@vless.example.com:443?security=reality&sni=sni.example.com&fp=chrome&pbk=pbk12345&sid=sid12345&type=tcp&flow=xtls-rprx-vision#Remark-A";
        
        var clashYaml = @"
proxies:
  - name: 'Remark-B'
    type: vless
    server: vless.example.com
    port: 443
    uuid: 11111111-1111-1111-1111-111111111111
    flow: xtls-rprx-vision
    tls: true
    servername: sni.example.com
    client-fingerprint: chrome
    reality-opts:
      public-key: pbk12345
      short-id: sid12345
";

        var singBoxJson = @"{
  ""outbounds"": [
    {
      ""type"": ""vless"",
      ""tag"": ""Remark-C"",
      ""server"": ""vless.example.com"",
      ""server_port"": 443,
      ""uuid"": ""11111111-1111-1111-1111-111111111111"",
      ""flow"": ""xtls-rprx-vision"",
      ""tls"": {
        ""enabled"": true,
        ""server_name"": ""sni.example.com"",
        ""reality"": {
          ""enabled"": true,
          ""public_key"": ""pbk12345"",
          ""short_id"": ""sid12345""
        },
        ""utls"": {
          ""enabled"": true,
          ""fingerprint"": ""chrome""
        }
      }
    }
  ]
}";

        var nodeUri = _parser.Parse(vlessUri).Nodes.Single();
        var nodeClash = _parser.Parse(clashYaml).Nodes.Single();
        var nodeSingBox = _parser.Parse(singBoxJson).Nodes.Single();

        Assert.Equal(nodeUri.Fingerprint, nodeClash.Fingerprint);
        Assert.Equal(nodeUri.Fingerprint, nodeSingBox.Fingerprint);
    }

    [Fact]
    public void CrossFormatEquivalence_Hysteria2_ProducesIdenticalFingerprint()
    {
        var hy2Uri = "hy2://hy2password@hy2.example.com:8443?sni=hy2.example.com&insecure=1&obfs=salamander&obfs-password=obfspwd#Remark-A";

        var clashYaml = @"
proxies:
  - name: 'Remark-B'
    type: hysteria2
    server: hy2.example.com
    port: 8443
    password: hy2password
    sni: hy2.example.com
    skip-cert-verify: true
    obfs: salamander
    obfs-password: obfspwd
";

        var singBoxJson = @"{
  ""outbounds"": [
    {
      ""type"": ""hysteria2"",
      ""tag"": ""Remark-C"",
      ""server"": ""hy2.example.com"",
      ""server_port"": 8443,
      ""password"": ""hy2password"",
      ""tls"": {
        ""enabled"": true,
        ""server_name"": ""hy2.example.com"",
        ""insecure"": true
      },
      ""obfs"": {
        ""type"": ""salamander"",
        ""password"": ""obfspwd""
      }
    }
  ]
}";

        var nodeUri = _parser.Parse(hy2Uri).Nodes.Single();
        var nodeClash = _parser.Parse(clashYaml).Nodes.Single();
        var nodeSingBox = _parser.Parse(singBoxJson).Nodes.Single();

        Assert.Equal(nodeUri.Fingerprint, nodeClash.Fingerprint);
        Assert.Equal(nodeUri.Fingerprint, nodeSingBox.Fingerprint);
    }

    [Fact]
    public void CrossFormatEquivalence_TUIC_ProducesIdenticalFingerprint()
    {
        var tuicUri = "tuic://tuic-uuid-1234:tuicpwd@tuic.example.com:8443?sni=tuic.example.com&congestion_control=bbr&udp_relay_mode=native&alpn=h3#Remark-A";

        var clashYaml = @"
proxies:
  - name: 'Remark-B'
    type: tuic
    server: tuic.example.com
    port: 8443
    uuid: tuic-uuid-1234
    password: tuicpwd
    sni: tuic.example.com
    alpn: [h3]
    congestion-controller: bbr
    udp-relay-mode: native
";

        var singBoxJson = @"{
  ""outbounds"": [
    {
      ""type"": ""tuic"",
      ""tag"": ""Remark-C"",
      ""server"": ""tuic.example.com"",
      ""server_port"": 8443,
      ""uuid"": ""tuic-uuid-1234"",
      ""password"": ""tuicpwd"",
      ""congestion_control"": ""bbr"",
      ""udp_relay_mode"": ""native"",
      ""tls"": {
        ""enabled"": true,
        ""server_name"": ""tuic.example.com"",
        ""alpn"": [""h3""]
      }
    }
  ]
}";

        var nodeUri = _parser.Parse(tuicUri).Nodes.Single();
        var nodeClash = _parser.Parse(clashYaml).Nodes.Single();
        var nodeSingBox = _parser.Parse(singBoxJson).Nodes.Single();

        Assert.Equal(nodeUri.Fingerprint, nodeClash.Fingerprint);
        Assert.Equal(nodeUri.Fingerprint, nodeSingBox.Fingerprint);
    }

    [Fact]
    public void YamlBomb_AndRecursion_HandledSafelyWithoutCrash()
    {
        // Billion Laughs style alias bomb in YAML
        var yamlBomb = @"
a: &a [""lol"",""lol"",""lol"",""lol"",""lol"",""lol"",""lol"",""lol"",""lol""]
b: &b [*a,*a,*a,*a,*a,*a,*a,*a,*a]
c: &c [*b,*b,*b,*b,*b,*b,*b,*b,*b]
proxies:
  - name: 'safe-node'
    type: trojan
    server: trojan.example.com
    port: 443
    password: pass
";
        var result = _parser.Parse(yamlBomb);
        Assert.NotNull(result);
        Assert.True(result.Nodes.Count >= 0);
    }

    [Fact]
    public void ScaleBenchmark_5000Nodes_ParsesWithinSla()
    {
        var sb = new StringBuilder();
        sb.AppendLine("proxies:");
        for (int i = 0; i < 5000; i++)
        {
            sb.AppendLine($"  - name: 'node-{i}'");
            sb.AppendLine("    type: hysteria2");
            sb.AppendLine($"    server: host-{i}.example.com");
            sb.AppendLine($"    port: {1000 + (i % 50000)}");
            sb.AppendLine($"    password: pass-{i}");
            sb.AppendLine($"    sni: host-{i}.example.com");
        }

        var yaml = sb.ToString();
        var sw = Stopwatch.StartNew();
        var result = _parser.Parse(yaml);
        sw.Stop();

        Assert.Equal(5000, result.Nodes.Count);
        // Ensure parsing 5000 nodes completes in under 3 seconds
        Assert.True(sw.ElapsedMilliseconds < 3000, $"Parsing 5000 nodes took {sw.ElapsedMilliseconds}ms (exceeded SLA)");
    }
}
