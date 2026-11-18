using FluentAssertions;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Parsers;
using GXBRIEL.VPN.Domain.Security;
using Xunit;

namespace GXBRIEL.VPN.Tests.Unit;

public class VlessUriParserTests
{
    [Fact]
    public void TryParse_ValidVlessRealityUri_ReturnsCorrectProxyNode()
    {
        // Arrange
        const string uri = "vless://a1b2c3d4-e5f6-7890-abcd-ef1234567890@198.51.100.1:443?security=reality&sni=example.com&fp=chrome&pbk=fakePublicKey1234567890abcdef&sid=12345678&type=tcp&flow=xtls-rprx-vision#Frankfurt-DE";

        // Act
        var success = VlessUriParser.TryParse(uri, out var node, out var error);

        // Assert
        success.Should().BeTrue();
        error.Should().BeNull();
        node.Should().NotBeNull();
        node!.Protocol.Should().Be(ProxyProtocol.Vless);
        node.Address.Should().Be("198.51.100.1");
        node.Port.Should().Be(443);
        node.UserId.Should().Be("a1b2c3d4-e5f6-7890-abcd-ef1234567890");
        node.Security.Should().Be(SecurityType.Reality);
        node.Sni.Should().Be("example.com");
        node.FingerprintTls.Should().Be("chrome");
        node.PublicKey.Should().Be("fakePublicKey1234567890abcdef");
        node.ShortId.Should().Be("12345678");
        node.Flow.Should().Be("xtls-rprx-vision");
        node.Transport.Should().Be(TransportType.Tcp);
        node.Remark.Should().Be("Frankfurt-DE");
        node.Fingerprint.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryParse_DifferentRemarks_YieldSameDeterministicFingerprint()
    {
        // Arrange
        const string uri1 = "vless://a1b2c3d4-e5f6-7890-abcd-ef1234567890@198.51.100.1:443?security=reality&sni=example.com&pbk=fakeKey#Server1";
        const string uri2 = "vless://a1b2c3d4-e5f6-7890-abcd-ef1234567890@198.51.100.1:443?security=reality&sni=example.com&pbk=fakeKey#Server2-Modified";

        // Act
        VlessUriParser.TryParse(uri1, out var node1, out _);
        VlessUriParser.TryParse(uri2, out var node2, out _);

        // Assert
        node1.Should().NotBeNull();
        node2.Should().NotBeNull();
        node1!.Fingerprint.Should().Be(node2!.Fingerprint);
    }

    [Fact]
    public void TryParse_XhttpModeAndInsecure_PreservesRuntimeSignificantOptions()
    {
        const string uri = "vless://a1b2c3d4-e5f6-7890-abcd-ef1234567890@example.com:443?security=tls&type=xhttp&mode=packet-up&sni=front.example&allowInsecure=1#XHTTP";

        var success = VlessUriParser.TryParse(uri, out var node, out var error);

        success.Should().BeTrue();
        error.Should().BeNull();
        node.Should().NotBeNull();
        node!.Transport.Should().Be(TransportType.Xhttp);
        node.HeaderType.Should().Be("packet-up");
        node.Insecure.Should().BeTrue();
    }

    [Fact]
    public void TryParse_InvalidScheme_ReturnsFalse()
    {
        // Arrange
        const string uri = "vmess://invalid-payload";

        // Act
        var success = VlessUriParser.TryParse(uri, out var node, out var error);

        // Assert
        success.Should().BeFalse();
        node.Should().BeNull();
        error.Should().Contain("vless://");
    }

    [Fact]
    public void SecretMasker_MasksSensitiveValuesProperly()
    {
        // Arrange
        const string uuid = "a1b2c3d4-e5f6-7890-abcd-ef1234567890";
        const string urlWithToken = "https://example.com/api/sub?token=secret123456789&flag=1";

        // Act
        var maskedUuid = SecretMasker.MaskSecret(uuid);
        var redactedUrl = SecretMasker.RedactUri(urlWithToken);

        // Assert
        maskedUuid.Should().Be("a1b2...7890");
        redactedUrl.Should().Be("https://example.com/api/••••••?token=••••••&flag=1");
    }
}
