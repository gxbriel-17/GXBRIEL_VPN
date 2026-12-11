using System.Text;
using FluentAssertions;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Parsers;
using GXBRIEL.VPN.Domain.Security;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public class ProxyUriParserTests
{
    [Fact]
    public void VlessParser_ValidRealityUri_ParsesSuccessfully()
    {
        const string uri = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com&fp=chrome&pbk=Z_y9o00L8lW1z6ZqL-_Yt5K8Z1jZgV-y71K1j1Z1j1Y&sid=12345678&type=tcp&flow=xtls-rprx-vision#Frankfurt-Reality";

        var success = VlessUriParser.TryParse(uri, out var node, out var error);

        success.Should().BeTrue(because: error);
        node.Should().NotBeNull();
        node!.Protocol.Should().Be(ProxyProtocol.Vless);
        node.Address.Should().Be("198.51.100.1");
        node.Port.Should().Be(443);
        node.UserId.Should().Be("b7449c23-7740-4286-905e-518f8e4e6f43");
        node.Security.Should().Be(SecurityType.Reality);
        node.Sni.Should().Be("yahoo.com");
        node.FingerprintTls.Should().Be("chrome");
        node.PublicKey.Should().Be("Z_y9o00L8lW1z6ZqL-_Yt5K8Z1jZgV-y71K1j1Z1j1Y");
        node.ShortId.Should().Be("12345678");
        node.Flow.Should().Be("xtls-rprx-vision");
        node.Remark.Should().Be("Frankfurt-Reality");
        node.Fingerprint.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void VmessParser_StandardJsonBase64_ParsesSuccessfully()
    {
        var json = """
            {
                "v": "2",
                "ps": "Tokyo-VMess",
                "add": "tokyo.node.example.com",
                "port": 443,
                "id": "e9b28bf9-6b3a-4467-8cfb-60a373b50c11",
                "aid": 0,
                "scy": "auto",
                "net": "ws",
                "type": "none",
                "host": "tokyo.node.example.com",
                "path": "/ws-path",
                "tls": "tls",
                "sni": "tokyo.node.example.com",
                "fp": "chrome"
            }
            """;
        var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        var uri = $"vmess://{base64}";

        var success = VmessUriParser.TryParse(uri, out var node, out var error);

        success.Should().BeTrue(because: error);
        node.Should().NotBeNull();
        node!.Protocol.Should().Be(ProxyProtocol.Vmess);
        node.Address.Should().Be("tokyo.node.example.com");
        node.Port.Should().Be(443);
        node.UserId.Should().Be("e9b28bf9-6b3a-4467-8cfb-60a373b50c11");
        node.Transport.Should().Be(TransportType.Ws);
        node.Security.Should().Be(SecurityType.Tls);
        node.Path.Should().Be("/ws-path");
        node.Remark.Should().Be("Tokyo-VMess");
        node.Fingerprint.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void VmessParser_HeaderTypeAndInsecure_PreservesRuntimeSignificantOptions()
    {
        var json = """
            {
                "v": "2",
                "ps": "VMess-KCP",
                "add": "vmess.example.com",
                "port": 443,
                "id": "e9b28bf9-6b3a-4467-8cfb-60a373b50c11",
                "aid": 4,
                "scy": "auto",
                "net": "kcp",
                "type": "wechat-video",
                "tls": "tls",
                "sni": "front.example.com",
                "allowInsecure": 1
            }
            """;
        var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        var uri = $"vmess://{base64}";

        var success = VmessUriParser.TryParse(uri, out var node, out var error);

        success.Should().BeTrue(because: error);
        node.Should().NotBeNull();
        node!.Transport.Should().Be(TransportType.Kcp);
        node.AlterId.Should().Be(4);
        node.HeaderType.Should().Be("wechat-video");
        node.Insecure.Should().BeTrue();
    }

    [Fact]
    public void TrojanParser_StandardUri_ParsesSuccessfully()
    {
        const string uri = "trojan://securepassword123@trojan.example.com:443?sni=trojan.example.com&security=tls&type=tcp#London-Trojan";

        var success = TrojanUriParser.TryParse(uri, out var node, out var error);

        success.Should().BeTrue(because: error);
        node.Should().NotBeNull();
        node!.Protocol.Should().Be(ProxyProtocol.Trojan);
        node.Address.Should().Be("trojan.example.com");
        node.Port.Should().Be(443);
        node.Password.Should().Be("securepassword123");
        node.Security.Should().Be(SecurityType.Tls);
        node.Sni.Should().Be("trojan.example.com");
        node.Remark.Should().Be("London-Trojan");
        node.Fingerprint.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ShadowsocksParser_SIP002AndLegacy_ParsesSuccessfully()
    {
        // 1. SIP002 format
        var sip002UserInfo = Convert.ToBase64String(Encoding.UTF8.GetBytes("aes-256-gcm:mypassword"));
        var sip002Uri = $"ss://{sip002UserInfo}@ss.example.com:8388/?plugin=v2ray-plugin%3Bserver#Berlin-SS-SIP002";

        var success1 = ShadowsocksUriParser.TryParse(sip002Uri, out var node1, out var error1);
        success1.Should().BeTrue(because: error1);
        node1!.Protocol.Should().Be(ProxyProtocol.Shadowsocks);
        node1.Address.Should().Be("ss.example.com");
        node1.Port.Should().Be(8388);
        node1.Password.Should().Be("mypassword");
        node1.SsMethod.Should().Be("aes-256-gcm");
        node1.Remark.Should().Be("Berlin-SS-SIP002");

        // 2. Legacy format
        var legacyPayload = Convert.ToBase64String(Encoding.UTF8.GetBytes("chacha20-ietf-poly1305:secretkey@198.51.100.5:8443"));
        var legacyUri = $"ss://{legacyPayload}#Legacy-SS";

        var success2 = ShadowsocksUriParser.TryParse(legacyUri, out var node2, out var error2);
        success2.Should().BeTrue(because: error2);
        node2!.Protocol.Should().Be(ProxyProtocol.Shadowsocks);
        node2.Address.Should().Be("198.51.100.5");
        node2.Port.Should().Be(8443);
        node2.Password.Should().Be("secretkey");
        node2.SsMethod.Should().Be("chacha20-ietf-poly1305");
        node2.Remark.Should().Be("Legacy-SS");
    }

    [Fact]
    public void FingerprintV2_ReorderedQueryParameters_ProduceIdenticalFingerprint()
    {
        const string uri1 = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com&fp=chrome&pbk=Z_y9o00L8lW1z6ZqL-_Yt5K8Z1jZgV-y71K1j1Z1j1Y&sid=12345678&type=tcp#Remark-A";
        const string uri2 = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?type=tcp&sid=12345678&pbk=Z_y9o00L8lW1z6ZqL-_Yt5K8Z1jZgV-y71K1j1Z1j1Y&fp=chrome&sni=yahoo.com&security=reality#Remark-B-CompletelyDifferent";

        VlessUriParser.TryParse(uri1, out var node1, out _);
        VlessUriParser.TryParse(uri2, out var node2, out _);

        node1!.Fingerprint.Should().Be(node2!.Fingerprint, because: "Reordered query parameters and different remarks must not alter connectivity identity fingerprint.");
    }

    [Fact]
    public void TuicParser_MissingUuid_FailsWithAppropriateError()
    {
        const string invalidUri = "tuic://@example.com:8443?congestion_control=bbr";
        var success = TuicUriParser.TryParse(invalidUri, out var node, out var error);

        success.Should().BeFalse();
        node.Should().BeNull();
        error.Should().Contain("UUID is missing");
    }

    [Fact]
    public void Hysteria2Parser_MissingPassword_FailsWithAppropriateError()
    {
        const string invalidUri = "hy2://example.com:8443?sni=example.com";
        var success = Hysteria2UriParser.TryParse(invalidUri, out var node, out var error);

        success.Should().BeFalse();
        node.Should().BeNull();
        error.Should().Contain("password");
    }

    [Fact]
    public void HysteriaLegacyParser_DoesNotMisclassifyV1AsHysteria2()
    {
        const string uri = "hysteria://example.com:443?protocol=udp&auth=secret&peer=cdn.example.com&upmbps=20&downmbps=80&alpn=hysteria&obfs=xplus&obfsParam=mask#Legacy";

        var parsed = ProxyUriParserRegistry.Default.TryParse(uri, out var node, out var error);

        parsed.Should().BeTrue(because: error);
        node.Should().NotBeNull();
        node!.Protocol.Should().Be(ProxyProtocol.Hysteria);
        node.Transport.Should().Be(TransportType.Quic);
        node.Password.Should().Be("secret");
        node.Sni.Should().Be("cdn.example.com");
        node.UpMbps.Should().Be(20);
        node.DownMbps.Should().Be(80);
        node.ObfsType.Should().Be("xplus");
        node.ObfsPassword.Should().Be("mask");
        node.IsRunnableByInstalledCore.Should().BeTrue();
    }

    [Theory]
    [InlineData("naive+https://user:pass@example.com:443#Naive", TransportType.Tcp)]
    [InlineData("naive+quic://user:pass@example.com:443#Naive-QUIC", TransportType.Quic)]
    public void NaiveParser_MapsCredentialsAndTransport(string uri, TransportType transport)
    {
        var parsed = ProxyUriParserRegistry.Default.TryParse(uri, out var node, out var error);

        parsed.Should().BeTrue(because: error);
        node.Should().NotBeNull();
        node!.Protocol.Should().Be(ProxyProtocol.Naive);
        node.Transport.Should().Be(transport);
        node.UserId.Should().Be("user");
        node.Password.Should().Be("pass");
        node.Security.Should().Be(SecurityType.Tls);
    }

    [Fact]
    public void Fingerprint_TuicDifferentPasswordSameUuid_ProducesDifferentFingerprints()
    {
        const string uri1 = "tuic://my-uuid:secret1@example.com:8443?congestion_control=bbr#Node1";
        const string uri2 = "tuic://my-uuid:secret2@example.com:8443?congestion_control=bbr#Node2";

        TuicUriParser.TryParse(uri1, out var node1, out _);
        TuicUriParser.TryParse(uri2, out var node2, out _);

        node1.Should().NotBeNull();
        node2.Should().NotBeNull();
        node1!.Fingerprint.Should().NotBe(node2!.Fingerprint, because: "Different passwords must alter the unique fingerprint to prevent deduplication collisions.");
    }

    [Fact]
    public void VlessParser_LeadingUtf8Bom_ParsesSuccessfully()
    {
        const string uriWithBom = "\uFEFFvless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&sni=yahoo.com#Node-BOM";
        var success = VlessUriParser.TryParse(uriWithBom, out var node, out var error);

        success.Should().BeTrue(because: error);
        node.Should().NotBeNull();
        node!.Address.Should().Be("198.51.100.1");
        node.Remark.Should().Be("Node-BOM");
    }

    [Fact]
    public void Registry_LeadingUtf8Bom_FindsParserAndParses()
    {
        const string uriWithBom = "\uFEFFtrojan://password123@198.51.100.2:443?sni=example.com#Trojan-BOM";
        var success = ProxyUriParserRegistry.Default.TryParse(uriWithBom, out var node, out var error);

        success.Should().BeTrue(because: error);
        node.Should().NotBeNull();
        node!.Protocol.Should().Be(ProxyProtocol.Trojan);
        node.Address.Should().Be("198.51.100.2");
        node.Remark.Should().Be("Trojan-BOM");
    }

    [Fact]
    public void VmessParser_StandardUriFormat_ParsesSuccessfully()
    {
        const string stdVmess = "vmess://e9b28bf9-6b3a-4467-8cfb-60a373b50c11@tokyo.node.example.com:443?security=tls&sni=tokyo.node.example.com&type=ws&path=/ws-path#Std-VMess";
        var success = VmessUriParser.TryParse(stdVmess, out var node, out var error);

        success.Should().BeTrue(because: error);
        node.Should().NotBeNull();
        node!.Protocol.Should().Be(ProxyProtocol.Vmess);
        node.Address.Should().Be("tokyo.node.example.com");
        node.Port.Should().Be(443);
        node.UserId.Should().Be("e9b28bf9-6b3a-4467-8cfb-60a373b50c11");
        node.Transport.Should().Be(TransportType.Ws);
        node.Path.Should().Be("/ws-path");
        node.Remark.Should().Be("Std-VMess");
    }

    [Fact]
    public void VlessParser_QueryAliases_ExtractsPeerAndSnakeCaseReality()
    {
        const string uri = "vless://b7449c23-7740-4286-905e-518f8e4e6f43@198.51.100.1:443?security=reality&peer=yahoo.com&public_key=my_pbk_123&short_id=1234&type=grpc&service_name=my_grpc_svc#Alias-Test";
        var success = VlessUriParser.TryParse(uri, out var node, out var error);

        success.Should().BeTrue(because: error);
        node.Should().NotBeNull();
        node!.Sni.Should().Be("yahoo.com");
        node.PublicKey.Should().Be("my_pbk_123");
        node.ShortId.Should().Be("1234");
        node.Transport.Should().Be(TransportType.Grpc);
        node.ServiceName.Should().Be("my_grpc_svc");
    }

    [Fact]
    public void ShadowsocksParser_V2RayPluginWebsocketTls_MapsToWsAndTls()
    {
        const string ssWithPlugin = "ss://YWVzLTEyOC1nY206cGFzc3dvcmQ=@198.51.100.3:8388/?plugin=v2ray-plugin%3Bmode%3Dwebsocket%3Bhost%3Dcdn.example.com%3Bpath%3D%2Fws%3Btls#SS-WS-TLS";
        var success = ShadowsocksUriParser.TryParse(ssWithPlugin, out var node, out var error);

        success.Should().BeTrue(because: error);
        node.Should().NotBeNull();
        node!.Protocol.Should().Be(ProxyProtocol.Shadowsocks);
        node.Transport.Should().Be(TransportType.Ws);
        node.Security.Should().Be(SecurityType.Tls);
        node.Host.Should().Be("cdn.example.com");
        node.Sni.Should().Be("cdn.example.com");
        node.Path.Should().Be("/ws");
    }
}
